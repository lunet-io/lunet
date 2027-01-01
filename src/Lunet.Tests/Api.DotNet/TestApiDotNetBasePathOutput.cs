// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Lunet.Core;
using Lunet.Tests.Infrastructure;

namespace Lunet.Tests.Api.DotNet;

[NonParallelizable]
public class TestApiDotNetBasePathOutput
{
    private PhysicalLunetAppTestContext _context = null!;
    private string _outputRoot = null!;

    [OneTimeSetUp]
    public async Task SetupAsync()
    {
        _context = new PhysicalLunetAppTestContext();
        WriteTestSiteAndProject(_context);

        var siteDirectory = _context.GetAbsolutePath("site");
        var exitCode = await _context.RunAsync($"--input-dir={siteDirectory}", "build", "--dev");
        Assert.AreEqual(0, exitCode, "lunet build should succeed for basepath API output integration test.");

        _outputRoot = _context.GetAbsolutePath("site/.lunet/build/www");
    }

    [OneTimeTearDown]
    public void TearDown()
    {
        _context?.Dispose();
    }

    [Test]
    public void TestApiPagesAreWrittenWithoutBasePathPrefix()
    {
        var rootPage = Path.Combine(_outputRoot, "api", "index.html");
        Assert.IsTrue(File.Exists(rootPage), $"Expected API root page at `{rootPage}`.");

        var namespacePage = Path.Combine(_outputRoot, "api", UidHelper.Handleize("BasePathApi"), "index.html");
        Assert.IsTrue(File.Exists(namespacePage), $"Expected API namespace page at `{namespacePage}`.");

        var incorrectRootPage = Path.Combine(_outputRoot, "terminal", "api", "index.html");
        Assert.IsFalse(File.Exists(incorrectRootPage), $"API pages must not be emitted under basepath-prefixed output `{incorrectRootPage}`.");
    }

    [Test]
    public void TestApiLinksStillIncludeConfiguredBasePath()
    {
        var rootPage = Path.Combine(_outputRoot, "api", "index.html");
        var html = WebUtility.HtmlDecode(File.ReadAllText(rootPage));

        StringAssert.Contains("/terminal/api/BasePathApi/", html);
    }

    [Test]
    public void TestApiInternalXrefsRenderAsLinks()
    {
        var consumerPage = Path.Combine(_outputRoot, "api", UidHelper.Handleize("BasePathApi.ApiConsumer"), "index.html");
        Assert.IsTrue(File.Exists(consumerPage), $"Expected API member page at `{consumerPage}`.");

        var html = WebUtility.HtmlDecode(File.ReadAllText(consumerPage));

        StringAssert.Contains("/terminal/api/BasePathApi.ApiSurface/", html);
    }

    [Test]
    public void TestGenericApiNamesInAsyncAndInlineMenus()
    {
        var tint = File.ReadAllText(Path.Combine(_outputRoot, "api", "BasePathApi.Tint", "index.html"));
        var partial = Regex.Match(tint, "data-lunet-menu-partial='/terminal/partials/menus/([^']+)'");
        Assert.IsTrue(partial.Success, "Expected the sidebar to reference a menu partial under the base path.");
        var sidebar = File.ReadAllText(Path.Combine(_outputRoot, "partials", "menus", partial.Groups[1].Value));
        var inline = File.ReadAllText(Path.Combine(_outputRoot, "api", "index.html"));

        // Read the raw HTML: decoding it first would hide both missing and double escaping.
        foreach (var menu in new[] { sidebar, inline })
        {
            StringAssert.Contains("<i class='bi bi-box' aria-hidden='true'></i> AsyncState&lt;T&gt;</a>", menu);
            StringAssert.Contains("<i class='bi bi-hammer' aria-hidden='true'></i> DragData(Object, ReadOnlySpan&lt;Object&gt;)</a>", menu);
            StringAssert.Contains("href='/terminal/api/BasePathApi.Tint/'", menu);
        }
    }

    [TestCase("BasePathApi.AsyncState`1", "BasePathApi", "AsyncState&lt;T&gt;", "Class")]
    [TestCase("BasePathApi.DragData.#ctor(System.Object,System.ReadOnlySpan{System.Object})", "BasePathApi.DragData", "DragData(Object, ReadOnlySpan&lt;Object&gt;)", "Constructor")]
    public void TestGenericApiNamesInHeadingsBreadcrumbsAndMemberLinks(string uid, string parent, string label, string kind)
    {
        var slug = UidHelper.Handleize(uid);
        var page = File.ReadAllText(Path.Combine(_outputRoot, "api", slug, "index.html"));
        StringAssert.Contains($">{label} {kind}</h1>", page);
        StringAssert.IsMatch($@"</i> {Regex.Escape(label)}\s*</li>", page);
        StringAssert.Contains("<em>API</em></a>", page);

        var parentPage = File.ReadAllText(Path.Combine(_outputRoot, "api", parent, "index.html"));
        StringAssert.Contains($"href=\"/terminal/api/{slug}/\"", parentPage);
        StringAssert.Contains($"<code class=\"api-dotnet-member-name\">{label}</code></a>", parentPage);
    }

    [Test]
    public void TestApiPageTitleFallbacksInManualNavigation()
    {
        var home = File.ReadAllText(Path.Combine(_outputRoot, "index.html"));
        StringAssert.Contains("<b>AsyncState&lt;T&gt; Class</b></a>", home);
        StringAssert.Contains("<u>AsyncState&lt;T&gt; Class</u></a>", home);
        StringAssert.Contains("<em>State &amp; data</em></a>", home);
    }

    private static void WriteTestSiteAndProject(PhysicalLunetAppTestContext context)
    {
        context.WriteAllText(
            "site/config.scriban",
            """
            baseurl = "https://example.test"
            basepath = "/terminal"
            title = "Basepath API test"

            with menu
              async_load_threshold = 1
            end

            with api.dotnet
              title = "Basepath API test"
              path = "/api"
              properties = { TargetFramework: "net10.0" }
              projects = [
                {
                  name: "BasePathApi",
                  path: "../src/BasePathApi/BasePathApi.csproj"
                }
              ]
            end
            """);

        context.WriteAllText(
            "site/readme.md",
            """
            ---
            title: Home
            ---

            # Home
            """);

        context.WriteAllText(
            "site/menu.yml",
            """
            home:
              - { path: api/readme.md, title: "<em>API</em>", folder: true }
            links:
              - { path: api/BasePathApi.AsyncState-1/readme.md, pre: "<b>", post: "</b>" }
              - { url: "xref:BasePathApi.AsyncState`1", pre: "<u>", post: "</u>" }
              - { url: "xref:BasePathApi.AsyncState`1", title: "<em>State &amp; data</em>" }
            """);

        context.WriteAllText(
            "site/.lunet/layouts/_default.sbn-html",
            """
            <!doctype html>
            <html>
            <head>
            {{~ Head ~}}
            </head>
            <body>
            {{ if page.menu }}
              {{ page.menu.breadcrumb }}
              {{ page.menu.render { kind: "menu", depth: 6, collapsible: true, async: (page.uid != "api-dotnet") } }}
            {{ else }}
              {{ site.menu.links.render { kind: "nav" } }}
            {{ end }}
            {{ content }}
            </body>
            </html>
            """);

        context.WriteAllText(
            "src/BasePathApi/BasePathApi.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <LangVersion>preview</LangVersion>
                <Nullable>enable</Nullable>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
              </PropertyGroup>
            </Project>
            """);

        context.WriteAllText(
            "src/BasePathApi/ApiSurface.cs",
            """
            namespace BasePathApi;

            public class AsyncState<T> { }

            public class DragData
            {
                public DragData(object source, System.ReadOnlySpan<object> values) { }
            }

            /// <summary>Simple API surface used to validate output paths.</summary>
            public class ApiSurface
            {
                /// <summary>Returns a stable value.</summary>
                public int GetValue() => 42;
            }

            /// <summary>Consumes <see cref="ApiSurface"/> and links back to it.</summary>
            public class ApiConsumer
            {
                /// <summary>Returns the provided <see cref="ApiSurface"/>.</summary>
                public ApiSurface Echo(ApiSurface value) => value;
            }
            """);

        context.WriteAllText("src/BasePathApi/Tint.cs", "namespace BasePathApi.Tint; public class Color { }");
    }
}
