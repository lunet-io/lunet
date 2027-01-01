// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using DotNet.Globbing;
using Lunet.Api.DotNet.Extractor;
using Lunet.Core;
using Lunet.Json;
using Lunet.Menus;
using Scriban.Runtime;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using Scriban.Functions;
using Zio;
using Zio.FileSystems;

namespace Lunet.Api.DotNet;

public class ApiDotNetProcessor : ProcessorBase<ApiDotNetPlugin>
{
    private const string IncludeReferenceAssembliesProperty = "LunetApiDotNetIncludeAssemblies";

    private readonly string _customMsBuildFileProps;
    private readonly Stack<ScriptObjectCollection> _pool;
    private readonly ScriptObject _helpers;
    private readonly Dictionary<string, ScriptObject> _extensionSetters = new(StringComparer.Ordinal);
    private readonly string SharedKey = "api-dotnet-object";

    public ApiDotNetProcessor(ApiDotNetPlugin plugin, ApiDotNetConfig config) : base(plugin)
    {
        _pool = new Stack<ScriptObjectCollection>();
        Config = config;
        _customMsBuildFileProps = Path.Combine(AppContext.BaseDirectory, SiteFileSystems.SharedFolderName, SiteFileSystems.LunetFolderName, SiteFileSystems.ModulesFolderName, "api", "dotnet", "Lunet.Api.DotNet.Extractor.props");

        // Cache the result of the ApitDotNetCache in memory
        ApiDotNetObject = (ApiDotNetObject)Site.Config.SharedCache.GetOrAdd(SharedKey, new ApiDotNetObject());
        Projects = new List<ApiDotNetProject>();
        _helpers = new ScriptObject();

        Site.Builtins.SetValue("apiref", DelegateCustomFunction.CreateFunc((Func<string, ScriptObject?>)ApiRef), true);
    }

    public ApiDotNetConfig Config { get; }
        
    public List<ApiDotNetProject> Projects { get; }
        
    public ApiDotNetObject ApiDotNetObject { get; }

    private ScriptObject? ApiRef(string arg)
    {
        if (ApiDotNetObject.Objects.TryGetValue(arg, out var value))
        {
            return value as ScriptObject;
        }

        return _extensionSetters.GetValueOrDefault(arg);
    }

    public override void Process(ProcessingStage stage)
    {
        if (!File.Exists(_customMsBuildFileProps))
        {
            Site.Error($"Invalid api dotnet setup. The file {_customMsBuildFileProps} was not found");
            return;
        }

        if (Config.Projects == null || Config.Projects.Count == 0)
        {
            Site.Warning("No projects or assemblies configured for api.dotnet");
            return;
        }

        var includeHelperPath = Config.IncludeHelper;
        if (!string.IsNullOrWhiteSpace(includeHelperPath) && !Site.Scripts.TryImportInclude(includeHelperPath, _helpers))
        {
            Site.Error($"Unable to load include helper `{includeHelperPath}`");
            return;
        }

        var templateHelpers = new ApiDotNetTemplateHelpers(Site, Config);
        templateHelpers.Register(_helpers);

        CollectProjectsFromConfiguration();
            
        BuildProjectsAndGenerateApi();

        if (LoadGeneratedApis())
        {
            UpdateUid();

            ProcessObjects();
        }

        GeneratePages();
    }

    private void GeneratePages()
    {
        var apiBasePath = NormalizeApiBasePath(Config.BasePath);
        _extensionSetters.Clear();
        var pagesByUid = new Dictionary<string, DynamicContentObject>(StringComparer.Ordinal);
        var slugResolver = new ApiDotNetSlugResolver(Config.MaxSlugLength);

        // Register all xref
        foreach (var refKeyPair in ApiDotNetObject.References)
        {
            var uid = refKeyPair.Key;
            if (refKeyPair.Value is not ScriptObject obj)
            {
                continue;
            }

            var name = obj.GetSafeValue<string>("name") ?? string.Empty;
            Site.Content.Finder.RegisterExtraContent(new ExtraContent()
                {
                    Uid = uid,
                    DefinitionUid = obj.GetSafeValue<string>("definition"),
                    Name = name,
                    FullName = obj.GetSafeValue<string>("fullName") ?? name,
                    IsExternal = obj.GetSafeValue<bool>("isExternal")
                }
            );
        }

        var objects = ApiDotNetObject.Objects;
        foreach (var objPair in objects)
        {
            if (objPair.Value is not ScriptObject obj)
            {
                continue;
            }
            var uid = obj.GetSafeValue<string>("uid");
            if (string.IsNullOrWhiteSpace(uid))
            {
                continue;
            }

            var url = $"{apiBasePath}/{slugResolver.GetSlug(uid)}/readme.md";

            DynamicContentObject? content = null;
                switch (GetTypeFromModel(obj))
                {
                    case "Namespace":
                    {
                        content = CreateApiContentPage(url);
                        content.ScriptObjectLocal = new ScriptObject(); // only used to let layout processor running
                        content.LayoutType = "api-dotnet-namespace";
                        content.ScriptObjectLocal["namespace"] = obj;
                        break;
                }
                case "Class":
                case "Interface":
                case "Struct":
                case "Enum":
                case "Delegate":
                case "Constructor":
                case "Field":
                case "Property":
                case "Method":
                case "Operator":
                case "Event":
                case "Extension":
                case "EiiMethod":
                {
                    content = CreateApiContentPage(url);
                    content.ScriptObjectLocal = new ScriptObject(); // only used to let layout processor running
                    content.LayoutType = "api-dotnet-member";

                    content.ScriptObjectLocal["member"] = obj;
                    break;
                }
            }

            if (content != null)
            {
                content.Uid = uid;
                content.Layout = Config.Layout ?? "_default";
                content.ContentType = ContentType.Markdown;
                var xrefName = obj["name"] as string;
                var xrefFullName = obj["fullName"] as string ?? xrefName;
                content[PageVariables.XRefName] = xrefName;
                content[PageVariables.XRefFullName] = xrefFullName;
                content.Title = $"{xrefName} {obj["type"]}";

                // Copy helpers as if it was part of the file
                var localScriptObject = content.ScriptObjectLocal ?? throw new InvalidOperationException("API page script locals were not initialized.");
                _helpers.CopyTo(localScriptObject);
                content.Initialize();
                Site.DynamicPages.Add(content);
                pagesByUid[uid] = content;

                // Referenced assemblies used to expose both accessor methods as pages. Keep the
                // setter's links without adding a second member to the API, menu or search index.
                if (obj.GetSafeValue<string>("extensionSetter") is { } setterUid && !objects.ContainsKey(setterUid))
                {
                    _extensionSetters[setterUid] = obj;
                    Site.Content.Finder.RegisterExtraContent(new ExtraContent { Uid = setterUid, DefinitionUid = uid });

                    var extension = Site.GetSafeDefaultPageExtension();
                    var target = WebUtility.HtmlEncode(Site.ReadmeAsIndex ? content.Url : Path.ChangeExtension(content.Url, extension));
                    var fileName = (Site.ReadmeAsIndex ? "index" : "readme") + extension;
                    var path = $"{apiBasePath}/{slugResolver.GetSlug(setterUid)}/{fileName}";
                    Site.DynamicPages.Add(new DynamicContentObject(Site, path)
                    {
                        Content = $"<!doctype html><meta charset=\"utf-8\"><meta http-equiv=\"refresh\" content=\"0; url={target}\"><a href=\"{target}\">View property</a>"
                    });
                }
            }
        }

        PopulateAssemblyUrls(pagesByUid);

        // Create the root page
        DynamicContentObject apiRootPage;
        {
            var path = $"{apiBasePath}/readme.md";
            var content = CreateApiContentPage(path);
            content.ScriptObjectLocal = new ScriptObject(); // only used to let layout processor running
            content.LayoutType = "api-dotnet";

            content.Uid = "api-dotnet";
            content.Layout = Config.Layout ?? "_default";
            content.ContentType = ContentType.Markdown;
            content.Title = Config.Title ?? $"{Site.GetSafeValue<string>("title")} .NET API Reference";
            content.ScriptObjectLocal.SetValue("api", ApiDotNetObject, true);
            content["notoc"] = true;

            // Copy helpers as if it was part of the file
            var localScriptObject = content.ScriptObjectLocal ?? throw new InvalidOperationException("API root page script locals were not initialized.");
            _helpers.CopyTo(localScriptObject);
            content.Initialize();
            Site.DynamicPages.Add(content);
            apiRootPage = content;
        }

        ConfigureGeneratedMenu(apiRootPage, pagesByUid);
    }

    private DynamicContentObject CreateApiContentPage(string url)
    {
        var content = new DynamicContentObject(Site, url, "api", url);

        // DynamicContentObject initializes Url with Site.BasePath.
        // API pages need UrlWithoutBasePath to remain a pure output path,
        // while Url gets Site.BasePath applied later by ContentObject.Initialize.
        content.Url = url;
        content.UrlWithoutBasePath = url;

        return content;
    }

    private static string NormalizeApiBasePath(string? configuredPath)
    {
        var normalizedPath = string.IsNullOrWhiteSpace(configuredPath)
            ? "/api"
            : configuredPath.Trim().Replace('\\', '/');

        if (!normalizedPath.StartsWith("/", StringComparison.Ordinal))
        {
            normalizedPath = "/" + normalizedPath;
        }

        normalizedPath = normalizedPath.TrimEnd('/');
        return string.IsNullOrWhiteSpace(normalizedPath) ? "/api" : normalizedPath;
    }

    private void ConfigureGeneratedMenu(DynamicContentObject apiRootPage, IReadOnlyDictionary<string, DynamicContentObject> pagesByUid)
    {
        var menuPlugin = Plugin.Menus;
        if (menuPlugin is null)
        {
            return;
        }

        var menuName = string.IsNullOrWhiteSpace(Config.MenuName) ? "api" : Config.MenuName;
        var menuTitle = string.IsNullOrWhiteSpace(Config.MenuTitle)
            ? Config.Title ?? $"{Site.GetSafeValue<string>("title")} .NET API Reference"
            : Config.MenuTitle;

        var rootMenu = new MenuObject
        {
            Name = menuName,
            Title = menuTitle,
            Path = (string)apiRootPage.Path,
            Page = apiRootPage,
            Folder = ApiDotNetObject.Namespaces.Count > 0,
            Generated = true,
            Pre = GetMenuIconMarkup("Api"),
            Width = Config.MenuWidth,
        };

        menuPlugin.RegisterMenu(menuName, rootMenu, overwrite: true);
        menuPlugin.SetPageMenu(apiRootPage, rootMenu, force: true);

        var recursionGuard = new HashSet<string>(StringComparer.Ordinal);
        foreach (var namespaceObject in ApiDotNetObject.Namespaces
                     .OrderBy(x => x.GetSafeValue<string>("name"), StringComparer.OrdinalIgnoreCase))
        {
            var namespaceMenu = CreateGeneratedMenuItem(rootMenu, namespaceObject, pagesByUid, menuPlugin);
            if (namespaceMenu is null)
            {
                continue;
            }

            BuildGeneratedMenuChildren(namespaceMenu, namespaceObject, pagesByUid, recursionGuard, menuPlugin);
        }
    }

    private void BuildGeneratedMenuChildren(
        MenuObject parentMenu,
        ScriptObject parentObject,
        IReadOnlyDictionary<string, DynamicContentObject> pagesByUid,
        HashSet<string> recursionGuard,
        MenuPlugin menuPlugin)
    {
        var parentUid = parentObject.GetSafeValue<string>("uid");
        if (string.IsNullOrWhiteSpace(parentUid) || !recursionGuard.Add(parentUid))
        {
            return;
        }

        try
        {
            var childEntries = CollectChildEntries(parentObject, pagesByUid);
            if (childEntries.Count == 0)
            {
                parentMenu.Folder = false;
                return;
            }

            if (IsTypeDeclarationKind(GetTypeFromModel(parentObject)))
            {
                BuildGeneratedTypeMemberGroups(parentMenu, childEntries, pagesByUid, recursionGuard, menuPlugin);
                return;
            }

            if (GetTypeFromModel(parentObject) == "Namespace" &&
                parentObject.GetSafeValue<ScriptArray<ScriptObject>>("assembly_groups") is { Count: > 1 } assemblyGroups)
            {
                BuildGeneratedNamespaceAssemblyGroups(parentMenu, assemblyGroups, childEntries, pagesByUid, recursionGuard, menuPlugin);
                return;
            }

            parentMenu.Folder = true;
            foreach (var childObject in childEntries
                         .OrderBy(x => GetMenuSortOrder(GetTypeFromModel(x)))
                         .ThenBy(x => x.GetSafeValue<string>("name"), StringComparer.OrdinalIgnoreCase))
            {
                var childMenu = CreateGeneratedMenuItem(parentMenu, childObject, pagesByUid, menuPlugin);
                if (childMenu is null)
                {
                    continue;
                }

                BuildGeneratedMenuChildren(childMenu, childObject, pagesByUid, recursionGuard, menuPlugin);
            }
        }
        finally
        {
            recursionGuard.Remove(parentUid);
        }
    }

    private List<ScriptObject> CollectChildEntries(ScriptObject parentObject, IReadOnlyDictionary<string, DynamicContentObject> pagesByUid)
    {
        var children = parentObject.GetSafeValue<ScriptArray>("children");
        if (children is null || children.Count == 0)
        {
            return [];
        }

        var childEntries = new List<ScriptObject>();
        foreach (var childUid in children.OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(childUid))
            {
                continue;
            }

            if (ApiDotNetObject.Objects.GetSafeValue<ScriptObject>(childUid) is not ScriptObject childObject)
            {
                continue;
            }

            if (!pagesByUid.ContainsKey(childUid))
            {
                continue;
            }

            childEntries.Add(childObject);
        }

        return childEntries;
    }

    private void BuildGeneratedNamespaceAssemblyGroups(
        MenuObject parentMenu,
        ScriptArray<ScriptObject> assemblyGroups,
        IReadOnlyList<ScriptObject> childEntries,
        IReadOnlyDictionary<string, DynamicContentObject> pagesByUid,
        HashSet<string> recursionGuard,
        MenuPlugin menuPlugin)
    {
        var childrenByAssembly = new Dictionary<string, List<ScriptObject>>(StringComparer.Ordinal);
        foreach (var child in childEntries)
        {
            var assemblyName = GetPrimaryAssemblyName(child);
            if (string.IsNullOrWhiteSpace(assemblyName))
            {
                continue;
            }

            if (!childrenByAssembly.TryGetValue(assemblyName, out var list))
            {
                list = new List<ScriptObject>();
                childrenByAssembly.Add(assemblyName, list);
            }

            list.Add(child);
        }

        parentMenu.Folder = childrenByAssembly.Count > 0;

        foreach (var group in assemblyGroups)
        {
            var assemblyName = group.GetSafeValue<string>("name");
            if (string.IsNullOrWhiteSpace(assemblyName) || !childrenByAssembly.TryGetValue(assemblyName, out var assemblyTypes) || assemblyTypes.Count == 0)
            {
                continue;
            }

            var anchor = group.GetSafeValue<string>("anchor");
            if (string.IsNullOrWhiteSpace(anchor))
            {
                anchor = ApiDotNetTemplateHelpers.Handleize(assemblyName);
            }

            var assemblyMenu = new MenuObject
            {
                Parent = parentMenu,
                Title = WebUtility.HtmlEncode(assemblyName),
                Folder = true,
                Generated = true,
                Pre = GetMenuIconMarkup("Assembly"),
                Url = GetGeneratedAnchorUrl(parentMenu, anchor),
            };
            parentMenu.Children.Add(assemblyMenu);

            foreach (var childObject in assemblyTypes
                         .OrderBy(x => GetMenuSortOrder(GetTypeFromModel(x)))
                         .ThenBy(x => x.GetSafeValue<string>("name"), StringComparer.OrdinalIgnoreCase))
            {
                var childMenu = CreateGeneratedMenuItem(assemblyMenu, childObject, pagesByUid, menuPlugin);
                if (childMenu is null)
                {
                    continue;
                }

                BuildGeneratedMenuChildren(childMenu, childObject, pagesByUid, recursionGuard, menuPlugin);
            }
        }
    }

    private void BuildGeneratedTypeMemberGroups(
        MenuObject parentMenu,
        IReadOnlyList<ScriptObject> childEntries,
        IReadOnlyDictionary<string, DynamicContentObject> pagesByUid,
        HashSet<string> recursionGuard,
        MenuPlugin menuPlugin)
    {
        var childrenByKind = childEntries
            .Select(child => (Child: child, Kind: GetTypeFromModel(child)))
            .Where(item => !string.IsNullOrWhiteSpace(item.Kind))
            .GroupBy(item => item.Kind!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Child).ToList(), StringComparer.Ordinal);

        parentMenu.Folder = childrenByKind.Count > 0;

        foreach (var (kind, title) in TypeMemberMenuGroups)
        {
            if (!childrenByKind.TryGetValue(kind, out var members) || members.Count == 0)
            {
                continue;
            }

            var groupMenu = new MenuObject
            {
                Parent = parentMenu,
                Title = title,
                Folder = true,
                Generated = true,
                Pre = GetMenuIconMarkup(kind),
                Url = GetGeneratedTypeMemberGroupUrl(parentMenu, title),
            };
            parentMenu.Children.Add(groupMenu);

            foreach (var child in members.OrderBy(x => x.GetSafeValue<string>("name"), StringComparer.OrdinalIgnoreCase))
            {
                var childMenu = CreateGeneratedMenuItem(groupMenu, child, pagesByUid, menuPlugin);
                if (childMenu is null)
                {
                    continue;
                }

                BuildGeneratedMenuChildren(childMenu, child, pagesByUid, recursionGuard, menuPlugin);
            }
        }
    }

    private MenuObject? CreateGeneratedMenuItem(
        MenuObject parentMenu,
        ScriptObject objectModel,
        IReadOnlyDictionary<string, DynamicContentObject> pagesByUid,
        MenuPlugin menuPlugin)
    {
        var uid = objectModel.GetSafeValue<string>("uid");
        if (string.IsNullOrWhiteSpace(uid) || !pagesByUid.TryGetValue(uid, out var page))
        {
            return null;
        }

        var title = page.GetSafeValue<string>(PageVariables.XRefName)
                    ?? objectModel.GetSafeValue<string>("name")
                    ?? page.Title
                    ?? uid;

        var pagePath = page.Path.IsNull ? (page.UrlWithoutBasePath ?? page.Url) : (string)page.Path;
        if (string.IsNullOrWhiteSpace(pagePath))
        {
            return null;
        }

        var menuObject = new MenuObject
        {
            Parent = parentMenu,
            Path = pagePath,
            Page = page,
            // Menu titles accept HTML, but symbol names are text. Keep the icon markup separate.
            Title = WebUtility.HtmlEncode(title),
            Generated = true,
            Pre = GetMenuIconMarkup(GetTypeFromModel(objectModel)),
        };

        parentMenu.Children.Add(menuObject);
        menuPlugin.SetPageMenu(page, menuObject, force: true);
        return menuObject;
    }

    private static int GetMenuSortOrder(string? kind)
    {
        return kind switch
        {
            "Api" => -1,
            "Namespace" => 0,
            "Class" => 10,
            "Struct" => 11,
            "Interface" => 12,
            "Enum" => 13,
            "Delegate" => 14,
            "Constructor" => 20,
            "Field" => 21,
            "Property" => 22,
            "Method" => 23,
            "Event" => 24,
            "Operator" => 25,
            "Extension" => 26,
            "EiiMethod" => 27,
            _ => 100,
        };
    }

    private static bool IsTypeDeclarationKind(string? kind)
    {
        return kind is "Class" or "Struct" or "Interface" or "Enum" or "Delegate";
    }

    private static string? GetGeneratedTypeMemberGroupUrl(MenuObject parentMenu, string title)
    {
        var anchor = StringFunctions.Handleize(title);
        return GetGeneratedAnchorUrl(parentMenu, anchor);
    }

    private static string? GetGeneratedAnchorUrl(MenuObject parentMenu, string? anchor)
    {
        var pageUrl = parentMenu.Page?.Url;
        if (string.IsNullOrWhiteSpace(pageUrl))
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(anchor) ? pageUrl : $"{pageUrl}#{anchor}";
    }

    private static string? GetMenuIconMarkup(string? kind)
    {
        var icon = kind switch
        {
            "Api" => "bi-braces-asterisk",
            "Assembly" => "bi-box-seam",
            "Namespace" => "bi-diagram-3",
            "Class" => "bi-box",
            "Struct" => "bi-boxes",
            "Interface" => "bi-diagram-3",
            "Enum" => "bi-list-ul",
            "Delegate" => "bi-code-slash",
            "Constructor" => "bi-hammer",
            "Field" => "bi-hash",
            "Property" => "bi-sliders",
            "Method" => "bi-gear",
            "Event" => "bi-bell",
            "Operator" => "bi-calculator",
            "Extension" => "bi-plugin",
            "EiiMethod" => "bi-link-45deg",
            _ => null,
        };

        return icon is null ? null : $"<i class='bi {icon}' aria-hidden='true'></i> ";
    }

    private static readonly (string Kind, string Title)[] TypeMemberMenuGroups =
    [
        ("Class", "Nested Classes"),
        ("Struct", "Nested Structs"),
        ("Interface", "Nested Interfaces"),
        ("Enum", "Nested Enums"),
        ("Delegate", "Nested Delegates"),
        ("Constructor", "Constructors"),
        ("Field", "Fields"),
        ("Property", "Properties"),
        ("Method", "Methods"),
        ("Event", "Events"),
        ("Operator", "Operators"),
        ("Extension", "Extensions"),
        ("EiiMethod", "Explicit Interface Implementation Methods"),
    ];

    private void UpdateUid()
    {
        // Make sure the cache is cleared before starting again
        ApiDotNetObject.Clear();

        var namespaces = new Dictionary<string, ScriptObject>();
        var namespaceDocSources = new Dictionary<string, NamespaceDocSources>(StringComparer.Ordinal);
            
        foreach (var project in Projects)
        {
            if (project.Api == null) continue;

            var projectLabel = project.Api.GetSafeValue<string>("name");
            if (string.IsNullOrWhiteSpace(projectLabel))
            {
                projectLabel = project.Name;
            }

            var objects = project.Api.GetSafeValue<ScriptArray>("items");

            foreach (var entryItemsAndReferences in EnumerateScriptObjects(objects))
            {
                foreach (var obj in EnumerateScriptObjects(entryItemsAndReferences.GetSafeValue<ScriptArray>("items")))
                {
                    ProcessItem(obj, projectLabel, namespaces, namespaceDocSources);
                }

                foreach (var obj in EnumerateScriptObjects(entryItemsAndReferences.GetSafeValue<ScriptArray>("references")))
                {
                    var uid = obj.GetSafeValue<string>("uid");
                    if (string.IsNullOrWhiteSpace(uid))
                    {
                        continue;
                    }

                    if (!ApiDotNetObject.References.ContainsKey(uid))
                    {
                        ApiDotNetObject.References[uid] = obj;
                    }
                }
            }
        }

        // Add namespaces when we are done
        ApiDotNetObject.Namespaces.AddRange(namespaces.OrderBy(x => x.Key).Select(x => x.Value));
    }

    private sealed class NamespaceDocSources
    {
        public string? SummaryProject { get; set; }

        public string? RemarksProject { get; set; }

        public string? ExampleProject { get; set; }
    }

    private void ProcessItem(ScriptObject obj, string projectLabel, Dictionary<string, ScriptObject> namespaces, Dictionary<string, NamespaceDocSources> namespaceDocSources)
    {
        var uid = obj.GetSafeValue<string>("uid");
        if (string.IsNullOrWhiteSpace(uid))
        {
            Site.Warning("Skipping an API dotnet item without a uid.");
            return;
        }

        if (obj.GetSafeValue<string>("type") == "Namespace")
        {
            if (!namespaces.TryGetValue(uid, out var nsScriptObject))
            {
                nsScriptObject = new ScriptObject();
                namespaces.Add(uid, nsScriptObject);
                nsScriptObject.Add("uid", uid);
                nsScriptObject.Add("commentId", obj["commentId"]);
                nsScriptObject.Add("id", obj["id"]);
                nsScriptObject.Add("name", obj["name"]);
                nsScriptObject.Add("nameWithType", obj["nameWithType"]);
                nsScriptObject.Add("fullName", obj["fullName"]);
                nsScriptObject.Add("summary", null);
                nsScriptObject.Add("remarks", null);
                nsScriptObject.Add("example", null);
                nsScriptObject.Add("type", obj["type"]);
                nsScriptObject.Add("children", new ScriptArray());
                nsScriptObject.Add("assemblies", new ScriptArray());
                nsScriptObject.Add("langs", new ScriptArray());
                ApiDotNetObject.Objects[uid] = nsScriptObject;
            }

            if (!namespaceDocSources.TryGetValue(uid, out var docSources))
            {
                docSources = new NamespaceDocSources();
                namespaceDocSources.Add(uid, docSources);
            }

            MergeNamespaceDocText(nsScriptObject, obj, uid, "summary", projectLabel, docSources.SummaryProject, p => docSources.SummaryProject = p);
            MergeNamespaceDocText(nsScriptObject, obj, uid, "remarks", projectLabel, docSources.RemarksProject, p => docSources.RemarksProject = p);
            MergeNamespaceDocExamples(nsScriptObject, obj, uid, projectLabel, docSources);

            // Merge child types
            var nsChildren = GetOrCreateScriptArray(nsScriptObject, "children");
            var nsChildrenConcat = EnumerateStrings(nsChildren).Concat(EnumerateStrings(obj.GetSafeValue<ScriptArray>("children"))).ToHashSet().OrderBy(x => x);
            nsChildren.Clear();
            nsChildren.AddRange(nsChildrenConcat);

            var nsAssemblies = GetOrCreateScriptArray(nsScriptObject, "assemblies");
            foreach (var assembly in EnumerateStrings(obj.GetSafeValue<ScriptArray>("assemblies")))
            {
                if (!string.IsNullOrWhiteSpace(assembly) && !nsAssemblies.Contains(assembly))
                {
                    nsAssemblies.Add(assembly);
                }
            }
            var langs = GetOrCreateScriptArray(nsScriptObject, "langs");
            foreach (var lang in EnumerateStrings(obj.GetSafeValue<ScriptArray>("langs")))
            {
                if (!langs.Contains(lang))
                {
                    langs.Add(lang);
                }
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(GetPrimaryAssemblyName(obj)) && !string.IsNullOrWhiteSpace(projectLabel))
            {
                GetOrCreateScriptArray(obj, "assemblies").Add(projectLabel);
            }

            if (ApiDotNetObject.Objects.TryGetValue(uid, out var existingValue) && existingValue is ScriptObject existingObj)
            {
                var existingAssembly = GetPrimaryAssemblyName(existingObj);
                var incomingAssembly = GetPrimaryAssemblyName(obj);

                if (string.Equals(existingAssembly, incomingAssembly, StringComparison.OrdinalIgnoreCase))
                {
                    if (GetDocumentationScore(obj) > GetDocumentationScore(existingObj))
                    {
                        ApiDotNetObject.Objects[uid] = obj;
                    }
                    return;
                }

                Site.Error($"The api dotnet uid `{uid}` is already registered by assembly `{existingAssembly ?? "unknown"}` and conflicts with assembly `{incomingAssembly ?? "unknown"}`.");
                return;
            }

            ApiDotNetObject.Objects[uid] = obj;
        }
    }

    private static int GetDocumentationScore(ScriptObject obj)
    {
        var score = 0;
        if (!string.IsNullOrWhiteSpace(obj.GetSafeValue<string>("summary")))
        {
            score += 4;
        }

        if (!string.IsNullOrWhiteSpace(obj.GetSafeValue<string>("remarks")))
        {
            score += 2;
        }

        if (EnumerateStrings(obj.GetSafeValue<ScriptArray>("example")).Any(x => !string.IsNullOrWhiteSpace(x)))
        {
            score += 2;
        }

        var syntax = obj.GetSafeValue<ScriptObject>("syntax");
        if (syntax is not null)
        {
            if (EnumerateScriptObjects(syntax.GetSafeValue<ScriptArray>("parameters"))
                .Any(p => !string.IsNullOrWhiteSpace(p.GetSafeValue<string>("description"))))
            {
                score += 1;
            }

            if (syntax.GetSafeValue<ScriptObject>("return") is { } returnObj &&
                !string.IsNullOrWhiteSpace(returnObj.GetSafeValue<string>("description")))
            {
                score += 1;
            }
        }

        if (obj["source"] is ScriptObject)
        {
            score += 1;
        }

        return score;
    }

    private void MergeNamespaceDocText(
        ScriptObject target,
        ScriptObject source,
        string uid,
        string fieldName,
        string incomingProject,
        string? existingProject,
        Action<string> setProject)
    {
        var incoming = source.GetSafeValue<string>(fieldName);
        if (string.IsNullOrWhiteSpace(incoming))
        {
            return;
        }

        var existing = target.GetSafeValue<string>(fieldName);
        if (string.IsNullOrWhiteSpace(existing))
        {
            target[fieldName] = incoming;
            setProject(incomingProject);
            return;
        }

        if (!string.Equals(existing.Trim(), incoming.Trim(), StringComparison.Ordinal))
        {
            Site.Warning($"Conflicting {fieldName} for namespace `{uid}` between `{existingProject ?? "unknown"}` and `{incomingProject}`. Keeping the one from `{existingProject ?? "unknown"}`.");
        }
    }

    private void MergeNamespaceDocExamples(
        ScriptObject target,
        ScriptObject source,
        string uid,
        string incomingProject,
        NamespaceDocSources docSources)
    {
        var incomingArray = source.GetSafeValue<ScriptArray>("example");
        var incomingExamples = EnumerateStrings(incomingArray)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .ToList();
        if (incomingExamples.Count == 0)
        {
            return;
        }

        var existingArray = target.GetSafeValue<ScriptArray>("example");
        var existingExamples = EnumerateStrings(existingArray)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .ToList();
        if (existingExamples.Count == 0)
        {
            target["example"] = incomingArray;
            docSources.ExampleProject = incomingProject;
            return;
        }

        if (!existingExamples.SequenceEqual(incomingExamples, StringComparer.Ordinal))
        {
            Site.Warning($"Conflicting example for namespace `{uid}` between `{docSources.ExampleProject ?? "unknown"}` and `{incomingProject}`. Keeping the one from `{docSources.ExampleProject ?? "unknown"}`.");
        }
    }

    private void ProcessObjects()
    {
        var extensionMethods = new List<ScriptObject>();
        var objects = ApiDotNetObject.Objects;
        foreach (var objPair in objects)
        {
            if (objPair.Value is not ScriptObject obj)
            {
                continue;
            }

            var commonMembers = GetTypeFromModel(obj) == "Namespace" ? CommonNamespaceMembers : CommonMembers;
            foreach (var commonMember in commonMembers)
            {
                RecycleCollection(obj, commonMember.name);
            }

            foreach (var childId in EnumerateStrings(obj.GetSafeValue<ScriptArray>("children")))
            {
                if (!objects.TryGetValue(childId, out var childObjObject) || childObjObject is not ScriptObject childObj)
                {
                    continue;
                }

                if (childObj.GetSafeValue<bool>("isExtensionMethod"))
                {
                    extensionMethods.Add(childObj);
                }

                var typeFromModel = GetTypeFromModel(childObj);
                foreach (var commonMember in commonMembers)
                {
                    if (commonMember.type != typeFromModel) continue;
                    AddToMemberCollection(obj, commonMember.name, childObj);
                }
            }
        }

        // Static extension members have no receiver parameter. Index them by the block's type.
        foreach (var extension in extensionMethods)
        {
            var thisTypeUid = extension.GetSafeValue<string>("extensionReceiver");
            if (thisTypeUid is null)
            {
                var parameters = extension.GetSafeValue<ScriptObject>("syntax")?.GetSafeValue<ScriptArray>("parameters");
                if (parameters == null || parameters.Count == 0 || parameters[0] is not ScriptObject firstParameter)
                {
                    continue;
                }

                thisTypeUid = firstParameter.GetSafeValue<string>("type");
            }

            // An extension on a bare type parameter (e.g. `this T value`) has no type to attach to.
            if (string.IsNullOrWhiteSpace(thisTypeUid) || thisTypeUid.StartsWith("{", StringComparison.Ordinal)) continue;

            // Try to resolve the this type of the extension method
            if (objects.TryGetValue(GetOpenTypeDefinitionUid(thisTypeUid), out var thisTypeObj) && thisTypeObj is ScriptObject thisType)
            {
                AddToMemberCollection(thisType, "extensions", extension);
            }
        }

        // TODO: order extension methods by name

        BuildAssembliesAndNamespaceGroups();
    }

    /// <summary>
    /// Gets the definition UID of a type constructed over distinct type parameters only, e.g. <c>Ns.IPair{{A},{B}}</c> -> <c>Ns.IPair`2</c>.
    /// </summary>
    /// <remarks>
    /// Any other UID is returned unchanged. A type such as <c>IPair&lt;A, A&gt;</c> or <c>IPair&lt;A, int&gt;</c> covers only some
    /// constructions of its definition, so what applies to it does not apply to the definition.
    /// </remarks>
    private static string GetOpenTypeDefinitionUid(string uid)
    {
        var typeParameters = new HashSet<string>(StringComparer.Ordinal);
        var hasOnlyDistinctTypeParameters = true;
        var definitionUid = TypeParameterListRegex.Replace(uid, match =>
        {
            var names = match.Groups["name"].Captures;
            foreach (Capture name in names)
            {
                hasOnlyDistinctTypeParameters &= typeParameters.Add(name.Value);
            }

            return $"`{names.Count}";
        });

        // A remaining brace comes from an argument that is not a type parameter.
        return hasOnlyDistinctTypeParameters && !definitionUid.Contains('{') ? definitionUid : uid;
    }

    // Matches a type argument list made of type parameters only, e.g. `{{A},{B}}`.
    // C# identifiers can also contain letter numbers and spacing combining marks, which \w excludes.
    private static readonly Regex TypeParameterListRegex = new Regex(@"\{\{(?<name>[\w\p{Nl}\p{Mc}]+)\}(?:,\{(?<name>[\w\p{Nl}\p{Mc}]+)\})*\}", RegexOptions.Compiled);

    private void BuildAssembliesAndNamespaceGroups()
    {
        var orderedAssemblyNames = new List<string>();
        var assemblyOrder = new Dictionary<string, int>(StringComparer.Ordinal);
        var assemblySummary = new Dictionary<string, string?>(StringComparer.Ordinal);

        foreach (var project in Projects)
        {
            if (project.Api is null)
            {
                continue;
            }

            var assemblyName = project.Api.GetSafeValue<string>("name");
            if (string.IsNullOrWhiteSpace(assemblyName))
            {
                assemblyName = project.Name;
            }

            if (string.IsNullOrWhiteSpace(assemblyName))
            {
                continue;
            }

            string? summary;
            if (!string.IsNullOrWhiteSpace(project.Summary))
            {
                summary = project.Summary.Trim();
            }
            else
            {
                var rawDescription = project.Api.GetSafeValue<string>("description")?.Trim();
                summary = string.IsNullOrWhiteSpace(rawDescription) ? null : WebUtility.HtmlEncode(rawDescription);
            }

            if (!assemblyOrder.ContainsKey(assemblyName))
            {
                assemblyOrder[assemblyName] = orderedAssemblyNames.Count;
                orderedAssemblyNames.Add(assemblyName);
                assemblySummary[assemblyName] = summary;
            }
            else if (assemblySummary[assemblyName] is null && summary is not null)
            {
                assemblySummary[assemblyName] = summary;
            }
        }

        // Discover any additional assemblies (e.g. via api.dotnet.references) not listed directly in projects.
        var extraAssemblies = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ns in ApiDotNetObject.Namespaces)
        {
            foreach (var assemblyName in EnumerateStrings(ns.GetSafeValue<ScriptArray>("assemblies")))
            {
                if (!string.IsNullOrWhiteSpace(assemblyName) && !assemblyOrder.ContainsKey(assemblyName))
                {
                    extraAssemblies.Add(assemblyName);
                }
            }

            foreach (var commonMember in CommonNamespaceMembers)
            {
                if (ns[commonMember.name] is not ScriptObjectCollection types)
                {
                    continue;
                }

                foreach (var typeObj in types)
                {
                    var assemblyName = GetPrimaryAssemblyName(typeObj);
                    if (!string.IsNullOrWhiteSpace(assemblyName) && !assemblyOrder.ContainsKey(assemblyName))
                    {
                        extraAssemblies.Add(assemblyName);
                    }
                }
            }
        }

        foreach (var assemblyName in extraAssemblies)
        {
            assemblyOrder[assemblyName] = orderedAssemblyNames.Count;
            orderedAssemblyNames.Add(assemblyName);
            assemblySummary[assemblyName] = null;
        }

        int GetOrder(string name) => assemblyOrder.TryGetValue(name, out var order) ? order : int.MaxValue;

        // Deduplicate & order namespace.assemblies and build namespace.assembly_groups
        foreach (var ns in ApiDotNetObject.Namespaces)
        {
            var uniqueAssemblies = new HashSet<string>(StringComparer.Ordinal);
            foreach (var assemblyName in EnumerateStrings(ns.GetSafeValue<ScriptArray>("assemblies")))
            {
                if (!string.IsNullOrWhiteSpace(assemblyName))
                {
                    uniqueAssemblies.Add(assemblyName);
                }
            }

            foreach (var commonMember in CommonNamespaceMembers)
            {
                if (ns[commonMember.name] is not ScriptObjectCollection types)
                {
                    continue;
                }

                foreach (var typeObj in types)
                {
                    var assemblyName = GetPrimaryAssemblyName(typeObj);
                    if (!string.IsNullOrWhiteSpace(assemblyName))
                    {
                        uniqueAssemblies.Add(assemblyName);
                    }
                }
            }

            var orderedNsAssemblies = uniqueAssemblies
                .OrderBy(GetOrder)
                .ThenBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var nsAssemblies = GetOrCreateScriptArray(ns, "assemblies");
            nsAssemblies.Clear();
            nsAssemblies.AddRange(orderedNsAssemblies);

            var assemblyGroups = new ScriptArray<ScriptObject>();
            foreach (var assemblyName in orderedNsAssemblies)
            {
                var group = new ScriptObject
                {
                    ["name"] = assemblyName,
                    ["anchor"] = ApiDotNetTemplateHelpers.Handleize(assemblyName),
                    ["summary"] = assemblySummary.TryGetValue(assemblyName, out var summary) ? summary : null,
                };

                var hasTypes = false;
                foreach (var commonMember in CommonNamespaceMembers)
                {
                    if (ns[commonMember.name] is not ScriptObjectCollection types)
                    {
                        continue;
                    }

                    ScriptArray<ScriptObject>? matchingTypes = null;
                    foreach (var typeObj in types)
                    {
                        if (string.Equals(GetPrimaryAssemblyName(typeObj), assemblyName, StringComparison.Ordinal))
                        {
                            matchingTypes ??= new ScriptArray<ScriptObject>();
                            matchingTypes.Add(typeObj);
                        }
                    }

                    if (matchingTypes is not null)
                    {
                        group[commonMember.name] = matchingTypes;
                        hasTypes = true;
                    }
                }

                if (hasTypes)
                {
                    assemblyGroups.Add(group);
                }
            }

            ns["assembly_groups"] = assemblyGroups;
        }

        // Build api.assemblies in the order of projects
        ApiDotNetObject.Assemblies.Clear();
        var typesByAssembly = new Dictionary<string, List<ScriptObject>>(StringComparer.Ordinal);
        foreach (var objPair in ApiDotNetObject.Objects)
        {
            if (objPair.Value is not ScriptObject obj || !IsTypeDeclarationKind(GetTypeFromModel(obj)))
            {
                continue;
            }

            var assemblyName = GetPrimaryAssemblyName(obj);
            if (string.IsNullOrWhiteSpace(assemblyName))
            {
                continue;
            }

            if (!typesByAssembly.TryGetValue(assemblyName, out var list))
            {
                list = new List<ScriptObject>();
                typesByAssembly.Add(assemblyName, list);
            }

            list.Add(obj);
        }

        foreach (var assemblyName in orderedAssemblyNames)
        {
            var assemblyNamespaces = new ScriptArray<ScriptObject>();
            foreach (var ns in ApiDotNetObject.Namespaces)
            {
                if (EnumerateStrings(ns.GetSafeValue<ScriptArray>("assemblies")).Contains(assemblyName, StringComparer.Ordinal))
                {
                    assemblyNamespaces.Add(ns);
                }
            }

            var assemblyTypes = new ScriptArray<ScriptObject>();
            if (typesByAssembly.TryGetValue(assemblyName, out var rawTypes))
            {
                assemblyTypes.AddRange(rawTypes.OrderBy(
                    x => x.GetSafeValue<string>("fullName") ?? x.GetSafeValue<string>("name") ?? x.GetSafeValue<string>("uid"),
                    StringComparer.OrdinalIgnoreCase));
            }

            var assemblyObj = new ScriptObject
            {
                ["name"] = assemblyName,
                ["type"] = "Assembly",
                ["anchor"] = ApiDotNetTemplateHelpers.Handleize(assemblyName),
                ["summary"] = assemblySummary.TryGetValue(assemblyName, out var summary) ? summary : null,
                ["namespaces"] = assemblyNamespaces,
                ["types"] = assemblyTypes,
            };

            ApiDotNetObject.Assemblies.Add(assemblyObj);
        }
    }

    private void PopulateAssemblyUrls(IReadOnlyDictionary<string, DynamicContentObject> pagesByUid)
    {
        foreach (var assemblyObj in ApiDotNetObject.Assemblies)
        {
            var assemblyName = assemblyObj.GetSafeValue<string>("name");
            if (string.IsNullOrWhiteSpace(assemblyName))
            {
                continue;
            }

            var namespaces = assemblyObj.GetSafeValue<ScriptArray<ScriptObject>>("namespaces");
            if (namespaces is null || namespaces.Count == 0)
            {
                assemblyObj["url"] = null;
                continue;
            }

            var targetNamespace = namespaces.FirstOrDefault(ns =>
                string.Equals(ns.GetSafeValue<string>("uid"), assemblyName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ns.GetSafeValue<string>("name"), assemblyName, StringComparison.OrdinalIgnoreCase))
                ?? namespaces[0];

            var nsUid = targetNamespace.GetSafeValue<string>("uid");
            if (string.IsNullOrWhiteSpace(nsUid) || !pagesByUid.TryGetValue(nsUid, out var nsPage) || string.IsNullOrWhiteSpace(nsPage.Url))
            {
                assemblyObj["url"] = null;
                continue;
            }

            var groups = targetNamespace.GetSafeValue<ScriptArray<ScriptObject>>("assembly_groups");
            if (groups is not null && groups.Count > 1)
            {
                var anchor = assemblyObj.GetSafeValue<string>("anchor");
                if (string.IsNullOrWhiteSpace(anchor))
                {
                    anchor = ApiDotNetTemplateHelpers.Handleize(assemblyName);
                }
                assemblyObj["url"] = $"{nsPage.Url}#{anchor}";
            }
            else
            {
                assemblyObj["url"] = nsPage.Url;
            }
        }
    }

    private static string? GetPrimaryAssemblyName(ScriptObject obj)
    {
        return EnumerateStrings(obj.GetSafeValue<ScriptArray>("assemblies")).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
    }

    private static string? GetTypeFromModel(ScriptObject obj)
    {
        var type = obj["type"] as string;
        if (type == "Method" && obj.GetSafeValue<bool>("isEii"))
        {
            type = "EiiMethod";
        }

        return type;
    }

    private static IEnumerable<ScriptObject> EnumerateScriptObjects(ScriptArray? array)
    {
        return array?.OfType<ScriptObject>() ?? Enumerable.Empty<ScriptObject>();
    }

    private static IEnumerable<string> EnumerateStrings(ScriptArray? array)
    {
        return array?.OfType<string>() ?? Enumerable.Empty<string>();
    }

    private static ScriptArray GetOrCreateScriptArray(ScriptObject obj, string key)
    {
        if (obj.GetSafeValue<ScriptArray>(key) is ScriptArray array)
        {
            return array;
        }

        array = new ScriptArray();
        obj[key] = array;
        return array;
    }

    private readonly (string name, string type)[] CommonMembers = new (string name, string type)[]
    {
        ("constructors", "Constructor"),
        ("fields", "Field"),
        ("properties", "Property"),
        ("methods", "Method"),
        ("events", "Event"),
        ("operators", "Operator"),
        ("extensions", "Extension"),
        ("explicit_interface_implementation_methods", "EiiMethod"),
    };

    private readonly (string name, string type)[] CommonNamespaceMembers = new (string name, string type)[]
    {
        ("classes", "Class"),
        ("structs", "Struct"),
        ("interfaces", "Interface"),
        ("enums", "Enum"),
        ("delegates", "Delegate"),
    };

    private void RecycleCollection(ScriptObject obj, string name)
    {
        if (obj[name] is ScriptObjectCollection collect)
        {
            collect.Clear();
            _pool.Push(collect);
        }
        obj.Remove(name);
    }

    private void AddToMemberCollection(ScriptObject obj, string memberName, ScriptObject member)
    {
        if (!obj.TryGetValue(memberName, out var collectObj) || collectObj is not ScriptObjectCollection)
        {
            collectObj = _pool.Count > 0 ? _pool.Pop() : new ScriptObjectCollection();
            obj[memberName] = collectObj;
        }

        var collection = (ScriptObjectCollection) collectObj;
        collection.Add(member);
    }

    private class ScriptObjectCollection : List<ScriptObject>
    {
    }

    FileSystem GetCacheFileSystem()
    {
        return Site.CacheSiteFileSystem.GetOrCreateSubFileSystem((UPath)"/api/dotnet");
    }

    private void CollectProjectsFromConfiguration()
    {
        var globalIncludedReferences = ParseReferenceAssemblies(Config.References, "api.dotnet.references");
        var projects = Config.Projects;
        if (projects is null)
        {
            return;
        }

        // Collect csproj
        var rootDirectory = Site.SiteFileSystem.ConvertPathToInternal(UPath.Root);
        foreach (var projectEntry in projects)
        {
            string? projectName = null;
            string? projectSummary = null;
            var projectPath = projectEntry as string;
            ScriptObject? projectProperties = null;
            List<string>? projectIncludedReferences = null;

            // TODO: log error
            if (projectPath == null)
            {
                var projectObject = projectEntry as ScriptObject;
                if (projectObject != null)
                {
                    projectName = projectObject["name"] as string;
                    projectSummary = projectObject["summary"] as string;
                    projectPath = projectObject["path"] as string;
                    projectProperties = projectObject["properties"] as ScriptObject;
                    projectIncludedReferences = ParseReferenceAssemblies(projectObject["references"], $"api.dotnet.projects[{projectName ?? projectPath}].references");
                }
            }

            if (projectPath == null)
            {
                Site.Error($"Invalid project description {projectEntry}. Expecting a string or an object with at least a path {{ path: '...' }}");
                continue;
            }

            var includedReferences = MergeIncludedReferenceAssemblies(globalIncludedReferences, projectIncludedReferences);

            var entryPath = Path.GetFullPath(Path.Combine(rootDirectory, projectPath));
            if (File.Exists(entryPath))
            {
                Projects.Add(new ApiDotNetProject()
                {
                    Name = projectName ?? Path.GetFileNameWithoutExtension(entryPath),
                    Path = entryPath,
                    Summary = projectSummary,
                    Properties = projectProperties ?? new ScriptObject(),
                    IncludedReferenceAssemblies = includedReferences,
                });
            }
            else
            {
                var parentFolder = Path.GetDirectoryName(entryPath);
                while (!Directory.Exists(parentFolder))
                {
                    parentFolder = Path.GetDirectoryName(entryPath);
                    if (parentFolder == null)
                    {
                        break;
                    }
                }

                // TODO: log error
                if (parentFolder == null) continue;


                var globStr = entryPath.Substring(parentFolder.Length + 1);
                var glob = Glob.Parse(globStr.StartsWith("**") ? globStr : $"**/{globStr}");

                foreach (var entry in Directory.EnumerateFiles(parentFolder, "*.*proj", SearchOption.AllDirectories))
                {
                    if (glob.IsMatch(entry))
                    {
                        Projects.Add(new ApiDotNetProject()
                        {
                            Name = Path.GetFileNameWithoutExtension(entry),
                            Path = entry,
                            Summary = projectSummary,
                            Properties = projectProperties ?? new ScriptObject(),
                            IncludedReferenceAssemblies = includedReferences,
                        });
                    }
                }
            }
        }
    }

    private void BuildProjectsAndGenerateApi()
    {
        var cachefs = GetCacheFileSystem();
        var sharedProperties = Config.Properties ?? new ScriptObject();

        // Clean and build each project
        foreach (var project in Projects)
        {
            var apiFileName = $"{project.Name}.api.json";
            var apiJson = (UPath)$"/{apiFileName}";

            project.CachePath = apiJson;
            var apiFileCached = cachefs.FileExists(apiJson);
            project.CacheState = apiFileCached ? ApitDotNetCacheState.Found : ApitDotNetCacheState.NotFound;
            bool requiresRebuild = !apiFileCached;

            Site.Info(apiFileCached ?
                $"The api dotnet `{apiFileName}` is already cached. Verifying changes for `{project.Name}`." :
                $"Start building api dotnet for `{project.Name}`."
            );
            var clock = Stopwatch.StartNew();

            var rerunArguments = new List<string>();
            var didPrebuildProjectReferences = false;

            rebuild_doc:

            var buildProject = CreateDotNetBuildProgram(project, sharedProperties, rerunArguments, includeExtractorProps: true);

            try
            {
                var resultAsText = buildProject.Run();
                //Site.Info($"Result: {resultAsText}");
                var results = ExtractorHelper.FindResults(resultAsText);
                buildProject.Properties.TryGetValue("TargetFramework", out var targetFrameworkObject);
                var targetFramework = targetFrameworkObject as string ?? targetFrameworkObject?.ToString();
                var selectedResult = ApiDotNetResultSelector.SelectBestResult(results, project.Path, project.Name, targetFramework ?? string.Empty);

                Site.Info($"End {(apiFileCached ? "verifying" : "building")} api dotnet for `{project.Name}` completed in {clock.Elapsed.TotalMilliseconds}ms. {(results.Count == 0 ? "No new api files generated." : $"Generated new api files {results.Count}.")} ");

                results.Sort();
                if (results.Count == 0)
                {
                    if (requiresRebuild)
                    {
                        if (rerunArguments.Count > 0)
                        {
                            project.CacheState = ApitDotNetCacheState.Invalid;
                            Site.Error($"Unable to build api dotnet for `{project.Name}`");
                        }
                        else
                        {
                            rerunArguments.Add("-t:Clean;Build");
                            goto rebuild_doc;
                        }
                    }
                    else
                    {
                        Site.Info($"The api dotnet for `{project.Name}` is up-to-date.");
                    }
                }
                else
                {
                    if (string.IsNullOrEmpty(selectedResult))
                    {
                        project.CacheState = ApitDotNetCacheState.Invalid;
                        Site.Error($"Unable to select the api dotnet output for `{project.Name}`. Reported outputs: {string.Join(", ", results)}");
                        continue;
                    }

                    if (results.Count > 1)
                    {
                        Site.Warning($"Multiple api dotnet output generated for `{project.Name}`. Using selected output {selectedResult}");
                    }

                    var file = selectedResult;
                    var sourceFs = new PhysicalFileSystem();
                    var sourcePath = sourceFs.ConvertPathFromInternal(file);

                    Site.Info($"Caching api dotnet {apiJson}");
                    sourceFs.CopyFileCross(sourcePath, cachefs, apiJson, true);
                    project.CacheState = ApitDotNetCacheState.New;
                }
            }
            catch (DotNetProgramException ex) when (!didPrebuildProjectReferences && ShouldPrebuildProjectReferencesForMissingAnalyzer(ex.Message))
            {
                // When BuildProjectReferences=false (commonly used for API extraction speed), analyzer-only project references
                // (source generators, analyzers) might not have been built yet on a fresh checkout.
                Site.Warning($"API dotnet build for `{project.Name}` failed due to missing referenced analyzer outputs. Building project references once and retrying.");

                var prebuild = CreateDotNetBuildProgram(project, sharedProperties, rerunArguments, includeExtractorProps: false);
                prebuild.Properties["BuildProjectReferences"] = true;
                prebuild.Run();

                didPrebuildProjectReferences = true;
                goto rebuild_doc;
            }
            catch (Exception ex)
            {
                Site.Error(ex, $"Error while building api dotnet for `{project.Name}`. Reason: {ex.Message}");
            }
        }
    }

    private DotNetProgram CreateDotNetBuildProgram(ApiDotNetProject project, ScriptObject sharedProperties, List<string> rerunArguments, bool includeExtractorProps)
    {
        var buildProject = new DotNetProgram("build")
        {
            Arguments =
            {
                "-c", Config.SolutionConfiguration ?? "Release",
                project.Path
            },
            WorkingDirectory = Path.GetDirectoryName(project.Path) ?? Environment.CurrentDirectory
        };
        buildProject.Arguments.AddRange(rerunArguments);

        // Copy global properties
        foreach (var prop in sharedProperties)
        {
            if (prop.Value == null) continue;
            buildProject.Properties[prop.Key] = prop.Value;
        }

        // Overrides with the properties from the project
        if (project.Properties != null)
        {
            foreach (var prop in project.Properties)
            {
                if (prop.Value == null) continue;
                buildProject.Properties[prop.Key] = prop.Value;
            }
        }

        // Make sure we have the last word for configuration.
        buildProject.Properties["Configuration"] = Config.SolutionConfiguration ?? "Release";

        if (includeExtractorProps)
        {
            buildProject.Properties["CustomBeforeMicrosoftCommonProps"] = _customMsBuildFileProps;
            if (project.IncludedReferenceAssemblies.Count > 0)
            {
                buildProject.Properties[IncludeReferenceAssembliesProperty] = string.Join(";", project.IncludedReferenceAssemblies);
            }
        }

        return buildProject;
    }

    private static readonly Regex MissingMetadataFileRegex = new Regex(@"CS0006:\s*Metadata file '([^']+\.dll)' could not be found", RegexOptions.Compiled);

    private static bool ShouldPrebuildProjectReferencesForMissingAnalyzer(string errorText)
    {
        if (string.IsNullOrEmpty(errorText))
        {
            return false;
        }

        var matches = MissingMetadataFileRegex.Matches(errorText);
        if (matches.Count == 0)
        {
            return false;
        }

        // Heuristic: if any missing dll looks like a local project output under bin/*/*, prebuild can fix it.
        foreach (Match match in matches)
        {
            var path = match.Groups[1].Value;
            if (path.IndexOf(@"\bin\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                path.IndexOf("/bin/", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private List<string> ParseReferenceAssemblies(object? referencesObject, string contextName)
    {
        if (referencesObject == null)
        {
            return new List<string>();
        }

        if (referencesObject is string singleReference)
        {
            singleReference = singleReference.Trim();
            if (singleReference.Length == 0)
            {
                return new List<string>();
            }

            return new List<string> { singleReference };
        }

        if (referencesObject is not ScriptArray referencesArray)
        {
            Site.Error($"Invalid `{contextName}` value. Expecting a string or an array of strings.");
            return new List<string>();
        }

        var references = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var referenceObject in referencesArray)
        {
            if (referenceObject is not string reference)
            {
                Site.Error($"Invalid `{contextName}` entry `{referenceObject}`. Expecting only strings.");
                continue;
            }

            reference = reference.Trim();
            if (reference.Length == 0)
            {
                continue;
            }

            references.Add(reference);
        }

        return references.ToList();
    }

    private static List<string> MergeIncludedReferenceAssemblies(List<string>? globalReferences, List<string>? projectReferences)
    {
        if ((globalReferences == null || globalReferences.Count == 0) && (projectReferences == null || projectReferences.Count == 0))
        {
            return new List<string>();
        }

        var mergedReferences = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (globalReferences != null)
        {
            foreach (var reference in globalReferences)
            {
                mergedReferences.Add(reference);
            }
        }

        if (projectReferences != null)
        {
            foreach (var reference in projectReferences)
            {
                mergedReferences.Add(reference);
            }
        }

        return mergedReferences.ToList();
    }

    private bool LoadGeneratedApis()
    {
        if (!Site.Config.SharedCache.TryGetValue(GlobalCacheKey.Instance, out var apiGlobalCacheObj) || !(apiGlobalCacheObj is ScriptObject))
        {
            apiGlobalCacheObj = new ScriptObject();
            Site.Config.SharedCache[GlobalCacheKey.Instance] = apiGlobalCacheObj;
        }

        var apiGlobalCache = (ScriptObject) apiGlobalCacheObj;

        var validAssemblyNames = new HashSet<string>();

        bool rebuildCache = false;
            
        var cacheFs = GetCacheFileSystem();
        foreach (var project in Projects)
        {
            switch (project.CacheState)
            {
                case ApitDotNetCacheState.Invalid:
                    break;
                case ApitDotNetCacheState.NotFound:
                    break;
                case ApitDotNetCacheState.Found:
                    project.Api = apiGlobalCache.GetSafeValue<ScriptObject>(project.Name);
                    if (project.Api == null)
                    {
                        goto case ApitDotNetCacheState.New;
                    }
                    else
                    {
                        validAssemblyNames.Add(project.Name);
                    }
                    break;
                case ApitDotNetCacheState.New:
                {
                    var clock = Stopwatch.StartNew();
                    using var stream = cacheFs.OpenFile(project.CachePath, FileMode.Open, FileAccess.Read);
                    project.Api = JsonUtil.FromStream(stream, (string) project.CachePath) as ScriptObject ?? new ScriptObject();
                    Site.Info($"Api loaded for {project.Name} in {clock.Elapsed.TotalMilliseconds}ms {project.Api.Count} members");
                    apiGlobalCache[project.Name] = project.Api;
                    validAssemblyNames.Add(project.Name);
                    rebuildCache = true;
                }
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        // Cleanup the cache if assemblies loaded are no longer necessary
        foreach (var cachedName in apiGlobalCache.Keys.ToList())
        {
            if (!validAssemblyNames.Contains(cachedName))
            {
                rebuildCache = true;
                apiGlobalCache.Remove(cachedName);
            }
        }

        return rebuildCache;
    }

    private class GlobalCacheKey
    {
        public static readonly GlobalCacheKey Instance = new GlobalCacheKey();
    }
}
