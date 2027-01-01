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
public class TestApiDotNetReferencedProjectAndDuplicateUids
{
    [Test]
    public async Task TestProjectReferenceTypesPreserveXmlDocSummaries()
    {
        using var context = new PhysicalLunetAppTestContext();
        context.WriteAllText(
            "site/config.scriban",
            """
            baseurl = "https://example.test"
            title = "ProjectReference XML Docs"
            basepath = "/docs"

            with api.dotnet
              title = "ProjectReference XML Docs"
              path = "/api"
              properties = { TargetFramework: "net10.0" }
              projects = [
                {
                  name: "AppLib",
                  path: "../src/AppLib/AppLib.csproj",
                  references: ["CoreLib"]
                }
              ]
            end
            """);

        context.WriteAllText("site/readme.md", """
            ---
            title: Home
            ---
            [Value](xref:CoreLib.Extensions.set_Value(CoreLib.CoreThing,System.Int32))
            [Count](xref:CoreLib.Extensions.set_Count(System.Int32))

            {{ (apiref "CoreLib.Extensions.set_Count(System.Int32)").uid }}
            """);
        context.WriteAllText("site/.lunet/layouts/_default.sbn-html", "<!doctype html><html><body>{{ content }}</body></html>");

        context.WriteAllText(
            "src/CoreLib/CoreLib.csproj",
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
            "src/CoreLib/CoreThing.cs",
            """
            namespace CoreLib;

            /// <summary>CoreThing summary from CoreLib XML docs.</summary>
            public sealed class CoreThing
            {
                /// <summary>Computes a core value from XML docs.</summary>
                public int Compute() => 42;
            }

            public static class Extensions
            {
                extension(CoreThing thing)
                {
                    public int Value { get => 0; set { } }
                    public static int Count { get => 0; set { } }
                    public int Secret { private get => 0; set { } }
                    public int Readable { get => 0; private set { } }
                }
            }
            """);

        context.WriteAllText(
            "src/AppLib/AppLib.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\CoreLib\CoreLib.csproj" />
              </ItemGroup>
            </Project>
            """);

        context.WriteAllText(
            "src/AppLib/AppThing.cs",
            """
            using CoreLib;

            namespace AppLib;

            /// <summary>See <see cref='Extensions.extension(CoreThing).Value'/> and
            /// <see cref = "Extensions.extension(CoreThing).Secret"/>.</summary>
            public sealed class AppThing
            {
                /// <summary>Creates a CoreThing.</summary>
                public CoreThing Create() => new();
            }
            """);

        var exitCode = await context.RunAsync($"--input-dir={context.GetAbsolutePath("site")}", "build", "--dev");
        Assert.AreEqual(0, exitCode);
        Assert.IsFalse(context.HasErrors);

        var coreThingHtml = WebUtility.HtmlDecode(File.ReadAllText(
            context.GetAbsolutePath($"site/.lunet/build/www/api/{UidHelper.Handleize("CoreLib.CoreThing")}/index.html")));
        StringAssert.Contains("CoreThing summary from CoreLib XML docs.", coreThingHtml);
        StringAssert.Contains("Computes a core value from XML docs.", coreThingHtml);

        string Page(string uid) => context.GetAbsolutePath($"site/.lunet/build/www/api/{UidHelper.Handleize(uid)}/index.html");
        var home = File.ReadAllText(context.GetAbsolutePath("site/.lunet/build/www/index.html"));
        StringAssert.Contains("CoreLib.Extensions.get_Count", home);
        var appHtml = WebUtility.HtmlDecode(File.ReadAllText(Page("AppLib.AppThing")));
        StringAssert.Contains($"/docs/api/{UidHelper.Handleize("CoreLib.Extensions.set_Secret(CoreLib.CoreThing,System.Int32)")}/", appHtml);
        StringAssert.Contains($"/docs/api/{UidHelper.Handleize("CoreLib.Extensions.get_Value(CoreLib.CoreThing)")}/", appHtml);
        Assert.IsFalse(File.Exists(Page("CoreLib.Extensions.get_Secret(CoreLib.CoreThing)")));
        Assert.IsFalse(File.Exists(Page("CoreLib.Extensions.set_Readable(CoreLib.CoreThing,System.Int32)")));
        foreach (var (getter, setter) in new[]
                 {
                     ("CoreLib.Extensions.get_Value(CoreLib.CoreThing)", "CoreLib.Extensions.set_Value(CoreLib.CoreThing,System.Int32)"),
                     ("CoreLib.Extensions.get_Count", "CoreLib.Extensions.set_Count(System.Int32)"),
                 })
        {
            var target = $"/docs/api/{UidHelper.Handleize(getter)}/";
            Assert.IsTrue(File.Exists(Page(getter)));
            StringAssert.Contains($"url={target}", File.ReadAllText(Page(setter)));
            StringAssert.Contains($"href=\"{target}\"", home);
            StringAssert.Contains($"href=\"{target}\"", coreThingHtml);
            StringAssert.DoesNotContain(UidHelper.Handleize(setter), coreThingHtml);
        }
    }

    [Test]
    public async Task TestSharedReferenceAcrossTwoProjectsDeduplicatesWithoutError()
    {
        using var context = new PhysicalLunetAppTestContext();
        context.WriteAllText(
            "site/config.scriban",
            """
            baseurl = "https://example.test"
            title = "Shared Reference API"

            with api.dotnet
              title = "Shared Reference API"
              path = "/api"
              properties = { TargetFramework: "net10.0" }
              references = ["CommonLib"]
              projects = [
                {
                  name: "ProjectOne",
                  path: "../src/ProjectOne/ProjectOne.csproj"
                },
                {
                  name: "ProjectTwo",
                  path: "../src/ProjectTwo/ProjectTwo.csproj"
                }
              ]
            end
            """);

        context.WriteAllText("site/readme.md", "---\ntitle: Home\n---\n# Home\n");
        context.WriteAllText("site/.lunet/layouts/_default.sbn-html", "<!doctype html><html><body>{{ content }}</body></html>");

        context.WriteAllText(
            "src/CommonLib/CommonLib.csproj",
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
            "src/CommonLib/SharedWidget.cs",
            """
            namespace CommonLib;

            /// <summary>Shared widget summary.</summary>
            public sealed class SharedWidget
            {
                /// <summary>Runs the shared widget.</summary>
                public void Run() { }
            }
            """);

        context.WriteAllText(
            "src/ProjectOne/ProjectOne.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\CommonLib\CommonLib.csproj" />
              </ItemGroup>
            </Project>
            """);

        context.WriteAllText(
            "src/ProjectOne/One.cs",
            """
            using CommonLib;
            namespace ProjectOne;
            /// <summary>One type.</summary>
            public sealed class OneType { public SharedWidget Get() => new(); }
            """);

        context.WriteAllText(
            "src/ProjectTwo/ProjectTwo.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\CommonLib\CommonLib.csproj" />
              </ItemGroup>
            </Project>
            """);

        context.WriteAllText(
            "src/ProjectTwo/Two.cs",
            """
            using CommonLib;
            namespace ProjectTwo;
            /// <summary>Two type.</summary>
            public sealed class TwoType { public SharedWidget Get() => new(); }
            """);

        var exitCode = await context.RunAsync($"--input-dir={context.GetAbsolutePath("site")}", "build", "--dev");
        Assert.AreEqual(0, exitCode);
        Assert.IsFalse(context.HasErrors, "Same UID from the same referenced assembly must not be logged as an error.");

        var errors = string.Join(Environment.NewLine, context.Logs.Where(x => x.Level == LogLevel.Error).Select(x => x.Message));
        StringAssert.DoesNotContain("already registered", errors);

        var widgetHtml = WebUtility.HtmlDecode(File.ReadAllText(
            context.GetAbsolutePath($"site/.lunet/build/www/api/{UidHelper.Handleize("CommonLib.SharedWidget")}/index.html")));
        StringAssert.Contains("Shared widget summary.", widgetHtml);
    }

    [Test]
    public async Task TestConflictingUidAcrossDifferentAssembliesReportsErrorNamingBoth()
    {
        using var context = new PhysicalLunetAppTestContext();
        context.WriteAllText(
            "site/config.scriban",
            """
            baseurl = "https://example.test"
            title = "Conflicting UIDs"

            with api.dotnet
              title = "Conflicting UIDs"
              path = "/api"
              properties = { TargetFramework: "net10.0" }
              projects = [
                {
                  name: "DupAlpha",
                  path: "../src/DupAlpha/DupAlpha.csproj"
                },
                {
                  name: "DupBeta",
                  path: "../src/DupBeta/DupBeta.csproj"
                }
              ]
            end
            """);

        context.WriteAllText("site/readme.md", "---\ntitle: Home\n---\n# Home\n");
        context.WriteAllText("site/.lunet/layouts/_default.sbn-html", "<!doctype html><html><body>{{ content }}</body></html>");

        context.WriteAllText(
            "src/DupAlpha/DupAlpha.csproj",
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
            "src/DupAlpha/Collision.cs",
            """
            namespace ConflictNs;
            /// <summary>Alpha duplicate.</summary>
            public sealed class DuplicateType { }
            """);

        context.WriteAllText(
            "src/DupBeta/DupBeta.csproj",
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
            "src/DupBeta/Collision.cs",
            """
            namespace ConflictNs;
            /// <summary>Beta duplicate.</summary>
            public sealed class DuplicateType { }
            """);

        var exitCode = await context.RunAsync($"--input-dir={context.GetAbsolutePath("site")}", "build", "--dev");
        Assert.AreNotEqual(0, exitCode, "Different assemblies registering the same UID must fail with an error.");
        Assert.IsTrue(context.HasErrors);

        var errors = string.Join(Environment.NewLine, context.Logs.Where(x => x.Level == LogLevel.Error).Select(x => x.Message));
        StringAssert.Contains("ConflictNs.DuplicateType", errors);
        StringAssert.Contains("DupAlpha", errors);
        StringAssert.Contains("DupBeta", errors);
    }

    [Test]
    public async Task TestSameAssemblyDuplicateUidPrefersDocumentedEntryOverUndocumentedOne()
    {
        using var context = new PhysicalLunetAppTestContext();
        context.WriteAllText(
            "site/config.scriban",
            """
            baseurl = "https://example.test"
            title = "Prefer Documented Duplicate"

            with api.dotnet
              title = "Prefer Documented Duplicate"
              path = "/api"
              properties = { TargetFramework: "net10.0" }
              projects = [
                {
                  name: "ConsumerFirst",
                  path: "../src/ConsumerFirst/ConsumerFirst.csproj",
                  references: ["BaseLib"]
                },
                {
                  name: "BaseLib",
                  path: "../src/BaseLib/BaseLib.csproj"
                }
              ]
            end
            """);

        context.WriteAllText("site/readme.md", "---\ntitle: Home\n---\n# Home\n");
        context.WriteAllText("site/.lunet/layouts/_default.sbn-html", "<!doctype html><html><body>{{ content }}</body></html>");

        context.WriteAllText(
            "src/BaseLib/BaseLib.csproj",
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
            "src/BaseLib/BaseThing.cs",
            """
            namespace BaseLib;

            /// <summary>BaseThing documented in BaseLib.</summary>
            public sealed class BaseThing { }
            """);

        context.WriteAllText(
            "src/BaseLib/apidocs/BaseLib.BaseThing.md",
            """
            ---
            uid: BaseLib.BaseThing
            ---

            # Remarks
            Extra remarks only present when BaseLib itself is extracted.
            """);

        context.WriteAllText(
            "src/ConsumerFirst/ConsumerFirst.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\BaseLib\BaseLib.csproj" />
              </ItemGroup>
            </Project>
            """);

        context.WriteAllText(
            "src/ConsumerFirst/Consumer.cs",
            """
            using BaseLib;
            namespace ConsumerFirst;
            /// <summary>Consumer type.</summary>
            public sealed class Consumer { public BaseThing Get() => new(); }
            """);

        var exitCode = await context.RunAsync($"--input-dir={context.GetAbsolutePath("site")}", "build", "--dev");
        Assert.AreEqual(0, exitCode);
        Assert.IsFalse(context.HasErrors);

        var baseThingHtml = WebUtility.HtmlDecode(File.ReadAllText(
            context.GetAbsolutePath($"site/.lunet/build/www/api/{UidHelper.Handleize("BaseLib.BaseThing")}/index.html")));
        StringAssert.Contains("BaseThing documented in BaseLib.", baseThingHtml);
        StringAssert.Contains("Extra remarks only present when BaseLib itself is extracted.", baseThingHtml);
    }
}
