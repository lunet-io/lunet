// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Lunet.Api.DotNet;
using Lunet.Core;
using Lunet.Tests.Infrastructure;
using Microsoft.Data.Sqlite;

namespace Lunet.Tests.Api.DotNet;

[NonParallelizable]
public class TestApiDotNetEndToEndModernCSharp
{
    private static readonly (string Type, string UidContains, string SyntaxFragment)[] ExpectedFeatureSyntax =
    [
        ("Class", "ApiE2E.RecordClass", "record RecordClass(int Value)"),
        ("Struct", "ReadonlyRecordStruct", "readonly record struct ReadonlyRecordStruct(int Value)"),
        ("Property", "RequiredAndInit.Name", "required string Name { get; init; }"),
        ("Method", "RefFeatures.RefReadonlyReturn", "ref readonly int RefReadonlyReturn(ref readonly int value)"),
        ("Method", "RefFeatures.ScopedIn", "ScopedIn(scoped in int value)"),
        ("Method", "NullableApi`1.Echo", "TRef? Echo(TRef? value)"),
        ("Class", "PrimaryCtorClass", "class PrimaryCtorClass(string name)"),
        ("Struct", "PrimaryCtorStruct", "readonly struct PrimaryCtorStruct(int value)"),
        ("Field", "NativeAndFunctionPointers.NativeIntField", "nint NativeIntField"),
        ("Field", "NativeAndFunctionPointers.Callback", "delegate* unmanaged[Cdecl]<int, void> Callback"),
        ("Method", "IStaticMath`1.Create", "static abstract TSelf Create()"),
        ("Method", "IDefaultInterfaceMember.Implemented", "void Implemented()"),
        ("Operator", "op_CheckedAddition", "operator checked +"),
        ("Operator", "op_UnsignedRightShift", "operator >>>"),
        ("Interface", "IAllowsRefStruct", "allows ref struct"),
        ("Method", "ParamsCollectionFeature.Accept", "params ReadOnlySpan<int> values"),
        ("Method", "TupleHelpers.CreatePair", "(string Name, T Value) CreatePair"),
        ("Method", "TupleHelpers.SplitRgb", "(byte R, byte G, byte B) SplitRgb"),
    ];

    private static readonly (string Uid, string Type, string Name, string Syntax)[] ExpectedExtensionMembers =
    [
        ("ApiE2E.CSharp14ExtensionMembers.TripleValue(ApiE2E.RecordClass,System.Int32)", "Method", "extension(RecordClass).TripleValue(Int32)",
            """
            extension(RecordClass source)
            {
                public int TripleValue(int offset)
            }
            """),
        ("ApiE2E.CSharp14ExtensionMembers.get_Doubled(ApiE2E.RecordClass)", "Property", "extension(RecordClass).Doubled",
            """
            extension(RecordClass source)
            {
                public int Doubled { get; }
            }
            """),
        ("ApiE2E.CSharp14ExtensionMembers.get_Tag(ApiE2E.RecordClass)", "Property", "extension(RecordClass).Tag",
            """
            extension(RecordClass source)
            {
                public string Tag { get; set; }
            }
            """),
        ("ApiE2E.CSharp14ExtensionMembers.Create(System.Int32)", "Method", "extension(RecordClass).Create(Int32)",
            """
            extension(RecordClass source)
            {
                public static RecordClass Create(int value)
            }
            """),
        ("ApiE2E.CSharp14ExtensionMembers.get_Default", "Property", "extension(RecordClass).Default",
            """
            extension(RecordClass source)
            {
                public static RecordClass Default { get; }
            }
            """),
        ("ApiE2E.CSharp14ExtensionMembers.op_Addition(ApiE2E.RecordClass,ApiE2E.RecordClass)", "Operator", "extension(RecordClass).Addition(RecordClass, RecordClass)",
            """
            extension(RecordClass source)
            {
                public static RecordClass operator +(RecordClass left, RecordClass right)
            }
            """),
        ("ApiE2E.CSharp14ExtensionMembers.op_SubtractionAssignment(ApiE2E.RecordClass,System.Int32)", "Operator", "extension(RecordClass).SubtractionAssignment(Int32)",
            """
            extension(RecordClass source)
            {
                public void operator -=(int amount)
            }
            """),
        ("ApiE2E.CSharp14ExtensionMembers.Convert``2(ApiE2E.NullableApi{``0},``0,``1)", "Method", "extension<TItem>(NullableApi<TItem>).Convert<TOther>(TItem, TOther)",
            """
            extension<TItem>(NullableApi<TItem> api)
                where TItem : class
            {
                public TOther Convert<TOther>(TItem item, TOther other)
                    where TOther : struct
            }
            """),
        ("ApiE2E.CSharp14ExtensionMembers.get_Empty``1", "Property", "extension<TItem>(NullableApi<TItem>).Empty",
            """
            extension<TItem>(NullableApi<TItem> api)
                where TItem : class
            {
                public static NullableApi<TItem> Empty { get; }
            }
            """),
        ("ApiE2E.CSharp14ExtensionMembers.get_Answer", "Property", "extension(Int32).Answer",
            """
            extension(int)
            {
                public static int Answer { get; }
            }
            """),
    ];

    private PhysicalLunetAppTestContext _context = null!;
    private JsonDocument _intermediateModel = null!;
    private Dictionary<string, JsonElement> _itemsByUid = null!;
    private string _outputRoot = null!;

    [OneTimeSetUp]
    public async Task SetupAsync()
    {
        _context = new PhysicalLunetAppTestContext();
        WriteTestSiteAndProject(_context);

        var siteDirectory = _context.GetAbsolutePath("site");
        var exitCode = await _context.RunAsync($"--input-dir={siteDirectory}", "build", "--dev");
        Assert.AreEqual(0, exitCode, "lunet build should succeed for API integration site.");

        var cachePath = _context.GetAbsolutePath("site/.lunet/build/cache/api/dotnet/ApiE2ESample.api.json");
        Assert.IsTrue(File.Exists(cachePath), $"Expected API cache file not found at `{cachePath}`.");
        _intermediateModel = JsonDocument.Parse(File.ReadAllText(cachePath));
        _itemsByUid = BuildItemIndex(_intermediateModel);
        _outputRoot = _context.GetAbsolutePath("site/.lunet/build/www");
    }

    [OneTimeTearDown]
    public void TearDown()
    {
        _intermediateModel?.Dispose();
        _context?.Dispose();
    }

    [Test]
    public void TestBuildGeneratesApiRootNamespaceAndMemberPages()
    {
        Assert.IsTrue(File.Exists(Path.Combine(_outputRoot, "api", "index.html")));
        Assert.IsTrue(File.Exists(Path.Combine(_outputRoot, "api", UidHelper.Handleize("ApiE2E"), "index.html")));
        Assert.IsTrue(File.Exists(Path.Combine(_outputRoot, "api", UidHelper.Handleize("ApiE2E.RecordClass"), "index.html")));
    }

    [Test]
    public void TestLongMemberUidUsesCappedAndStableSlug()
    {
        var longMethodItem = FindSingleItem("Method", "LongPathStress.Create");
        var uid = longMethodItem.GetProperty("uid").GetString();
        Assert.That(uid, Is.Not.Null.And.Not.Empty);

        var legacySlug = UidHelper.Handleize(uid!);
        Assert.Greater(legacySlug.Length, 255, "Expected test UID to exceed Windows path segment limits before slug capping.");

        var slug = ApiDotNetSlugGenerator.BuildSlug(uid!, ApiDotNetSlugGenerator.DefaultMaxLength);
        Assert.LessOrEqual(slug.Length, ApiDotNetSlugGenerator.DefaultMaxLength);
        Assert.AreEqual(slug, ApiDotNetSlugGenerator.BuildSlug(uid!, ApiDotNetSlugGenerator.DefaultMaxLength));

        var outputFile = Path.Combine(_outputRoot, "api", slug, "index.html");
        Assert.IsTrue(File.Exists(outputFile), $"Expected rendered API page for long uid at `{outputFile}`.");
    }

    [Test]
    public void TestIntermediateModelContainsModernLanguageFeatureSyntax()
    {
        foreach (var (type, uidContains, syntaxFragment) in ExpectedFeatureSyntax)
        {
            var item = FindSingleItem(type, uidContains);
            var syntax = GetSyntaxContent(item);
            StringAssert.Contains(syntaxFragment, syntax, $"Expected `{syntaxFragment}` in intermediate syntax for `{uidContains}`.");
        }
    }

    [Test]
    public void TestRenderedPagesContainModernLanguageFeatureSyntax()
    {
        foreach (var (type, uidContains, syntaxFragment) in ExpectedFeatureSyntax)
        {
            var item = FindSingleItem(type, uidContains);
            var uid = item.GetProperty("uid").GetString();
            Assert.That(uid, Is.Not.Null.And.Not.Empty);
            var html = ReadRenderedHtmlByUid(uid!);
            StringAssert.Contains(syntaxFragment, html, $"Expected `{syntaxFragment}` in rendered page for `{uidContains}`.");
        }
    }

    [Test]
    public void TestRenderedPagesContainExtensionAndExplicitInterfaceSections()
    {
        var recordClassPage = ReadRenderedHtmlByUid("ApiE2E.RecordClass");
        StringAssert.Contains("Extensions", recordClassPage);
        StringAssert.Contains("DoubleValue(RecordClass)", recordClassPage);

        var explicitImplementerPage = ReadRenderedHtmlByUid("ApiE2E.ExplicitImplementer");
        StringAssert.Contains("Explicit Interface Implementation Methods", explicitImplementerPage);
        StringAssert.Contains("Execute()", explicitImplementerPage);
    }

    [TestCase("ApiE2E.IBox", new[] { "OpenBox" })]
    [TestCase("ApiE2E.IBox`1", new[] { "FillBox", "FillNullableBox", "FillStructBox" })]
    [TestCase("ApiE2E.IPair`2", new[] { "JoinPair", "SwapPair", "JoinUnicodePair" })]
    [TestCase("ApiE2E.Outer`1.Inner`1", new[] { "VisitInner" })]
    [TestCase("ApiE2E.Outer`1.Plain", new[] { "VisitPlain" })]
    public void TestTypePageListsOnlyExtensionsOfTheWholeType(string typeUid, string[] expectedMethods)
    {
        var page = ReadRenderedHtmlByUid(typeUid);
        var sectionStart = page.IndexOf("data-api-dotnet-members=\"extensions\"", StringComparison.Ordinal);
        Assert.GreaterOrEqual(sectionStart, 0, $"Expected an Extensions section in the page of `{typeUid}`.");

        // Extensions are the last member section of these types.
        var listedMethods = Regex.Matches(page[sectionStart..], "<code class=\"api-dotnet-member-name\">(\\w+)")
            .Select(match => match.Groups[1].Value);
        CollectionAssert.AreEquivalent(expectedMethods, listedMethods);
    }

    [Test]
    public void TestCSharp14ExtensionMembersAreChildrenOfTheDeclaringClass()
    {
        Assert.IsFalse(_itemsByUid.Values.Any(item => item.GetProperty("type").GetString() == "Default"));

        // No compiler-generated marker type (`<G>$...`) or implementation method shows up as an extra entry.
        Assert.IsFalse(_itemsByUid.Keys.Any(uid => uid.Contains("<G>$", StringComparison.Ordinal)));
        Assert.IsFalse(GetChildUids("ApiE2E").Any(uid => uid.Contains("<G>$", StringComparison.Ordinal)));
        CollectionAssert.AreEquivalent(
            ExpectedExtensionMembers.Select(member => member.Uid),
            GetChildUids("ApiE2E.CSharp14ExtensionMembers"));

        StringAssert.Contains(
            "static class CSharp14ExtensionMembers",
            GetSyntaxContent(FindSingleItem("Class", "ApiE2E.CSharp14ExtensionMembers")));
    }

    [Test]
    public void TestCSharp14ExtensionMembersAreRendered()
    {
        var declaringPage = ReadRenderedHtmlByUid("ApiE2E.CSharp14ExtensionMembers");
        foreach (var (uid, type, name, syntax) in ExpectedExtensionMembers)
        {
            var item = _itemsByUid[uid];
            Assert.AreEqual(type, item.GetProperty("type").GetString(), uid);
            Assert.AreEqual(name, item.GetProperty("name").GetString(), uid);
            Assert.AreEqual(syntax.ReplaceLineEndings("\n"), GetSyntaxContent(item), uid);
            StringAssert.Contains($"<code class=\"api-dotnet-member-name\">{name}</code>", declaringPage);

            var memberPage = ReadRenderedHtmlByUid(uid);
            StringAssert.Contains($"{name} {type}", memberPage);
            StringAssert.Contains(syntax.ReplaceLineEndings("\n"), memberPage.ReplaceLineEndings("\n"));
        }
    }

    [Test]
    public void TestCSharp14ExtensionMembersAreListedOnTheExtendedType()
    {
        var page = ReadRenderedHtmlByUid("ApiE2E.RecordClass");
        var extensions = page[page.IndexOf("data-api-dotnet-members=\"extensions\"", StringComparison.Ordinal)..];
        StringAssert.Contains(">DoubleValue(RecordClass)</code>", extensions);
        foreach (var (_, _, name, _) in ExpectedExtensionMembers.Where(member => member.Name.StartsWith("extension(RecordClass)", StringComparison.Ordinal)))
        {
            StringAssert.Contains($">{name}</code>", extensions);
        }
    }

    [Test]
    public void TestGenericExtensionBlocksAreListedOnTheOpenType()
    {
        var page = ReadRenderedHtmlByUid("ApiE2E.NullableApi`1");
        StringAssert.Contains(">extension<TItem>(NullableApi<TItem>).Convert<TOther>(TItem, TOther)</code>", page);
        StringAssert.Contains(">extension<TItem>(NullableApi<TItem>).Empty</code>", page);
        StringAssert.Contains(">ClassicConvert<TItem, TOther>", page);
    }

    [Test]
    public void TestCSharp14ExtensionMembersIncludeTheDocumentationOfTheBlock()
    {
        var method = _itemsByUid["ApiE2E.CSharp14ExtensionMembers.TripleValue(ApiE2E.RecordClass,System.Int32)"];
        Assert.AreEqual("Triples the value.", method.GetProperty("summary").GetString());
        AssertParameters(method, "parameters", ("source", "ApiE2E.RecordClass", "The extended record."), ("offset", "System.Int32", "What to add."));

        // Only the block is documented.
        var property = _itemsByUid["ApiE2E.CSharp14ExtensionMembers.get_Doubled(ApiE2E.RecordClass)"];
        Assert.AreEqual("Extends records.", property.GetProperty("summary").GetString());
        AssertParameters(property, "parameters", ("source", "ApiE2E.RecordClass", "The extended record."));

        // The receiver has the same form as in the equivalent classic extension method.
        var generic = _itemsByUid["ApiE2E.CSharp14ExtensionMembers.Convert``2(ApiE2E.NullableApi{``0},``0,``1)"];
        var classic = _itemsByUid["ApiE2E.RecordClassExtensions.ClassicConvert``2(ApiE2E.NullableApi{``0},``0,``1)"];
        AssertParameters(generic, "parameters", ("api", "ApiE2E.NullableApi{{TItem}}", null), ("item", "{TItem}", null), ("other", "{TOther}", null));
        AssertParameters(classic, "parameters", ("api", "ApiE2E.NullableApi{{TItem}}", null), ("item", "{TItem}", null), ("other", "{TOther}", null));
        AssertParameters(generic, "typeParameters", ("TItem", null, "The item type."), ("TOther", null, "The other type."));

        var create = _itemsByUid["ApiE2E.CSharp14ExtensionMembers.Create(System.Int32)"];
        AssertParameters(create, "parameters", ("value", "System.Int32", null));
        var addition = _itemsByUid["ApiE2E.CSharp14ExtensionMembers.op_Addition(ApiE2E.RecordClass,ApiE2E.RecordClass)"];
        AssertParameters(addition, "parameters", ("left", "ApiE2E.RecordClass", null), ("right", "ApiE2E.RecordClass", null));
        StringAssert.DoesNotContain("id=\"parameters\"", ReadRenderedHtmlByUid("ApiE2E.CSharp14ExtensionMembers.get_Answer"));
        StringAssert.DoesNotContain("id=\"parameters\"", ReadRenderedHtmlByUid("ApiE2E.CSharp14ExtensionMembers.get_Default"));
    }

    [Test]
    public void TestCrefsToCSharp14ExtensionMembersAreResolved()
    {
        var page = ReadRenderedHtmlByUid("ApiE2E.XrefToExtensionMembers");
        StringAssert.DoesNotContain("<G>$", page);
        foreach (var uid in new[]
                 {
                     "ApiE2E.CSharp14ExtensionMembers.TripleValue(ApiE2E.RecordClass,System.Int32)",
                     "ApiE2E.CSharp14ExtensionMembers.get_Doubled(ApiE2E.RecordClass)",
                     "ApiE2E.CSharp14ExtensionMembers.get_Tag(ApiE2E.RecordClass)",
                 })
        {
            StringAssert.Contains($"/api/{UidHelper.Handleize(uid)}/", page);
        }
    }

    [Test]
    public void TestValueTupleMembersGenerateValidApiPages()
    {
        var tupleHelpersType = FindSingleItem("Class", "ApiE2E.TupleHelpers");
        var syntax = GetSyntaxContent(tupleHelpersType);
        StringAssert.Contains("static class TupleHelpers", syntax);

        var createPairMethod = FindSingleItem("Method", "TupleHelpers.CreatePair");
        var createPairSyntax = GetSyntaxContent(createPairMethod);
        StringAssert.Contains("(string Name, T Value)", createPairSyntax);

        var splitRgbMethod = FindSingleItem("Method", "TupleHelpers.SplitRgb");
        var splitRgbSyntax = GetSyntaxContent(splitRgbMethod);
        StringAssert.Contains("(byte R, byte G, byte B)", splitRgbSyntax);

        var tupleHelpersPage = ReadRenderedHtmlByUid("ApiE2E.TupleHelpers");
        StringAssert.Contains("TupleHelpers Class", tupleHelpersPage);
        StringAssert.Contains("CreatePair", tupleHelpersPage);
        StringAssert.Contains("SplitRgb", tupleHelpersPage);
    }

    [Test]
    public void TestApiIndexAndNamespacePagesContainExpectedStructure()
    {
        var apiIndexPath = Path.Combine(_outputRoot, "api", "index.html");
        var apiIndex = WebUtility.HtmlDecode(File.ReadAllText(apiIndexPath));
        StringAssert.Contains("Namespaces", apiIndex);
        StringAssert.Contains("ApiE2E", apiIndex);

        var namespacePage = ReadRenderedHtmlByUid("ApiE2E");
        StringAssert.Contains("ApiE2E Namespace", namespacePage);
        StringAssert.Contains("Classes", namespacePage);
        StringAssert.Contains("Structs", namespacePage);
        StringAssert.Contains("Interfaces", namespacePage);
        StringAssert.Contains("CSharp14ExtensionMembers", namespacePage);
    }

    [Test]
    public void TestConfiguredReferencedAssemblyGeneratesExternalApiPages()
    {
        const string uid = "NuGet.Versioning.NuGetVersion";

        Assert.IsTrue(_itemsByUid.TryGetValue(uid, out var nuGetVersionItem), $"Expected referenced assembly uid `{uid}` in API model.");
        Assert.AreEqual("Class", nuGetVersionItem.GetProperty("type").GetString());

        var syntax = GetSyntaxContent(nuGetVersionItem);
        StringAssert.Contains("class NuGetVersion", syntax);

        if (nuGetVersionItem.TryGetProperty("summary", out var summaryProperty))
        {
            var summary = summaryProperty.GetString();
            Assert.That(summary, Is.Not.Null.And.Not.Empty, "Expected XML documentation summary for referenced package type.");
        }

        var page = ReadRenderedHtmlByUid(uid);
        StringAssert.Contains("NuGetVersion Class", page);
    }

    [Test]
    public void TestGeneratedApiPagesExposeMenuHierarchy()
    {
        var apiRootPage = ReadRenderedApiRootHtml();
        StringAssert.Contains("API Reference", apiRootPage);
        StringAssert.Contains("ApiE2E", apiRootPage);
        StringAssert.Contains("RecordClass", apiRootPage);

        var recordClassPage = ReadRenderedHtmlByUid("ApiE2E.RecordClass");
        StringAssert.Contains("breadcrumb", recordClassPage);
        StringAssert.Contains("API Reference", recordClassPage);
        StringAssert.Contains("ApiE2E", recordClassPage);

        var namespacePage = ReadRenderedHtmlByUid("ApiE2E");
        StringAssert.Contains("bi-diagram-3", namespacePage);

        var refFeaturesPage = ReadRenderedHtmlByUid("ApiE2E.RefFeatures");
        StringAssert.Contains("Methods", refFeaturesPage);
        StringAssert.Contains("RefReadonlyReturn", refFeaturesPage);
        StringAssert.Contains("bi-gear", refFeaturesPage);
    }

    [Test]
    public void TestApiKindIconsCanBeConfiguredFromApiDotNetConfig()
    {
        var namespacePage = ReadRenderedHtmlByUid("ApiE2E");
        StringAssert.Contains("bi-lightning-charge", namespacePage);
    }

    [Test]
    public void TestTypeMemberGroupMenuLinksTargetMemberSections()
    {
        var typeUid = FindTypeUidWithMemberKinds("Constructor", "Property");
        var typePage = ReadRenderedHtmlByUid(typeUid);
        var typeUrl = $"/api/{UidHelper.Handleize(typeUid)}/";

        StringAssert.Contains($"href='{typeUrl}#constructors'", typePage);
        StringAssert.Contains($"href='{typeUrl}#properties'", typePage);

        // Ensure that the anchors exist in the rendered content.
        StringAssert.Contains("id=\"constructors\"", typePage);
        StringAssert.Contains("id=\"properties\"", typePage);
    }

    [Test]
    public void TestTypeAndNamespacePagesIncludeMemberFilterUi()
    {
        var typeUid = FindTypeUidWithMemberKinds("Constructor", "Method");
        var typePage = ReadRenderedHtmlByUid(typeUid);
        StringAssert.Contains("data-api-dotnet-filter", typePage);
        StringAssert.Contains("api-dotnet-member-filter-input", typePage);

        var namespacePage = ReadRenderedHtmlByUid("ApiE2E");
        StringAssert.Contains("data-api-dotnet-filter", namespacePage);
    }

    [Test]
    public void TestApiMemberListsRenderAsHtmlWithoutEscapedTableCells()
    {
        var namespacePage = ReadRenderedHtmlByUid("ApiE2E");
        StringAssert.DoesNotContain("&lt;td&gt;", namespacePage);
        StringAssert.DoesNotContain("<pre><code>    &lt;td&gt;", namespacePage);
        StringAssert.Contains("api-dotnet-members", namespacePage);
        StringAssert.Contains("api-dotnet-member-item", namespacePage);
        StringAssert.Contains("list-group", namespacePage);
    }

    [Test]
    public void TestApiDotNetUiModuleIsBundledOnce()
    {
        var typePage = ReadRenderedHtmlByUid("ApiE2E.RecordClass");
        StringAssert.Contains("lunet-api-dotnet-ui.js", typePage);
    }

    [Test]
    public void TestRenderedPagesDoNotContainRawXrefTags()
    {
        var page = ReadRenderedHtmlByUid("ApiE2E.XrefInSummarySample");
        StringAssert.DoesNotContain("<xref ", page, "Rendered HTML should not contain raw <xref> tags.");
        StringAssert.DoesNotContain("</xref>", page, "Rendered HTML should not contain raw </xref> tags.");
        StringAssert.Contains("/api/ApiE2E.IExplicitContract/", page, "Expected <see cref> xref to be resolved to a local API link.");
    }

    [Test]
    public void TestConfiguredExternalApiMappingsResolveXrefsToRemoteLunetUrls()
    {
        var namespacePage = ReadRenderedHtmlByUid("ApiE2E");
        StringAssert.Contains("https://external.example/api/External.Library.Widget/", namespacePage);
        StringAssert.Contains("External.Library.Widget[]", namespacePage);
    }

    [Test]
    public void TestSearchIndexesGeneratedApiPages()
    {
        var searchDbPath = Path.Combine(_outputRoot, "js", "lunet-search.sqlite");
        Assert.IsTrue(File.Exists(searchDbPath), $"Expected search database not found at `{searchDbPath}`.");

        Assert.Greater(
            ExecuteScalar(searchDbPath, "SELECT COUNT(*) FROM pages WHERE url LIKE '/api/%';"),
            0,
            "Expected generated API pages to be indexed in search database.");

        var setterUrl = $"/api/{UidHelper.Handleize("ApiE2E.CSharp14ExtensionMembers.set_Tag(ApiE2E.RecordClass,System.String)")}/";
        Assert.AreEqual(0, ExecuteScalar(searchDbPath, "SELECT COUNT(*) FROM pages WHERE url = $url;", ("$url", setterUrl)));

        var recordClassUrl = $"/api/{UidHelper.Handleize("ApiE2E.RecordClass")}/";
        Assert.AreEqual(
            1,
            ExecuteScalar(searchDbPath, "SELECT COUNT(*) FROM pages WHERE url = $url;", ("$url", recordClassUrl)),
            $"Expected API member url `{recordClassUrl}` to be indexed in search database.");
    }

    [Test]
    public void TestNamespaceMarkdownDocumentationIsMerged()
    {
        Assert.IsTrue(_itemsByUid.TryGetValue("ApiE2E", out var namespaceItem), "Expected namespace uid `ApiE2E` in API model.");
        var summary = namespaceItem.GetProperty("summary").GetString() ?? string.Empty;
        var remarks = namespaceItem.GetProperty("remarks").GetString() ?? string.Empty;

        StringAssert.Contains("Extra ApiE2E namespace summary from markdown.", summary);
        StringAssert.Contains("Extra ApiE2E namespace remarks from markdown.", remarks);

        var namespacePage = ReadRenderedHtmlByUid("ApiE2E");
        StringAssert.Contains("Extra ApiE2E namespace summary from markdown.", namespacePage);
        StringAssert.Contains("Extra ApiE2E namespace remarks from markdown.", namespacePage);
    }

    private static void WriteTestSiteAndProject(PhysicalLunetAppTestContext context)
    {
        context.WriteAllText(
            "site/config.scriban",
            """
            baseurl = "https://example.test"
            title = "API End-to-End"

            # The end-to-end API tests assert on the rendered menu HTML.
            # Disable async menu partials so the sidebar is inlined and testable.
            with menu
              async_load_threshold = 0
            end

            with search
              enable = true
              engine = "sqlite"
            end

            with api.dotnet
              title = "API End-to-End"
              path = "/api"
              kind_icons = { Class: "bi-lightning-charge" }
              external_apis = [
                { assembly: "External.Library", url: "https://external.example/api" }
              ]
              properties = { TargetFramework: "net10.0" }
              projects = [
                {
                  name: "ApiE2ESample",
                  path: "../src/ApiE2ESample/ApiE2ESample.csproj",
                  references: ["NuGet.Versioning"]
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
            <head>
            {{~ Head ~}}
            </head>
            <body>
            <div class="test-layout">
            {{ if page.menu_item != null; page.menu_item.breadcrumb; end }}
            {{ if page.menu != null; page.menu.render { kind: "menu", depth: 6 }; end }}
            {{ content }}
            </div>
            {{~ for $include in site.html.body.includes ~}}
            {{~ include $include ~}}
            {{~ end ~}}
            </body>
            </html>
            """);

        context.WriteAllText(
            "src/ApiE2ESample/ApiE2ESample.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <LangVersion>preview</LangVersion>
                <Nullable>enable</Nullable>
                <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="NuGet.Versioning" Version="7.3.0" />
              </ItemGroup>
            </Project>
            """);

        context.WriteAllText(
            "src/ApiE2ESample/ModernFeatures.cs",
            """
            #nullable enable
            using System;

            namespace ApiE2E;

            /// <summary>A record class.</summary>
            public record class RecordClass(int Value);

            /// <summary>A readonly record struct.</summary>
            public readonly record struct ReadonlyRecordStruct(int Value);

            public ref struct RefReader
            {
                public readonly int ReadonlyMethod() => 42;
            }

            public class NullableApi<TRef>
                where TRef : class?
            {
                public string? MaybeText { get; set; }

                public TRef? Echo(TRef? value) => value;
            }

            public class RequiredAndInit
            {
                public required string Name { get; init; } = string.Empty;
                public required int Code;
            }

            public class RefFeatures
            {
                public ref readonly int RefReadonlyReturn(ref readonly int value) => ref value;

                public void ScopedIn(scoped in int value)
                {
                }
            }

            public class PrimaryCtorClass(string name)
            {
                public string Name => name;
            }

            public readonly struct PrimaryCtorStruct(int value)
            {
                public int Value => value;
            }

            public unsafe class NativeAndFunctionPointers
            {
                public nint NativeIntField;
                public nuint NativeUIntProperty { get; set; }
                public delegate* unmanaged[Cdecl]<int, void> Callback;
            }

            public interface IStaticMath<TSelf>
                where TSelf : IStaticMath<TSelf>
            {
                static abstract TSelf operator +(TSelf left, TSelf right);
                static abstract TSelf Create();
                static abstract TSelf Zero { get; }
            }

            public interface IConstraint<TUnmanaged, TNotNull>
                where TUnmanaged : unmanaged
                where TNotNull : notnull
            {
            }

            public interface IDefaultInterfaceMember
            {
                void Implemented() { }
            }

            public interface IRefStructContract
            {
                void Use();
            }

            public ref struct RefStructImplementer : IRefStructContract
            {
                public void Use()
                {
                }
            }

            public class ParamsCollectionFeature
            {
                public void Accept(params ReadOnlySpan<int> values)
                {
                }
            }

            public readonly struct CheckedOperators
            {
                public static CheckedOperators operator +(CheckedOperators left, CheckedOperators right) => left;
                public static CheckedOperators operator checked +(CheckedOperators left, CheckedOperators right) => left;
                public static CheckedOperators operator >>>(CheckedOperators value, int count) => value;
            }

            public interface IAllowsRefStruct<TValue>
                where TValue : allows ref struct
            {
            }

            public interface IExplicitContract
            {
                void Execute();
            }

            public class ExplicitImplementer : IExplicitContract
            {
                void IExplicitContract.Execute()
                {
                }
            }

            public static class RecordClassExtensions
            {
                public static int DoubleValue(this RecordClass value) => value.Value * 2;
                public static TOther ClassicConvert<TItem, TOther>(this NullableApi<TItem> api, TItem item, TOther other) where TItem : class => other;
            }

            public interface IBox
            {
            }

            public interface IBox<T> : IBox
            {
            }

            public interface IPair<TFirst, TSecond>
            {
            }

            public class Outer<T>
            {
                public class Inner<U>
                {
                }

                public class Plain
                {
                }
            }

            public static class GenericReceiverExtensions
            {
                public static void OpenBox(this IBox box) { }
                public static void FillBox<TOther>(this IBox<TOther> box, TOther value) { }
                public static void FillNullableBox<T>(this IBox<T>? box) { }
                public static void FillStructBox<T>(this IBox<T> box) where T : struct { }
                public static void FillIntBox(this IBox<int> box) { }
                public static void FillNestedBox<T>(this IBox<IBox<T>> box) { }
                public static void FillArrayBox<T>(this IBox<T[]> box) { }
                public static void FillBoxes<T>(this IBox<T>[] boxes) { }
                public static void VisitBare<T>(this T value) where T : IBox { }

                public static void JoinPair<A, B>(this IPair<A, B> pair) { }
                public static void SwapPair<A, B>(this IPair<B, A> pair) { }
                public static void JoinUnicodePair<Ⅳ, का>(this IPair<Ⅳ, का> pair) { }
                public static void JoinSamePair<T>(this IPair<T, T> pair) { }
                public static void JoinIntPair<T>(this IPair<T, int> pair) { }
                public static void JoinNestedPair<A, B>(this IPair<A, IBox<B>> pair) { }

                public static void VisitInner<A, B>(this Outer<A>.Inner<B> inner) { }
                public static void VisitSameInner<T>(this Outer<T>.Inner<T> inner) { }
                public static void VisitIntOuter<T>(this Outer<int>.Inner<T> inner) { }
                public static void VisitPlain<T>(this Outer<T>.Plain plain) { }
                public static void VisitIntPlain(this Outer<int>.Plain plain) { }
            }

            public static class CSharp14ExtensionMembers
            {
                /// <summary>Extends records.</summary>
                /// <param name="source">The extended record.</param>
                extension(RecordClass source)
                {
                    /// <summary>Triples the value.</summary>
                    /// <param name="offset">What to add.</param>
                    public int TripleValue(int offset) => source.Value * 3 + offset;
                    public int Doubled => source.Value * 2;
                    public string Tag { get => string.Empty; set { } }
                    public static RecordClass Create(int value) => new(value);
                    public static RecordClass Default => new(0);
                    public static RecordClass operator +(RecordClass left, RecordClass right) => left;
                    public void operator -=(int amount) { }
                    internal int Hidden => source.Value;
                }

                /// <typeparam name="TItem">The item type.</typeparam>
                extension<TItem>(NullableApi<TItem> api) where TItem : class
                {
                    public static NullableApi<TItem> Empty => new();
                    /// <typeparam name="TOther">The other type.</typeparam>
                    public TOther Convert<TOther>(TItem item, TOther other) where TOther : struct => other;
                }

                extension(int)
                {
                    public static int Answer => 42;
                }
            }

            /// <summary>
            /// See <see cref="CSharp14ExtensionMembers.extension(RecordClass).Tag"/>,
            /// <see cref='CSharp14ExtensionMembers.extension(RecordClass).Doubled'/>
            /// and <see cref = "CSharp14ExtensionMembers.extension(RecordClass).TripleValue(int)"/>.
            /// </summary>
            public class XrefToExtensionMembers
            {
            }

            public class XrefInSummarySample
            {
                /// <summary>Implements <see cref="IExplicitContract"/>.</summary>
                public void UseContract()
                {
                }
            }

            /// <summary>Helpers returning ValueTuple types.</summary>
            public static class TupleHelpers
            {
                /// <summary>Creates a named pair.</summary>
                public static (string Name, T Value) CreatePair<T>(string name, T value) => (name, value);

                /// <summary>Splits an RGB value.</summary>
                public static (byte R, byte G, byte B) SplitRgb(int rgb) =>
                    ((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
            }

            public readonly struct LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataOne;
            public readonly struct LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataTwo;
            public readonly struct LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataThree;
            public readonly struct LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataFour;
            public readonly struct LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataFive;

            public static class LongPathStress
            {
                public static int Create(
                    (LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataOne, LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataTwo, LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataThree, LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataFour, LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataFive) first,
                    (LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataOne, LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataTwo, LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataThree, LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataFour, LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataFive) second,
                    (LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataOne, LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataTwo, LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataThree, LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataFour, LongPathSegmentTypeNameUsedToStressApiDotNetPageSlugLengthWithComplexSignaturesAndValueTupleDataFive) third)
                    => first.GetHashCode() + second.GetHashCode() + third.GetHashCode();
            }
            """);

        context.WriteAllText(
            "src/ApiE2ESample/apidocs/ApiE2E.md",
            """
            ---
            uid: ApiE2E
            ---

            # Summary
            Extra ApiE2E namespace summary from markdown.
            External docs: <xref href="External.Library.Widget"></xref>.
            External array docs: <xref href="External.Library.Widget[]"></xref>.

            # Remarks
            Extra ApiE2E namespace remarks from markdown.
            """);
    }

    private static Dictionary<string, JsonElement> BuildItemIndex(JsonDocument apiModel)
    {
        var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        foreach (var module in apiModel.RootElement.GetProperty("items").EnumerateArray())
        {
            if (!module.TryGetProperty("items", out var items))
            {
                continue;
            }

            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("uid", out var uidProperty))
                {
                    continue;
                }

                var uid = uidProperty.GetString();
                if (string.IsNullOrEmpty(uid))
                {
                    continue;
                }

                map[uid] = item;
            }
        }

        return map;
    }

    private JsonElement FindSingleItem(string type, string uidContains)
    {
        var matches = _itemsByUid
            .Values
            .Where(item => item.GetProperty("type").GetString() == type
                           && item.GetProperty("uid").GetString()?.Contains(uidContains, StringComparison.Ordinal) == true)
            .ToList();

        var exactMatches = matches
            .Where(item => string.Equals(item.GetProperty("uid").GetString(), uidContains, StringComparison.Ordinal))
            .ToList();
        if (exactMatches.Count > 0)
        {
            matches = exactMatches;
        }

        Assert.AreEqual(1, matches.Count, $"Expected a single item of type `{type}` containing `{uidContains}`, but found {matches.Count}.");
        return matches[0];
    }

    private string[] GetChildUids(string uid) =>
        _itemsByUid[uid].GetProperty("children").EnumerateArray().Select(child => child.GetString()!).ToArray();

    private static void AssertParameters(JsonElement item, string kind, params (string? Id, string? Type, string? Description)[] expected)
    {
        var actual = item.GetProperty("syntax").GetProperty(kind).EnumerateArray()
            .Select(parameter => (GetString(parameter, "id"), GetString(parameter, "type"), GetString(parameter, "description")));
        CollectionAssert.AreEqual(expected, actual);

        static string? GetString(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    private static string GetSyntaxContent(JsonElement item)
    {
        if (!item.TryGetProperty("syntax", out var syntax))
        {
            Assert.Fail($"Missing syntax.content for uid `{item.GetProperty("uid").GetString()}`.");
        }

        if (!syntax.TryGetProperty("content", out var content))
        {
            Assert.Fail($"Missing syntax.content for uid `{item.GetProperty("uid").GetString()}`.");
        }

        return content.GetString() ?? string.Empty;
    }

    private string FindTypeUidWithMemberKinds(params string[] expectedKinds)
    {
        foreach (var item in _itemsByUid.Values)
        {
            if (!IsTypeDeclaration(item))
            {
                continue;
            }

            var childKinds = GetChildKinds(item);
            if (expectedKinds.All(kind => childKinds.Contains(kind)))
            {
                return item.GetProperty("uid").GetString()!;
            }
        }

        Assert.Fail($"Unable to find a type uid containing member kinds: {string.Join(", ", expectedKinds)}.");
        return string.Empty;
    }

    private HashSet<string> GetChildKinds(JsonElement item)
    {
        var childKinds = new HashSet<string>(StringComparer.Ordinal);
        if (!item.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array)
        {
            return childKinds;
        }

        foreach (var childUidEntry in children.EnumerateArray())
        {
            var childUid = childUidEntry.GetString();
            if (string.IsNullOrWhiteSpace(childUid) || !_itemsByUid.TryGetValue(childUid, out var childItem))
            {
                continue;
            }

            if (childItem.TryGetProperty("type", out var childTypeProperty))
            {
                var childType = childTypeProperty.GetString();
                if (!string.IsNullOrWhiteSpace(childType))
                {
                    childKinds.Add(childType);
                }
            }
        }

        return childKinds;
    }

    private static bool IsTypeDeclaration(JsonElement item)
    {
        if (!item.TryGetProperty("type", out var typeProperty))
        {
            return false;
        }

        return typeProperty.GetString() is "Class" or "Struct" or "Interface" or "Enum" or "Delegate";
    }

    private string ReadRenderedHtmlByUid(string uid)
    {
        var path = Path.Combine(_outputRoot, "api", UidHelper.Handleize(uid), "index.html");
        Assert.IsTrue(File.Exists(path), $"Expected rendered API page not found at `{path}`.");
        return WebUtility.HtmlDecode(File.ReadAllText(path));
    }

    private string ReadRenderedApiRootHtml()
    {
        var path = Path.Combine(_outputRoot, "api", "index.html");
        Assert.IsTrue(File.Exists(path), $"Expected rendered API root page not found at `{path}`.");
        return WebUtility.HtmlDecode(File.ReadAllText(path));
    }

    private static int ExecuteScalar(string sqlitePath, string sql, params (string Name, string Value)[] parameters)
    {
        using var connection = new SqliteConnection($"Data Source={sqlitePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        foreach (var parameter in parameters)
        {
            command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        }

        var result = command.ExecuteScalar();
        return Convert.ToInt32(result);
    }
}
