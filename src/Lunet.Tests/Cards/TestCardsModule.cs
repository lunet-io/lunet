// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using System.Threading.Tasks;
using Lunet.Cards;
using Lunet.Tests.Infrastructure;

namespace Lunet.Tests.Cards;

public class TestCardsModule
{
    [Test]
    public void TestCardsPluginRegistersSiteValueAndHeadInclude()
    {
        using var context = new SiteTestContext();
        var plugin = new CardsPlugin(context.Site);

        Assert.AreSame(plugin, context.Site.GetSafeValue<CardsPlugin>("cards"));
        Assert.NotNull(plugin.Twitter);
        Assert.NotNull(plugin.Og);
        Assert.AreEqual("article", plugin.Og.Type);
        CollectionAssert.Contains(context.Site.Html.Head.Includes, "_builtins/cards.sbn-html");
    }

    [Test]
    public void TestCardsBasePropertiesCanBeSet()
    {
        using var context = new SiteTestContext();
        var plugin = new CardsPlugin(context.Site);

        plugin.Twitter.Enable = true;
        plugin.Twitter.Title = "Twitter title";
        plugin.Twitter.Description = "Twitter description";
        plugin.Twitter.Image = "/images/twitter.png";
        plugin.Twitter.ImageAlt = "Twitter image alt";
        plugin.Twitter.Card = "summary_large_image";
        plugin.Twitter.User = "@xenoatom";

        Assert.IsTrue(plugin.Twitter.Enable);
        Assert.AreEqual("Twitter title", plugin.Twitter.Title);
        Assert.AreEqual("Twitter description", plugin.Twitter.Description);
        Assert.AreEqual("/images/twitter.png", plugin.Twitter.Image);
        Assert.AreEqual("Twitter image alt", plugin.Twitter.ImageAlt);
        Assert.AreEqual("summary_large_image", plugin.Twitter.Card);
        Assert.AreEqual("@xenoatom", plugin.Twitter.User);
    }

    [Test]
    public void TestOpenGraphPropertiesCanBeSet()
    {
        using var context = new SiteTestContext();
        var plugin = new CardsPlugin(context.Site);

        plugin.Og.Enable = true;
        plugin.Og.Title = "Og title";
        plugin.Og.Description = "Og description";
        plugin.Og.Image = "/images/og.png";
        plugin.Og.ImageAlt = "Og image alt";
        plugin.Og.Type = "website";
        plugin.Og.Url = "https://example.com/docs";
        plugin.Og.Locale = "en_US";

        Assert.IsTrue(plugin.Og.Enable);
        Assert.AreEqual("Og title", plugin.Og.Title);
        Assert.AreEqual("Og description", plugin.Og.Description);
        Assert.AreEqual("/images/og.png", plugin.Og.Image);
        Assert.AreEqual("Og image alt", plugin.Og.ImageAlt);
        Assert.AreEqual("website", plugin.Og.Type);
        Assert.AreEqual("https://example.com/docs", plugin.Og.Url);
        Assert.AreEqual("en_US", plugin.Og.Locale);
    }

    [Test]
    public async Task TestCardsOgUrlUsesSingleBasePath()
    {
        using var context = new PhysicalLunetAppTestContext();
        context.WriteAllText(
            "site/config.scriban",
            """
            baseurl = "https://example.com"
            basepath = "/NPlug"
            title = "NPlug"
            with cards.og
                enable = true
            end
            """);
        context.WriteAllText(
            "site/.lunet/layouts/_default.sbn-html",
            """
            <!doctype html>
            <html>
            <head>
            {{~ for $inc in site.html.head.includes ~}}
            {{ include $inc }}
            {{~ end ~}}
            </head>
            <body>{{ content }}</body>
            </html>
            """);
        context.WriteAllText(
            "site/docs/getting-started.md",
            """
            ---
            title: Getting Started
            ---
            Hello world
            """);

        var siteDir = context.GetAbsolutePath("site");
        var exitCode = await context.RunAsync($"--input-dir={siteDir}", "build");

        Assert.AreEqual(0, exitCode);
        var html = context.ReadAllText("site/.lunet/build/www/docs/getting-started/index.html");
        StringAssert.Contains("<meta property=\"og:url\" content=\"https://example.com/NPlug/docs/getting-started\">", html);
    }
}
