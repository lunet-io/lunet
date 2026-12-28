// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Lunet.Core;
using Lunet.Tests.Infrastructure;
using XenoAtom.Logging;

namespace Lunet.Tests.Api.DotNet;

[NonParallelizable]
public class TestApiDotNetSharedNamespaceDocs
{
    [Test]
    public async Task TestSharedNamespaceTakesDocsFromSecondProjectResolvesShortXrefsAndPlacesRemarksBeforeTypes()
    {
        using var context = new PhysicalLunetAppTestContext();
        WriteTwoProjectSite(
            context,
            firstApiDocs: null,
            secondApiDocs: """
                ---
                uid: SharedNs # comment on uid line
                ---

                # Summary
                Summary from second project referencing <xref:SharedNs.FirstType>.

                # Remarks
                Remarks from second project referencing <xref:SharedNs.SecondType> and <xref:SharedNs.GenericBox%601>.

                # Example
                ```csharp
                var x = new FirstType();
                ```
                """);

        var exitCode = await context.RunAsync($"--input-dir={context.GetAbsolutePath("site")}", "build", "--dev");
        Assert.AreEqual(0, exitCode);

        var nsHtmlPath = context.GetAbsolutePath($"site/.lunet/build/www/api/{UidHelper.Handleize("SharedNs")}/index.html");
        var html = WebUtility.HtmlDecode(File.ReadAllText(nsHtmlPath));

        // Summary, remarks, and example from second project must be present
        StringAssert.Contains("Summary from second project referencing", html);
        StringAssert.Contains("Remarks from second project referencing", html);
        StringAssert.Contains("new FirstType()", html);

        // Short-form DocFX xrefs must be resolved to links, not left as raw text
        StringAssert.DoesNotContain("<xref:", html);
        StringAssert.Contains("href=\"/api/SharedNs.FirstType/\"", html);
        StringAssert.Contains("href=\"/api/SharedNs.SecondType/\"", html);
        StringAssert.Contains("href=\"/api/SharedNs.GenericBox-1/\"", html);

        // Remarks must appear before the type lists on the namespace page
        var remarksIndex = html.IndexOf("Remarks from second project", StringComparison.Ordinal);
        var filterOrGroupIndex = html.IndexOf("data-api-dotnet-filter", StringComparison.Ordinal);
        var firstGroupHeadingIndex = html.IndexOf("id=\"sharedfirst\"", StringComparison.Ordinal);
        Assert.Greater(remarksIndex, -1);
        Assert.Greater(filterOrGroupIndex, remarksIndex, "Namespace remarks should appear before the type filter and lists.");
        Assert.Greater(firstGroupHeadingIndex, remarksIndex, "Namespace remarks should appear before type lists.");
    }

    [Test]
    public async Task TestSharedNamespaceConflictingDocsEmitWarningNamingBothProjects()
    {
        using var context = new PhysicalLunetAppTestContext();
        WriteTwoProjectSite(
            context,
            firstApiDocs: """
                ---
                uid: SharedNs
                ---

                # Summary
                Summary from first project.

                # Remarks
                Remarks from first project.
                """,
            secondApiDocs: """
                ---
                uid: SharedNs
                ---

                # Summary
                Different summary from second project.

                # Remarks
                Remarks from first project.
                """);

        var exitCode = await context.RunAsync($"--input-dir={context.GetAbsolutePath("site")}", "build", "--dev");
        Assert.AreEqual(0, exitCode);

        var nsHtmlPath = context.GetAbsolutePath($"site/.lunet/build/www/api/{UidHelper.Handleize("SharedNs")}/index.html");
        var html = WebUtility.HtmlDecode(File.ReadAllText(nsHtmlPath));

        // First project wins
        StringAssert.Contains("Summary from first project.", html);
        StringAssert.DoesNotContain("Different summary from second project.", html);

        // Warning must name both projects for summary, and must NOT warn about identical remarks
        var warnings = string.Join(
            Environment.NewLine,
            context.Logs.Where(x => x.Level == LogLevel.Warn).Select(x => x.Message));
        StringAssert.Contains("SharedFirst", warnings);
        StringAssert.Contains("SharedSecond", warnings);
        StringAssert.Contains("summary", warnings);
        StringAssert.DoesNotContain("Conflicting remarks", warnings);
    }

    private static void WriteTwoProjectSite(PhysicalLunetAppTestContext context, string? firstApiDocs, string? secondApiDocs)
    {
        context.WriteAllText(
            "site/config.scriban",
            """
            baseurl = "https://example.test"
            title = "Shared Docs API"

            with api.dotnet
              title = "Shared Docs API"
              path = "/api"
              properties = { TargetFramework: "net10.0" }
              projects = [
                {
                  name: "SharedFirst",
                  path: "../src/SharedFirst/SharedFirst.csproj"
                },
                {
                  name: "SharedSecond",
                  path: "../src/SharedSecond/SharedSecond.csproj"
                }
              ]
            end
            """);

        context.WriteAllText("site/readme.md", "---\ntitle: Home\n---\n# Home\n");
        context.WriteAllText("site/.lunet/layouts/_default.sbn-html", "<!doctype html><html><body>{{ content }}</body></html>");

        context.WriteAllText(
            "src/SharedFirst/SharedFirst.csproj",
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
            "src/SharedFirst/First.cs",
            """
            namespace SharedNs;

            /// <summary>First type.</summary>
            public class FirstType { }

            /// <summary>Generic box type.</summary>
            public class GenericBox<T> { }
            """);

        if (firstApiDocs is not null)
        {
            context.WriteAllText("src/SharedFirst/apidocs/SharedNs.md", firstApiDocs);
        }

        context.WriteAllText(
            "src/SharedSecond/SharedSecond.csproj",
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
            "src/SharedSecond/Second.cs",
            """
            namespace SharedNs;

            /// <summary>Second type referencing <xref:SharedNs.FirstType>.</summary>
            public class SecondType { }
            """);

        if (secondApiDocs is not null)
        {
            context.WriteAllText("src/SharedSecond/apidocs/SharedNs.md", secondApiDocs);
        }
    }
}
