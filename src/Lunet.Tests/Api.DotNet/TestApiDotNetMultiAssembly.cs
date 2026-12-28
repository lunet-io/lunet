// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Lunet.Core;
using Lunet.Tests.Infrastructure;

namespace Lunet.Tests.Api.DotNet;

[NonParallelizable]
public class TestApiDotNetMultiAssembly
{
    private PhysicalLunetAppTestContext _context = null!;
    private string _outputRoot = null!;

    [OneTimeSetUp]
    public async Task SetupAsync()
    {
        _context = new PhysicalLunetAppTestContext();
        WriteMultiAssemblySite(_context);

        var siteDirectory = _context.GetAbsolutePath("site");
        var exitCode = await _context.RunAsync($"--input-dir={siteDirectory}", "build", "--dev");
        Assert.AreEqual(0, exitCode, "lunet build should succeed for multi-assembly API site.");

        _outputRoot = _context.GetAbsolutePath("site/.lunet/build/www");
    }

    [OneTimeTearDown]
    public void TearDown()
    {
        _context?.Dispose();
    }

    [Test]
    public void TestStartPageShowsAssembliesInProjectOrderBeforeNamespaces()
    {
        var html = ReadHtml("api/index.html");

        var assembliesIndex = html.IndexOf("id=\"assemblies\"", StringComparison.Ordinal);
        var namespacesIndex = html.IndexOf("id=\"namespaces\"", StringComparison.Ordinal);
        Assert.Greater(assembliesIndex, -1, "Expected Assemblies section on multi-assembly start page.");
        Assert.Greater(namespacesIndex, assembliesIndex, "Expected Assemblies section before Namespaces section.");

        StringAssert.Contains("Assemblies <span class=\"api-dotnet-count\">(3)</span>", html);

        var primitivesIndex = html.IndexOf("MultiAsm.Primitives</code>", StringComparison.Ordinal);
        var mainIndex = html.IndexOf("MultiAsm</code>", StringComparison.Ordinal);
        var extrasIndex = html.IndexOf("MultiAsm.Extras</code>", StringComparison.Ordinal);
        Assert.Greater(primitivesIndex, -1);
        Assert.Greater(mainIndex, primitivesIndex, "Expected assemblies in the order of projects.");
        Assert.Greater(extrasIndex, mainIndex, "Expected assemblies in the order of projects.");

        // Configured summary in config.scriban
        StringAssert.Contains("Primitive value types from config.", html);
        // Fallback to <Description> from csproj (preserves #, ;, newline, and HTML-encodes <T> & co)
        var rawStartHtml = File.ReadAllText(Path.Combine(_outputRoot, "api/index.html"));
        StringAssert.Contains("Fast C# parser; helpers for List&lt;T&gt; &amp; co.", rawStartHtml);
        StringAssert.Contains("Second line of description.", rawStartHtml);
        StringAssert.DoesNotContain("List<T>", rawStartHtml);

        // Links: shared namespace links to assembly group anchor, single-assembly namespace links to namespace page directly
        StringAssert.Contains("href=\"/api/MultiAsm/#multiasm-primitives\"", html);
        StringAssert.Contains("href=\"/api/MultiAsm/#multiasm\"", html);
        StringAssert.Contains("href=\"/api/MultiAsm.Extras/\"", html);
        StringAssert.DoesNotContain("href=\"/api/MultiAsm.Extras/#", html);

        // Verify custom template inspection data (api.assemblies namespaces/types and deduplicated namespace.assemblies)
        StringAssert.Contains("ASSEMBLIES_META:MultiAsm.Primitives(ns=1,types=2)|MultiAsm(ns=2,types=3)|MultiAsm.Extras(ns=1,types=1)", html);
    }

    [Test]
    public void TestSharedNamespaceGroupsTypesByAssemblyWithUniqueAnchors()
    {
        var html = ReadHtml($"api/{UidHelper.Handleize("MultiAsm")}/index.html");

        var primitivesHeading = html.IndexOf("<h2 id=\"multiasm-primitives\">MultiAsm.Primitives</h2>", StringComparison.Ordinal);
        var mainHeading = html.IndexOf("<h2 id=\"multiasm\">MultiAsm</h2>", StringComparison.Ordinal);
        Assert.Greater(primitivesHeading, -1, "Expected assembly heading for MultiAsm.Primitives.");
        Assert.Greater(mainHeading, primitivesHeading, "Expected MultiAsm.Primitives group before MultiAsm group.");

        // Summaries shown under assembly headings
        StringAssert.Contains("Primitive value types from config.", html);
        var rawNsHtml = File.ReadAllText(Path.Combine(_outputRoot, $"api/{UidHelper.Handleize("MultiAsm")}/index.html"));
        StringAssert.Contains("Fast C# parser; helpers for List&lt;T&gt; &amp; co.", rawNsHtml);
        StringAssert.Contains("Second line of description.", rawNsHtml);
        StringAssert.DoesNotContain("List<T>", rawNsHtml);

        // Unique h3 anchors per assembly group
        StringAssert.Contains("<h3 id=\"multiasm-primitives-structs\">Structs <span class=\"api-dotnet-count\">(2)</span></h3>", html);
        StringAssert.Contains("<h3 id=\"multiasm-classes\">Classes <span class=\"api-dotnet-count\">(1)</span></h3>", html);
        StringAssert.Contains("<h3 id=\"multiasm-interfaces\">Interfaces <span class=\"api-dotnet-count\">(1)</span></h3>", html);

        // No duplicate h2 kind headings like id="structs" or id="classes"
        StringAssert.DoesNotContain("<h2 id=\"structs\"", html);
        StringAssert.DoesNotContain("<h2 id=\"classes\"", html);

        // namespace.assemblies must contain no duplicates
        StringAssert.Contains("NS_ASSEMBLIES:MultiAsm.Primitives,MultiAsm", html);
    }

    [Test]
    public void TestSingleAssemblyNamespaceKeepsExistingLayout()
    {
        var html = ReadHtml($"api/{UidHelper.Handleize("MultiAsm.Rendering")}/index.html");

        StringAssert.Contains("<h2 id=\"classes\">Classes <span class=\"api-dotnet-count\">(1)</span></h2>", html);
        StringAssert.DoesNotContain("<h2 id=\"multiasm\">MultiAsm</h2>", html);
        StringAssert.DoesNotContain("<h3 id=\"multiasm-classes\"", html);
        StringAssert.Contains("NS_ASSEMBLIES:MultiAsm", html);
    }

    [Test]
    public void TestGeneratedMenuAddsAssemblyFoldersOnlyForSharedNamespaces()
    {
        var html = ReadHtml("api/index.html");

        // Shared namespace MultiAsm gets assembly folders with anchor links
        StringAssert.Contains("href='/api/MultiAsm/#multiasm-primitives'", html);
        StringAssert.Contains("href='/api/MultiAsm/#multiasm'", html);

        // Single-assembly namespaces must not get an extra assembly folder
        StringAssert.DoesNotContain("href='/api/MultiAsm.Rendering/#", html);
        StringAssert.DoesNotContain("href='/api/MultiAsm.Extras/#", html);

        // Types under shared namespace are nested inside their assembly folder
        var primitivesFolderIndex = html.IndexOf("href='/api/MultiAsm/#multiasm-primitives'", StringComparison.Ordinal);
        var mainFolderIndex = html.IndexOf("href='/api/MultiAsm/#multiasm'", StringComparison.Ordinal);
        var renderingNamespaceIndex = html.IndexOf("href='/api/MultiAsm.Rendering/'", StringComparison.Ordinal);
        Assert.Greater(primitivesFolderIndex, -1);
        Assert.Greater(mainFolderIndex, primitivesFolderIndex);
        Assert.Greater(renderingNamespaceIndex, mainFolderIndex);

        var primitivesSection = html.Substring(primitivesFolderIndex, mainFolderIndex - primitivesFolderIndex);
        StringAssert.Contains("ApiPoint", primitivesSection);
        StringAssert.Contains("ApiColor", primitivesSection);
        StringAssert.DoesNotContain("Canvas", primitivesSection);

        var mainSection = html.Substring(mainFolderIndex, renderingNamespaceIndex - mainFolderIndex);
        StringAssert.Contains("Canvas", mainSection);
        StringAssert.Contains("IBrush", mainSection);
        StringAssert.DoesNotContain("ApiPoint", mainSection);
    }

    [Test]
    public async Task TestSingleAssemblyStartPageOmitsAssembliesSection()
    {
        using var singleContext = new PhysicalLunetAppTestContext();
        singleContext.WriteAllText(
            "site/config.scriban",
            """
            baseurl = "https://example.test"
            title = "Single Assembly API"
            with api.dotnet
              title = "Single Assembly API"
              path = "/api"
              properties = { TargetFramework: "net10.0" }
              projects = [
                {
                  name: "SingleAsm",
                  path: "../src/SingleAsm/SingleAsm.csproj"
                }
              ]
            end
            """);
        singleContext.WriteAllText("site/readme.md", "---\ntitle: Home\n---\n# Home\n");
        singleContext.WriteAllText("site/.lunet/layouts/_default.sbn-html", "<html><body>{{ content }}</body></html>");
        singleContext.WriteAllText(
            "src/SingleAsm/SingleAsm.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
              </PropertyGroup>
            </Project>
            """);
        singleContext.WriteAllText(
            "src/SingleAsm/Surface.cs",
            """
            namespace SingleAsm;
            /// <summary>Only type.</summary>
            public class OnlyType { }
            """);

        var exitCode = await singleContext.RunAsync($"--input-dir={singleContext.GetAbsolutePath("site")}", "build", "--dev");
        Assert.AreEqual(0, exitCode);

        var html = WebUtility.HtmlDecode(File.ReadAllText(singleContext.GetAbsolutePath("site/.lunet/build/www/api/index.html")));
        StringAssert.DoesNotContain("id=\"assemblies\"", html);
        StringAssert.Contains("id=\"namespaces\"", html);
    }

    private string ReadHtml(string relativePath)
    {
        var fullPath = Path.Combine(_outputRoot, relativePath);
        Assert.IsTrue(File.Exists(fullPath), $"Expected rendered HTML at `{fullPath}`.");
        return WebUtility.HtmlDecode(File.ReadAllText(fullPath));
    }

    private static void WriteMultiAssemblySite(PhysicalLunetAppTestContext context)
    {
        context.WriteAllText(
            "site/config.scriban",
            """
            baseurl = "https://example.test"
            title = "Multi-Assembly API"

            with menu
              async_load_threshold = 0
            end

            with api.dotnet
              title = "Multi-Assembly API"
              path = "/api"
              properties = { TargetFramework: "net10.0" }
              projects = [
                {
                  name: "MultiAsm.Primitives",
                  summary: "Primitive value types from config.",
                  path: "../src/MultiAsm.Primitives/MultiAsm.Primitives.csproj"
                },
                {
                  name: "MultiAsm",
                  path: "../src/MultiAsm/MultiAsm.csproj"
                },
                {
                  name: "MultiAsm.Extras",
                  path: "../src/MultiAsm.Extras/MultiAsm.Extras.csproj"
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
              - { path: readme.md, title: Home }
              - { path: api/readme.md, title: API Reference, folder: true }
            """);

        context.WriteAllText(
            "site/.lunet/layouts/_default.sbn-html",
            """
            <!doctype html>
            <html>
            <body>
            {{ if page.menu != null; page.menu.render { kind: "menu", depth: 6 }; end }}
            {{~ if api ~}}
            <!-- ASSEMBLIES_META:{{ for $a in api.assemblies; if !for.first; "|"; end; $a.name; "(ns="; $a.namespaces.size; ",types="; $a.types.size; ")"; end }} -->
            {{~ end ~}}
            {{~ if namespace ~}}
            <!-- NS_ASSEMBLIES:{{ namespace.assemblies | array.join "," }} -->
            {{~ end ~}}
            {{ content }}
            </body>
            </html>
            """);

        context.WriteAllText(
            "src/MultiAsm.Primitives/MultiAsm.Primitives.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
                <Description>Ignored because config summary wins.</Description>
              </PropertyGroup>
            </Project>
            """);

        context.WriteAllText(
            "src/MultiAsm.Primitives/Primitives.cs",
            """
            namespace MultiAsm;

            /// <summary>A 2D point.</summary>
            public readonly struct ApiPoint(int x, int y)
            {
                public int X => x;
                public int Y => y;
            }

            /// <summary>An RGBA color.</summary>
            public readonly struct ApiColor(uint value)
            {
                public uint Value => value;
            }
            """);

        context.WriteAllText(
            "src/MultiAsm/MultiAsm.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
                <Description>Fast C# parser; helpers for List&lt;T&gt; &amp; co.
                Second line of description.</Description>
              </PropertyGroup>
            </Project>
            """);

        context.WriteAllText(
            "src/MultiAsm/Drawing.cs",
            """
            namespace MultiAsm
            {
                /// <summary>A drawing canvas.</summary>
                public class Canvas
                {
                    public void Clear() { }
                }

                /// <summary>A brush contract.</summary>
                public interface IBrush
                {
                }
            }

            namespace MultiAsm.Rendering
            {
                /// <summary>A software renderer.</summary>
                public class CanvasRenderer
                {
                    public void Render() { }
                }
            }
            """);

        context.WriteAllText(
            "src/MultiAsm.Extras/MultiAsm.Extras.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
              </PropertyGroup>
            </Project>
            """);

        context.WriteAllText(
            "src/MultiAsm.Extras/Extras.cs",
            """
            namespace MultiAsm.Extras;

            /// <summary>Extra helper type.</summary>
            public class ExtraHelper
            {
            }
            """);
    }
}
