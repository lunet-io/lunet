// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using System.Threading.Tasks;
using Lunet.Core;
using Lunet.Rss;
using Lunet.Tests.Infrastructure;

namespace Lunet.Tests.Rss;

public class TestRssModule
{
    [Test]
    public void TestRssPluginRegistersSiteValueAndDefaults()
    {
        using var context = new SiteTestContext();
        var plugin = new RssPlugin(context.Site);

        Assert.AreSame(plugin, context.Site.GetSafeValue<RssPlugin>("rss"));
        Assert.AreEqual(10, plugin.Limit);
        Assert.IsTrue(context.Site.Content.LayoutTypes.ContainsKey("rss"));
    }

    [Test]
    public void TestRssLimitCanBeUpdated()
    {
        using var context = new SiteTestContext();
        var plugin = new RssPlugin(context.Site);

        plugin.Limit = 25;

        Assert.AreEqual(25, plugin.Limit);
    }

    [Test]
    public async Task TestRssFeedUsesSingleBasePath()
    {
        using var context = new PhysicalLunetAppTestContext();
        context.WriteAllText(
            "site/config.scriban",
            """
            baseurl = "https://example.com"
            basepath = "/NPlug"
            title = "NPlug"
            description = "Test feed"
            """);
        context.WriteAllText(
            "site/.lunet/layouts/_default.sbn-html",
            "<!doctype html><html><body>{{ content }}</body></html>");
        context.WriteAllText(
            "site/rss.xml",
            """
            ---
            layout_type: rss
            ---

            """);
        context.WriteAllText(
            "site/blog/2025-01-01-hello-world.md",
            """
            ---
            title: Hello World
            layout_type: single
            ---
            Post body
            """);

        var siteDir = context.GetAbsolutePath("site");
        var exitCode = await context.RunAsync($"--input-dir={siteDir}", "build");

        Assert.AreEqual(0, exitCode, string.Join("\n", context.Logs));
        var rss = context.ReadAllText("site/.lunet/build/www/rss.xml");
        StringAssert.Contains("<atom:link href=\"https://example.com/NPlug/rss.xml\" rel=\"self\" type=\"application/rss+xml\" />", rss);
        StringAssert.Contains("<link>https://example.com/NPlug</link>", rss);
        StringAssert.Contains("<link>https://example.com/NPlug/blog/2025/01/01/hello-world</link>", rss);
        StringAssert.Contains("<guid isPermaLink=\"true\">https://example.com/NPlug/blog/2025/01/01/hello-world</guid>", rss);
        StringAssert.DoesNotContain("/NPlug/NPlug", rss);
    }
}
