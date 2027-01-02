// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using System;
using System.Globalization;
using System.Threading.Tasks;
using Lunet.Core;
using Lunet.Sitemaps;
using Lunet.Tests.Infrastructure;
using Scriban.Runtime;

namespace Lunet.Tests.Sitemaps;

public class TestSitemapsModule
{
    [Test]
    public void TestSitemapsPluginRegistersProcessorAndDefaultState()
    {
        using var context = new SiteTestContext();
        var plugin = new SitemapsPlugin(context.Site);

        Assert.IsTrue(plugin.Enable);
        Assert.NotNull(context.Site.Content.BeforeLoadingProcessors.Find<SitemapsProcessor>());
        Assert.NotNull(context.Site.Content.BeforeProcessingProcessors.Find<SitemapsProcessor>());
        Assert.NotNull(context.Site.Content.AfterRunningProcessors.Find<SitemapsProcessor>());
    }

    [Test]
    public void TestSitemapsProcessorCollectsUrlsAndGeneratesDynamicPages()
    {
        using var context = new SiteTestContext();
        context.Site.BaseUrl = "https://example.com";
        var plugin = new SitemapsPlugin(context.Site);
        var processor = context.Site.Content.BeforeLoadingProcessors.Find<SitemapsProcessor>()!;
        processor.Process(ProcessingStage.BeforeLoadingContent);

        var page = context.CreateFileContentObject("/docs/page.html", "<h1>Hello</h1>");
        page.Initialize();
        page.SetValue(SitemapPageVariables.SitemapPriority, 0.8f);
        page.SetValue(SitemapPageVariables.SitemapChangeFrequency, "weekly");

        var result = processor.TryProcessContent(page, ContentProcessingStage.Running);
        processor.Process(ProcessingStage.BeforeProcessingContent);

        Assert.AreEqual(ContentResult.Continue, result);
        Assert.AreEqual(2, context.Site.DynamicPages.Count);

        var sitemap = FindDynamicPageByUrl(context.Site.DynamicPages, SitemapsProcessor.DefaultUrl);
        Assert.NotNull(sitemap);
        Assert.AreEqual(ContentType.Xml, sitemap!.ContentType);
        Assert.AreEqual("sitemap", sitemap.LayoutType);

        var urls = sitemap.ScriptObjectLocal!["urls"] as ScriptCollection;
        Assert.NotNull(urls);
        Assert.AreEqual(1, urls!.Count);

        var sitemapUrl = urls[0] as SitemapUrl;
        Assert.NotNull(sitemapUrl);
        Assert.AreEqual("https://example.com/docs/page.html", sitemapUrl!.Url);
        Assert.NotNull(sitemapUrl["priority"]);
        Assert.AreEqual(0.8f, Convert.ToSingle(sitemapUrl["priority"], CultureInfo.InvariantCulture));
        Assert.AreEqual("weekly", sitemapUrl.ChangeFrequency);

        var robots = FindDynamicPageByUrl(context.Site.DynamicPages, "/robots.txt");
        Assert.NotNull(robots);
        StringAssert.Contains("Sitemap: https://example.com/sitemap.xml", robots!.Content!);
    }

    [TestCase("/NPlug")]
    [TestCase("NPlug/")]
    public void TestSitemapsProcessorWithBasePathDoesNotDuplicateBasePath(string basePath)
    {
        using var context = new SiteTestContext();
        context.Site.BaseUrl = "https://example.com";
        context.Site.BasePath = basePath;
        _ = new SitemapsPlugin(context.Site);
        var processor = context.Site.Content.BeforeLoadingProcessors.Find<SitemapsProcessor>()!;
        processor.Process(ProcessingStage.BeforeLoadingContent);

        var rootPage = context.CreateFileContentObject("/readme.md", "+++\n+++\n# Home", withFrontMatterScript: true);
        rootPage.Initialize();

        var docPage = context.CreateFileContentObject("/docs/getting-started.md", "+++\n+++\n# Getting Started", withFrontMatterScript: true);
        docPage.Initialize();

        var htmlPage = context.CreateFileContentObject("/docs/page.html", "<h1>Hello</h1>");
        htmlPage.Initialize();

        processor.TryProcessContent(rootPage, ContentProcessingStage.Running);
        processor.TryProcessContent(docPage, ContentProcessingStage.Running);
        processor.TryProcessContent(htmlPage, ContentProcessingStage.Running);
        processor.Process(ProcessingStage.BeforeProcessingContent);

        var sitemap = FindDynamicPageByUrl(context.Site.DynamicPages, "/NPlug/sitemap.xml");
        Assert.NotNull(sitemap);
        Assert.AreEqual("/sitemap.xml", sitemap!.UrlWithoutBasePath);

        var urls = sitemap.ScriptObjectLocal!["urls"] as ScriptCollection;
        Assert.NotNull(urls);
        Assert.AreEqual(3, urls!.Count);

        var locValues = new[]
        {
            ((SitemapUrl)urls[0]!).Url,
            ((SitemapUrl)urls[1]!).Url,
            ((SitemapUrl)urls[2]!).Url
        };
        CollectionAssert.AreEquivalent(
            new[]
            {
                "https://example.com/NPlug",
                "https://example.com/NPlug/docs/getting-started",
                "https://example.com/NPlug/docs/page.html"
            },
            locValues);

        var robots = FindDynamicPageByUrl(context.Site.DynamicPages, "/NPlug/robots.txt");
        Assert.NotNull(robots);
        Assert.AreEqual("/robots.txt", robots!.UrlWithoutBasePath);
        Assert.AreEqual("Sitemap: https://example.com/NPlug/sitemap.xml", robots.Content);
    }

    [Test]
    public void TestSitemapsProcessorWithMatchingSectionAndBasePathName()
    {
        using var context = new SiteTestContext();
        context.Site.BaseUrl = "https://example.com";
        context.Site.BasePath = "/docs";
        _ = new SitemapsPlugin(context.Site);
        var processor = context.Site.Content.BeforeLoadingProcessors.Find<SitemapsProcessor>()!;
        processor.Process(ProcessingStage.BeforeLoadingContent);

        var docsIndex = context.CreateFileContentObject("/docs/readme.md", "+++\n+++\n# Docs", withFrontMatterScript: true);
        docsIndex.Initialize();

        processor.TryProcessContent(docsIndex, ContentProcessingStage.Running);
        processor.Process(ProcessingStage.BeforeProcessingContent);

        var sitemap = FindDynamicPageByUrl(context.Site.DynamicPages, "/docs/sitemap.xml");
        Assert.NotNull(sitemap);
        var urls = sitemap!.ScriptObjectLocal!["urls"] as ScriptCollection;
        Assert.NotNull(urls);
        Assert.AreEqual(1, urls!.Count);
        Assert.AreEqual("https://example.com/docs/docs", ((SitemapUrl)urls[0]!).Url);

        var robots = FindDynamicPageByUrl(context.Site.DynamicPages, "/docs/robots.txt");
        Assert.NotNull(robots);
        Assert.AreEqual("Sitemap: https://example.com/docs/sitemap.xml", robots!.Content);
    }

    [Test]
    public void TestSitemapsProcessorWithRootBasePathTreatsBasePathAsEmpty()
    {
        using var context = new SiteTestContext();
        context.Site.BaseUrl = "https://example.com";
        context.Site.BasePath = "/";
        _ = new SitemapsPlugin(context.Site);
        var processor = context.Site.Content.BeforeLoadingProcessors.Find<SitemapsProcessor>()!;
        processor.Process(ProcessingStage.BeforeLoadingContent);

        var docPage = context.CreateFileContentObject("/docs/getting-started.md", "+++\n+++\n# Getting Started", withFrontMatterScript: true);
        docPage.Initialize();

        processor.TryProcessContent(docPage, ContentProcessingStage.Running);
        processor.Process(ProcessingStage.BeforeProcessingContent);

        var sitemap = FindDynamicPageByUrl(context.Site.DynamicPages, "/sitemap.xml");
        Assert.NotNull(sitemap);
        var urls = sitemap!.ScriptObjectLocal!["urls"] as ScriptCollection;
        Assert.NotNull(urls);
        Assert.AreEqual(1, urls!.Count);
        Assert.AreEqual("https://example.com/docs/getting-started", ((SitemapUrl)urls[0]!).Url);

        var robots = FindDynamicPageByUrl(context.Site.DynamicPages, "/robots.txt");
        Assert.NotNull(robots);
        Assert.AreEqual("Sitemap: https://example.com/sitemap.xml", robots!.Content);
    }

    [Test]
    public async Task TestSitemapsBuildOutputWithBasePathProducesSingleBasePathUrls()
    {
        using var context = new PhysicalLunetAppTestContext();
        context.WriteAllText(
            "site/config.scriban",
            """
            baseurl = "https://example.com"
            basepath = "/NPlug"
            """);
        context.WriteAllText(
            "site/.lunet/layouts/_default.sbn-html",
            "<!doctype html><html><body>{{ content }}</body></html>");
        context.WriteAllText(
            "site/readme.md",
            """
            ---
            title: Home
            ---
            Welcome
            """);
        context.WriteAllText(
            "site/docs/getting-started.md",
            """
            ---
            title: Getting Started
            ---
            Hello
            """);

        var siteDir = context.GetAbsolutePath("site");
        var exitCode = await context.RunAsync($"--input-dir={siteDir}", "build");

        Assert.AreEqual(0, exitCode, string.Join("\n", context.Logs));

        var sitemap = context.ReadAllText("site/.lunet/build/www/sitemap.xml");
        StringAssert.Contains("<loc>https://example.com/NPlug</loc>", sitemap);
        StringAssert.Contains("<loc>https://example.com/NPlug/docs/getting-started</loc>", sitemap);
        StringAssert.DoesNotContain("/NPlug/NPlug", sitemap);

        var robots = context.ReadAllText("site/.lunet/build/www/robots.txt");
        StringAssert.Contains("Sitemap: https://example.com/NPlug/sitemap.xml", robots);
        StringAssert.DoesNotContain("/NPlug/NPlug", robots);
    }

    [Test]
    public void TestSitemapsProcessorSkipsWhenDisabled()
    {
        using var context = new SiteTestContext();
        context.Site.BaseUrl = "https://example.com";
        var plugin = new SitemapsPlugin(context.Site)
        {
            Enable = false
        };
        var processor = context.Site.Content.BeforeLoadingProcessors.Find<SitemapsProcessor>()!;
        processor.Process(ProcessingStage.BeforeLoadingContent);

        var page = context.CreateFileContentObject("/docs/page.html", "<h1>Skip</h1>");
        page.Initialize();

        processor.TryProcessContent(page, ContentProcessingStage.Running);
        processor.Process(ProcessingStage.BeforeProcessingContent);

        Assert.AreEqual(0, context.Site.DynamicPages.Count);
    }

    [Test]
    public void TestSitemapUrlPropertyRoundtrip()
    {
        var url = new SitemapUrl("https://example.com/docs/")
        {
            ChangeFrequency = "daily",
            LastModified = new DateTime(2025, 2, 3),
            Priority = 0.5f
        };

        Assert.AreEqual("https://example.com/docs/", url.Url);
        Assert.AreEqual("daily", url.ChangeFrequency);
        Assert.AreEqual(new DateTime(2025, 2, 3), url.LastModified);
        Assert.AreEqual(0.5f, url.Priority);
    }

    private static DynamicContentObject? FindDynamicPageByUrl(PageCollection pages, string expectedUrl)
    {
        foreach (var page in pages)
        {
            if (page is DynamicContentObject dynamicPage && dynamicPage.Url == expectedUrl)
            {
                return dynamicPage;
            }
        }

        return null;
    }
}
