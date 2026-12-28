// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Lunet.Bundles;
using Lunet.Core;
using Lunet.Resources;
using Lunet.Tests.Infrastructure;
using Zio;
using Zio.FileSystems;

namespace Lunet.Tests.Bundles;

public class TestBundlesModule
{
    [Test]
    public void TestBundlePluginRegistersSiteBuiltinsAndProcessor()
    {
        using var context = new SiteTestContext();
        var plugin = new BundlePlugin(context.Site);

        Assert.AreSame(plugin.List, context.Site[SiteVariables.Bundles]);
        CollectionAssert.Contains(context.Site.Html.Head.Includes, "_builtins/bundle.sbn-html");
        Assert.IsTrue(context.Site.Builtins.ContainsKey(GlobalVariables.BundleFunction));
        Assert.AreSame(plugin.BundleProcessor, context.Site.Content.BeforeProcessingProcessors.Find<BundleProcessor>());
    }

    [Test]
    public void TestGetOrCreateBundleUsesDefaultAndCachesByName()
    {
        using var context = new SiteTestContext();
        var plugin = new BundlePlugin(context.Site);

        var defaultBundle = plugin.GetOrCreateBundle(null);
        var defaultBundleFromEmpty = plugin.GetOrCreateBundle("");
        var namedBundle = plugin.GetOrCreateBundle("docs");
        var namedBundleAgain = plugin.GetOrCreateBundle("docs");

        Assert.AreEqual(BundlePlugin.DefaultBundleName, defaultBundle.Name);
        Assert.AreSame(defaultBundle, defaultBundleFromEmpty);
        Assert.AreSame(namedBundle, namedBundleAgain);
        Assert.AreEqual(2, plugin.List.Count);
        Assert.AreSame(defaultBundle, plugin.FindBundle(null));
        Assert.AreSame(namedBundle, plugin.FindBundle("docs"));
    }

    [Test]
    public void TestBundleFunctionSupportsZeroOrOneArgument()
    {
        using var context = new SiteTestContext();
        var plugin = new BundlePlugin(context.Site);

        var defaultBundle = InvokeBundleFunction(plugin) as BundleObject;
        var namedBundle = InvokeBundleFunction(plugin, "frontend") as BundleObject;

        Assert.NotNull(defaultBundle);
        Assert.NotNull(namedBundle);
        Assert.AreEqual(BundlePlugin.DefaultBundleName, defaultBundle!.Name);
        Assert.AreEqual("frontend", namedBundle!.Name);

        var ex = Assert.Throws<TargetInvocationException>(() => InvokeBundleFunction(plugin, "a", "b"));
        Assert.IsInstanceOf<ArgumentException>(ex!.InnerException);
    }

    [Test]
    public void TestBundleObjectAddLinkValidations()
    {
        using var context = new SiteTestContext();
        var plugin = new BundlePlugin(context.Site);
        var bundle = plugin.GetOrCreateBundle("docs");

        var exWildcard = Assert.Throws<ArgumentException>(() => bundle.AddLink(BundleObjectProperties.JsType, "/scripts/*.js", "/js"));
        StringAssert.Contains("Must end with a `/`", exWildcard!.Message);

        var exStringPath = Assert.Throws<ArgumentException>(() => bundle.AddJs("/scripts/app.js", "/custom.js"));
        StringAssert.Contains("Parameter must be null", exStringPath!.Message);
    }

    [Test]
    public void TestBundleObjectCanAddResourceMainLink()
    {
        using var context = new SiteTestContext();
        var bundlePlugin = new BundlePlugin(context.Site);
        var bundle = bundlePlugin.GetOrCreateBundle("docs");
        var resourcePlugin = new ResourcePlugin(context.Site);
        var provider = new DummyResourceProvider(resourcePlugin, "test");
        using var fs = new MemoryFileSystem();
        fs.CreateDirectory("/resources/test/pkg/1.0.0");
        var resource = new ResourceObject(provider, "pkg", "1.0.0", new DirectoryEntry(fs, "/resources/test/pkg/1.0.0"));
        resource["main"] = "/resources/test/pkg/1.0.0/index.js";

        bundle.AddJs(resource);

        Assert.AreEqual(1, bundle.Links.Count);
        Assert.AreEqual("/resources/test/pkg/1.0.0/index.js", bundle.Links[0].Path);
        Assert.AreEqual(BundleObjectProperties.JsType, bundle.Links[0].Type);
    }

    [Test]
    public void TestBundleProcessorResolvesBasicStaticLink()
    {
        using var context = new SiteTestContext();
        var plugin = new BundlePlugin(context.Site);
        var bundle = plugin.GetOrCreateBundle(null);
        bundle.AddJs("/scripts/app.js");

        var staticFile = context.CreateFileContentObject("/scripts/app.js", "console.log('app');");
        var page = context.CreateDynamicContentObject("/index.html");
        context.Site.StaticFiles.Add(staticFile);
        context.Site.Pages.Add(page);

        plugin.BundleProcessor.Process(ProcessingStage.BeforeProcessingContent);

        Assert.AreEqual(1, bundle.Links.Count);
        Assert.AreEqual("/scripts/app.js", bundle.Links[0].Path);
        Assert.NotNull(bundle.Links[0].Url);
        StringAssert.EndsWith("/js/app.js", bundle.Links[0].Url!);
        Assert.AreSame(staticFile, bundle.Links[0].ContentObject);
    }

    [Test]
    public void TestBundleProcessorConcatCreatesDynamicPage()
    {
        using var context = new SiteTestContext();
        var plugin = new BundlePlugin(context.Site);
        var bundle = plugin.GetOrCreateBundle(null);
        bundle.Concat = true;
        bundle.AddJs("/scripts/a.js");
        bundle.AddJs("/scripts/b.js");

        context.WriteInputFile("/scripts/a.js", "const a = 1;");
        context.WriteInputFile("/scripts/b.js", "const b = 2;");
        var page = context.CreateDynamicContentObject("/index.html");
        context.Site.Pages.Add(page);

        plugin.BundleProcessor.Process(ProcessingStage.BeforeProcessingContent);

        Assert.AreEqual(1, bundle.Links.Count);
        Assert.IsNull(bundle.Links[0].Path);
        Assert.NotNull(bundle.Links[0].ContentObject);
        Assert.IsNotEmpty(bundle.Links[0].Content);
        StringAssert.Contains("const a = 1;", bundle.Links[0].Content!);
        StringAssert.Contains("const b = 2;", bundle.Links[0].Content!);
        Assert.AreEqual(1, context.Site.DynamicPages.Count);
        Assert.AreEqual(0, context.Site.StaticFiles.Count);
    }

    [Test]
    public void TestBundleProcessorConcatIncludesSiteStaticFiles()
    {
        using var context = new SiteTestContext();
        var plugin = new BundlePlugin(context.Site);
        var bundle = plugin.GetOrCreateBundle(null);
        bundle.Concat = true;
        bundle.AddJs("/js/app.js");
        bundle.AddCss("/css/app.css");

        // Regular site files are already registered as static files (with no content loaded)
        var jsFile = context.CreateFileContentObject("/js/app.js", "const app = 1;");
        var cssFile = context.CreateFileContentObject("/css/app.css", "body { color: red; }");
        context.Site.StaticFiles.Add(jsFile);
        context.Site.StaticFiles.Add(cssFile);
        context.Site.Pages.Add(context.CreateDynamicContentObject("/index.html"));

        plugin.BundleProcessor.Process(ProcessingStage.BeforeProcessingContent);

        Assert.AreEqual(2, bundle.Links.Count);
        var jsLink = bundle.Links.Find(link => link.Type == BundleObjectProperties.JsType);
        var cssLink = bundle.Links.Find(link => link.Type == BundleObjectProperties.CssType);
        Assert.NotNull(jsLink);
        Assert.NotNull(cssLink);
        StringAssert.Contains("const app = 1;", jsLink!.Content!);
        StringAssert.Contains("body { color: red; }", cssLink!.Content!);
        Assert.AreEqual(2, context.Site.DynamicPages.Count);
        Assert.IsTrue(jsFile.Discard);
        Assert.IsTrue(cssFile.Discard);
    }

    [Test]
    public void TestBundleProcessorMinifyIncludesSiteStaticFiles()
    {
        using var context = new SiteTestContext();
        var plugin = new BundlePlugin(context.Site);
        var minifier = new RecordingMinifier("test");
        plugin.BundleProcessor.Minifiers.Add(minifier);

        var bundle = plugin.GetOrCreateBundle(null);
        bundle.Minify = true;
        bundle.Minifier = "test";
        bundle.AddJs("/js/app.js");

        var jsFile = context.CreateFileContentObject("/js/app.js", "const app = 1;");
        context.Site.StaticFiles.Add(jsFile);
        context.Site.Pages.Add(context.CreateDynamicContentObject("/index.html"));

        plugin.BundleProcessor.Process(ProcessingStage.BeforeProcessingContent);

        Assert.AreEqual(1, minifier.MinifyCalls.Count);
        Assert.AreEqual("const app = 1;", minifier.MinifyCalls[0].Content);
        Assert.AreEqual("minified(js):const app = 1;", bundle.Links[0].Content);
        Assert.AreEqual("minified(js):const app = 1;", jsFile.Content);
    }

    [Test]
    public void TestBundleProcessorMinifyUsesRegisteredMinifier()
    {
        using var context = new SiteTestContext();
        var plugin = new BundlePlugin(context.Site);
        var minifier = new RecordingMinifier("test");
        plugin.BundleProcessor.Minifiers.Add(minifier);

        var bundle = plugin.GetOrCreateBundle(null);
        bundle.Minify = true;
        bundle.Minifier = "test";
        bundle.AddJs("/scripts/app.js");

        context.WriteInputFile("/scripts/app.js", "const value = 1;");
        var page = context.CreateDynamicContentObject("/index.html");
        context.Site.Pages.Add(page);

        plugin.BundleProcessor.Process(ProcessingStage.BeforeProcessingContent);

        Assert.AreEqual(1, minifier.MinifyCalls.Count);
        Assert.AreEqual("js", minifier.MinifyCalls[0].Type);
        Assert.AreEqual("/scripts/app.js", minifier.MinifyCalls[0].Path);
        Assert.AreEqual("minified(js):const value = 1;", bundle.Links[0].Content);
        StringAssert.EndsWith(".min.js", bundle.Links[0].Url!);
    }

    [Test]
    public void TestBundleProcessorContentLinkToFolderAppendsFileName()
    {
        using var context = new SiteTestContext();
        var plugin = new BundlePlugin(context.Site);
        var bundle = plugin.GetOrCreateBundle(null);
        bundle.AddContent("/scripts/app.js", "/assets/components/");

        context.WriteInputFile("/scripts/app.js", "console.log('app');");
        context.Site.Pages.Add(context.CreateDynamicContentObject("/index.html"));

        plugin.BundleProcessor.Process(ProcessingStage.BeforeProcessingContent);

        Assert.AreEqual(1, bundle.Links.Count);
        Assert.AreEqual("/assets/components/app.js", bundle.Links[0].UrlWithoutBasePath);
        StringAssert.EndsWith("/assets/components/app.js", bundle.Links[0].Url!);
    }

    [Test]
    public async Task TestBundleIncludesContentHashOnLocalLinksOnlyAndChangesWhenContentChanges()
    {
        static async Task<string> BuildSiteHtmlAsync(string cssContent, string jsContent)
        {
            var context = new LunetAppTestContext();
            context.WriteAllText("/site/config.scriban", """
                baseurl = "https://example.com"
                with bundle
                  css "/css/main.css"
                  js "/js/app.js"
                end
                """);
            context.WriteAllText("/site/css/main.css", cssContent);
            context.WriteAllText("/site/js/app.js", jsContent);
            context.WriteAllText("/site/.lunet/layouts/_default.sbn-html", """
                <!doctype html>
                <html>
                <head>
                {{~ Head ~}}
                </head>
                <body>{{ content }}</body>
                </html>
                """);
            context.WriteAllText("/site/readme.md", """
                ---
                title: Home
                ---
                # Home
                """);

            var exitCode = await context.RunAsync("--input-dir=site", "build", "--dev");
            Assert.AreEqual(0, exitCode);
            return context.ReadAllText("/site/.lunet/build/www/index.html");
        }

        var html1 = await BuildSiteHtmlAsync("body { color: red; }", "console.log(1);");
        var html1Repeat = await BuildSiteHtmlAsync("body { color: red; }", "console.log(1);");
        var html2 = await BuildSiteHtmlAsync("body { color: blue; }", "console.log(1);");

        var cssMatch1 = Regex.Match(html1, @"href=""/css/main\.css\?v=([0-9a-f]{8,})""");
        var jsMatch1 = Regex.Match(html1, @"src=""/js/app\.js\?v=([0-9a-f]{8,})""");
        var cssMatch1Repeat = Regex.Match(html1Repeat, @"href=""/css/main\.css\?v=([0-9a-f]{8,})""");
        var cssMatch2 = Regex.Match(html2, @"href=""/css/main\.css\?v=([0-9a-f]{8,})""");
        var jsMatch2 = Regex.Match(html2, @"src=""/js/app\.js\?v=([0-9a-f]{8,})""");

        Assert.IsTrue(cssMatch1.Success, $"Expected versioned CSS link in HTML:\n{html1}");
        Assert.IsTrue(jsMatch1.Success, $"Expected versioned JS link in HTML:\n{html1}");
        Assert.AreEqual(cssMatch1.Groups[1].Value, cssMatch1Repeat.Groups[1].Value, "Hash must be deterministic for identical content.");
        Assert.AreNotEqual(cssMatch1.Groups[1].Value, cssMatch2.Groups[1].Value, "CSS hash must change when CSS content changes.");
        Assert.AreEqual(jsMatch1.Groups[1].Value, jsMatch2.Groups[1].Value, "JS hash must stay the same when JS content is unchanged.");
    }

    [Test]
    public void TestBundleDoesNotAppendHashToExternalHostLinks()
    {
        using var context = new SiteTestContext();
        var plugin = new BundlePlugin(context.Site);
        var bundle = plugin.GetOrCreateBundle(null);
        bundle.AddCss("/css/main.css");
        bundle.Links.Add(new BundleLink(bundle, BundleObjectProperties.CssType, null, "https://cdn.example.com/lib.css", null, ""));
        bundle.Links.Add(new BundleLink(bundle, BundleObjectProperties.JsType, null, "//cdn.example.com/lib.js", null, "defer"));

        var cssFile = context.CreateFileContentObject("/css/main.css", "body { color: black; }");
        context.Site.StaticFiles.Add(cssFile);
        var page = context.CreateDynamicContentObject("/index.html");
        context.Site.Pages.Add(page);

        plugin.BundleProcessor.Process(ProcessingStage.BeforeProcessingContent);

        Assert.NotNull(bundle.Links[0].Hash);
        Assert.IsNull(bundle.Links[1].Hash);
        Assert.IsNull(bundle.Links[2].Hash);

        // Even if an external link had a hash set, _builtins/bundle.sbn-html must leave external hosts unchanged
        bundle.Links[1].Hash = "deadbeef";
        bundle.Links[2].Hash = "cafebabe";

        var includeContent = context.Site.MetaFileSystem.ReadAllText("/includes/_builtins/bundle.sbn-html");
        var template = Scriban.Template.Parse(includeContent);
        var scriptContext = new Scriban.TemplateContext();
        scriptContext.PushGlobal(context.Site.Builtins);
        var globals = new Scriban.Runtime.ScriptObject();
        globals.SetValue("page", page, true);
        scriptContext.PushGlobal(globals);

        var rendered = template.Render(scriptContext);
        StringAssert.Contains($@"href=""/css/main.css?v={bundle.Links[0].Hash}""", rendered);
        StringAssert.Contains(@"href=""https://cdn.example.com/lib.css""", rendered);
        StringAssert.Contains(@"src=""//cdn.example.com/lib.js""", rendered);
        StringAssert.DoesNotContain("cdn.example.com/lib.css?v=", rendered);
        StringAssert.DoesNotContain("cdn.example.com/lib.js?v=", rendered);
    }

    [Test]
    public async Task TestBundleHashChangesWhenOnlyImportedScssPartialChanges()
    {
        using var context = new PhysicalLunetAppTestContext();
        context.WriteAllText("site/config.scriban", """
            baseurl = "https://example.com"
            with bundle
              css "/css/main.scss"
            end
            """);
        context.WriteAllText("site/css/main.scss", "@use \"part\";\n");
        context.WriteAllText("site/css/_part.scss", "body { color: red; }\n");
        context.WriteAllText("site/.lunet/layouts/_default.sbn-html", """
            <!doctype html>
            <html>
            <head>
            {{~ Head ~}}
            </head>
            <body>{{ content }}</body>
            </html>
            """);
        context.WriteAllText("site/readme.md", "---\ntitle: Home\n---\n# Home\n");

        var siteDir = context.GetAbsolutePath("site");
        var exitCode1 = await context.RunAsync($"--input-dir={siteDir}", "build", "--dev");
        Assert.AreEqual(0, exitCode1, string.Join(Environment.NewLine, context.Logs));

        var html1 = context.ReadAllText("site/.lunet/build/www/index.html");
        var match1 = Regex.Match(html1, @"href=""/css/main\.css\?v=([0-9a-f]{8,})""");
        Assert.IsTrue(match1.Success, $"Expected versioned main.css link in HTML:\n{html1}");
        StringAssert.Contains("red", context.ReadAllText("site/.lunet/build/www/css/main.css"));

        // Modify only the imported partial _part.scss; leave main.scss untouched.
        context.WriteAllText("site/css/_part.scss", "body { color: blue; }\n");
        Assert.AreEqual(0, await context.RunAsync($"--input-dir={siteDir}", "build", "--dev"));

        var html2 = context.ReadAllText("site/.lunet/build/www/index.html");
        var match2 = Regex.Match(html2, @"href=""/css/main\.css\?v=([0-9a-f]{8,})""");
        Assert.IsTrue(match2.Success, $"Expected versioned main.css link in HTML:\n{html2}");
        Assert.AreNotEqual(match1.Groups[1].Value, match2.Groups[1].Value, "Bundle hash must change when only an imported SCSS partial changes.");
        StringAssert.Contains("blue", context.ReadAllText("site/.lunet/build/www/css/main.css"));

        // Rebuild with no changes: hash must remain stable.
        Assert.AreEqual(0, await context.RunAsync($"--input-dir={siteDir}", "build", "--dev"));
        var html3 = context.ReadAllText("site/.lunet/build/www/index.html");
        var match3 = Regex.Match(html3, @"href=""/css/main\.css\?v=([0-9a-f]{8,})""");
        Assert.IsTrue(match3.Success);
        Assert.AreEqual(match2.Groups[1].Value, match3.Groups[1].Value);
    }

    [Test]
    public async Task TestBundleHashChangesWhenOnlyImportedScssPartialChangesWithMinifyAndConcat()
    {
        using var context = new PhysicalLunetAppTestContext();
        context.WriteAllText("site/config.scriban", """
            baseurl = "https://example.com"
            with bundle
              css "/css/main.scss"
              css "/css/extra.css"
              concat = true
              minify = true
            end
            """);
        context.WriteAllText("site/css/main.scss", "@use \"part\";\n");
        context.WriteAllText("site/css/_part.scss", "body { color: red; }\n");
        context.WriteAllText("site/css/extra.css", ".extra { margin: 0; }\n");
        context.WriteAllText("site/.lunet/layouts/_default.sbn-html", """
            <!doctype html>
            <html>
            <head>
            {{~ Head ~}}
            </head>
            <body>{{ content }}</body>
            </html>
            """);
        context.WriteAllText("site/readme.md", "---\ntitle: Home\n---\n# Home\n");

        var siteDir = context.GetAbsolutePath("site");
        var exitCode1 = await context.RunAsync($"--input-dir={siteDir}", "build", "--dev");
        Assert.AreEqual(0, exitCode1, string.Join(Environment.NewLine, context.Logs));

        var html1 = context.ReadAllText("site/.lunet/build/www/index.html");
        var match1 = Regex.Match(html1, @"href=""/css/site\.css\?v=([0-9a-f]{8,})""");
        Assert.IsTrue(match1.Success, $"Expected versioned concatenated bundle site.css link in HTML:\n{html1}");
        var css1 = context.ReadAllText("site/.lunet/build/www/css/site.css");
        StringAssert.Contains("red", css1);
        StringAssert.Contains(".extra", css1);

        // Modify only the imported partial _part.scss; leave main.scss and extra.css untouched.
        context.WriteAllText("site/css/_part.scss", "body { color: green; }\n");
        Assert.AreEqual(0, await context.RunAsync($"--input-dir={siteDir}", "build", "--dev"));

        var html2 = context.ReadAllText("site/.lunet/build/www/index.html");
        var match2 = Regex.Match(html2, @"href=""/css/site\.css\?v=([0-9a-f]{8,})""");
        Assert.IsTrue(match2.Success, $"Expected versioned concatenated bundle site.css link in HTML:\n{html2}");
        Assert.AreNotEqual(match1.Groups[1].Value, match2.Groups[1].Value, "Concatenated minified bundle hash must change when only an imported SCSS partial changes.");
        var css2 = context.ReadAllText("site/.lunet/build/www/css/site.css");
        StringAssert.Contains("green", css2);
        StringAssert.Contains(".extra", css2);
    }

    private static object? InvokeBundleFunction(BundlePlugin plugin, params object[] args)
    {
        var method = typeof(BundlePlugin).GetMethod("BundleFunction", BindingFlags.NonPublic | BindingFlags.Instance);
        if (method is null)
        {
            throw new InvalidOperationException("Unable to access BundlePlugin.BundleFunction");
        }

        return method.Invoke(plugin, new object[] { args });
    }

    private sealed class RecordingMinifier : IContentMinifier
    {
        public RecordingMinifier(string name)
        {
            Name = name;
            MinifyCalls = new List<(string Type, string Content, string? Path)>();
        }

        public string Name { get; }

        public List<(string Type, string Content, string? Path)> MinifyCalls { get; }

        public string Minify(string type, string content, string? contentPath = null)
        {
            MinifyCalls.Add((type, content, contentPath));
            return $"minified({type}):{content}";
        }
    }

    private sealed class DummyResourceProvider : ResourceProvider
    {
        public DummyResourceProvider(ResourcePlugin plugin, string name) : base(plugin, name)
        {
        }

        protected override ResourceObject LoadFromDisk(string resourceName, string resourceVersion, DirectoryEntry directory)
        {
            return new ResourceObject(this, resourceName, resourceVersion, directory);
        }

        protected override ResourceObject InstallToDisk(string resourceName, string resourceVersion, DirectoryEntry directory, ResourceInstallFlags flags)
        {
            return new ResourceObject(this, resourceName, resourceVersion, directory);
        }
    }
}
