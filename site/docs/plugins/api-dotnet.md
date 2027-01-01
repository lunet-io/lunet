---
title: "API module (.NET)"
---

# API module (.NET)

Lunet generates .NET API pages from one or more `.csproj` files with `api.dotnet`.

## Quick start (`config.scriban`)

```scriban
with api.dotnet
  title = "MyProject API Reference"
  path = "/api"
  menu_name = "api"
  menu_title = "API Reference"
  config = "Release"
  properties = { TargetFramework: "net10.0" }
  projects = [
    { name: "MyProject", path: "../src/MyProject/MyProject.csproj" }
  ]
end
```

This generates API pages under `path` (default `/api`) and registers all API UIDs for `xref:` links.

For a local sample API that you only want during `lunet serve`/`--dev`, wrap it with:

```scriban
if environment == "dev"
  with api.dotnet
    # sample/local API config
  end
end
```

## Configuration reference

{.table}
| Property | Type | Default | Description |
|---|---|---|---|
| `api.dotnet.title` | string | `"<site title> .NET API Reference"` | Title of the generated API root page |
| `api.dotnet.path` | string | `"/api"` | Root URL/path for generated API pages |
| `api.dotnet.menu_name` | string | `"api"` | Menu name exposed on `site.menu.<name>` |
| `api.dotnet.menu_title` | string | `api.dotnet.title` | Root menu title |
| `api.dotnet.menu_width` | int | `4` | Sidebar width hint for this menu |
| `api.dotnet.max_slug_length` | int | `96` | Maximum URL slug length for generated member/namespace pages; long UIDs are shortened with a stable hash suffix |
| `api.dotnet.config` | string | `"Release"` | Build configuration passed to `dotnet build` |
| `api.dotnet.properties` | object | empty | Extra MSBuild properties (`-p:`), e.g. `TargetFramework` |
| `api.dotnet.projects` | array | required | Projects to extract (`string` or object entries) |
| `api.dotnet.references` | array<string> | empty | Referenced assemblies to include for all projects |
| `api.dotnet.kind_icons` | object | built-in icon map | Optional icon overrides by API kind (`Class`, `Struct`, `Method`, `Extension`, `default`, …). Value can be a Bootstrap icon class (`"bi-lightning-charge"`) or raw `<i>` HTML |
| `api.dotnet.external_apis` | object/array | empty | Maps external UIDs (usually assembly/namespace prefixes) to another Lunet API base URL for cross-site xref links |
| `api.dotnet.include_helper` | string | empty | Optional additional helper include loaded for generated API pages (built-in helpers are implemented in C#) |
| `api.dotnet.layout` | string | `"_default"` | Base layout used by generated API pages |
| `api.dotnet.table_class` | string | `"api-dotnet-members list-group list-group-flush"` | CSS classes used by default API member lists. Can also be overridden via `members_class` |

Project entry object:

{.table}
| Key | Type | Required | Description |
|---|---|---|---|
| `name` | string | no | Logical project name (cache id). Defaults to project filename |
| `path` | string | yes | Path to a `.csproj` (or glob pattern) |
| `summary` | string | no | Optional short description of the assembly shown on the API start page and shared namespace pages. Falls back to the project's MSBuild `<Description>` when omitted |
| `properties` | object | no | Per-project MSBuild properties (override `api.dotnet.properties`) |
| `references` | array<string> / string | no | Per-project referenced assemblies to include |

`api.dotnet.external_apis` accepts:

- object map form
- array form with `{ uid_prefix, url, max_slug_length? }` (or `assembly` instead of `uid_prefix`)

Example:

```scriban
with api.dotnet
  external_apis = [
    { assembly: "XenoAtom.Terminal", url: "https://xenoatom.github.io/terminal/api" }
    { assembly: "XenoAtom.Terminal.UI", url: "https://xenoatom.github.io/terminal/api" }
    { assembly: "XenoAtom.Ansi", url: "https://xenoatom.github.io/terminal/api" }
  ]
end
```

When an unresolved xref UID matches a configured prefix, Lunet builds a remote URL using the same Lunet API slug algorithm (`max_slug_length` defaults to local `api.dotnet.max_slug_length`) and links to that remote page.

## Generated pages

Lunet creates dynamic pages:

- `<path>/` with `layout_type = "api-dotnet"` (API root)
- `<path>/<namespace-uid>/` with `layout_type = "api-dotnet-namespace"`
- `<path>/<member-uid>/` with `layout_type = "api-dotnet-member"`

For very long UIDs (common with large generic signatures), Lunet automatically shortens the page slug to stay filesystem-safe on Windows while keeping URLs deterministic.

Default templates:

- `src/Lunet.Api.DotNet/shared/.lunet/layouts/_default.api-dotnet.sbn-md`
- `src/Lunet.Api.DotNet/shared/.lunet/layouts/_default.api-dotnet-namespace.sbn-md`
- `src/Lunet.Api.DotNet/shared/.lunet/layouts/_default.api-dotnet-member.sbn-md`
- `src/Lunet.Api.DotNet/shared/.lunet/includes/_builtins/api-dotnet-helpers.sbn-html` (optional extension point)

Override by adding files with the same names under `site/.lunet/layouts` or `site/.lunet/includes`.

By default, generated API lists use Bootstrap table classes (`.table`, `.table-striped`, `.table-hover`, `.table-sm`).

## Automatic menu integration

`api.dotnet` now builds a menu tree automatically:

- root (`menu_title`)
- namespaces
- assembly folders (only when a namespace contains types from more than one assembly)
- namespace members (types)
- type member groups (constructors, fields, properties, methods, events, operators, extensions, explicit interface implementations)
- actual member pages inside each group

The generated menu is available as `site.menu.<menu_name>` and every API page receives:

- `page.menu_item` (current menu node)
- `page.menu` (renderable menu root/subtree like normal menus)

You can therefore render API menus with the same helpers as `menu.yml` menus.

Generated API menus keep Bootstrap icons (`bi-*`) as markup and escape symbol names as text, so generic signatures such as `ReadOnlySpan<Object>` display correctly in sidebars and breadcrumbs.
In custom layouts, use `html.escape member.name` for a raw symbol name. Do not escape the HTML returned by `menu.render`, `menu.breadcrumb`, or `xref_to_html_link`.
When using deep API trees, render with a higher menu depth (for example `depth: 6`) so namespace/type/member levels are visible.

## Referencing API root from manual menus

You can reference the API root in `menu.yml`:

```yaml
home:
  - { path: readme.md, title: Home }
  - { path: api/readme.md, title: API Reference, folder: true }
```

When `folder: true`, Lunet reuses the generated API hierarchy as children of this menu item.
This makes API navigation work without creating a dedicated `api/menu.yml`.

## Data available in templates

Root API page (`api-dotnet`):

- `api.assemblies` -> ordered list of assembly objects (in the order of `projects`), each with `name`, `summary`, `url`, `anchor`, `namespaces`, and `types`
- `api.namespaces` -> namespace objects
- `api.objects` -> UID -> API object map
- `api.references` -> UID -> reference object map

When `api.assemblies` has more than one assembly, the default root layout lists the assemblies (with their summaries and links) above the namespaces. When a site has only one assembly, the start page lists only the namespaces.

Namespace page (`api-dotnet-namespace`) variable:

- `namespace` (`uid`, `name`, `summary`, `remarks`, `assemblies`, `assembly_groups`, `classes`, `structs`, `interfaces`, `enums`, `delegates`)

`namespace.assemblies` contains the deduplicated assembly names in `projects` order. When a namespace has types from more than one assembly, the default namespace layout groups types under each assembly's heading (with unique heading anchors so the start page and menu can link directly to each assembly group). Single-assembly namespaces keep the flat type-kind layout.

Member page (`api-dotnet-member`) variable:

- `member` (`uid`, `type`, `name`, `fullName`, `namespace`, `assemblies`, `summary`, `remarks`, `syntax`, `constructors`, `fields`, `properties`, `methods`, `events`, `operators`, `extensions`, `explicit_interface_implementation_methods`)

`member.extensions` of a type contains the extension methods declared for that type. An extension of a generic type is included when its receiver uses distinct type parameters only (`IBox<T>`, `IPair<A, B>`); one that applies only to some constructions of the type (`IBox<string>`, `IBox<Task<T>>`, `IPair<T, T>`) is not. This check uses the receiver’s type arguments, not generic constraints such as `where T : struct`.

Global helper:

- `apiref "My.Namespace.Type"` -> API object by UID (or `null`)

### C# 14 extension members

The members of an `extension(...)` block (methods, properties and operators, static ones included) are members of the static class that declares the block. Like classic extension methods, they are also in `member.extensions` of the extended type:

- `isExtensionMethod` is `true` for all of them. For instance members, `syntax.parameters[0]` is the receiver. For static members, `extensionReceiver` holds the receiver type UID and `syntax.parameters` contains only the declared parameters.
- `name` and `syntax.content` show the block: `extension(Box).IsEmpty` is declared as `extension(Box box) { public bool IsEmpty { get; } }`.
- The block's `<param>` documents the instance receiver. Its `<typeparam>` documentation applies to all members. The `<summary>` of the block is used for members without one.
- `uid` is the ID of the static method that implements the member. For a method, it is the same as for the equivalent classic extension method. A property uses its public getter's ID, or the setter's ID if only the setter is public. When both are public, `extensionSetter` holds the setter UID. The setter URL redirects to the property, and both UIDs work in xrefs.

| Member of `extension(Box box)` in `My.BoxExtensions` | UID |
|---|---|
| `void Grow(int amount)` | `My.BoxExtensions.Grow(My.Box,System.Int32)` |
| `bool IsEmpty { get; }` | `My.BoxExtensions.get_IsEmpty(My.Box)` |
| `static Box Create(int size)` | `My.BoxExtensions.Create(System.Int32)` |
| `static Box operator +(Box a, Box b)` | `My.BoxExtensions.op_Addition(My.Box,My.Box)` |

## Linking with xref

Markdown:

```markdown
See [NuGetVersion](xref:NuGet.Versioning.NuGetVersion).
```

DocFX-style inline (long and short forms):

```markdown
<xref href="NuGet.Versioning.NuGetVersion"></xref>
<xref:NuGet.Versioning.NuGetVersion>
```

Scriban:

```scriban
{{ '{{ $link = "NuGet.Versioning.NuGetVersion" | xref }}' }}
{{ '{{ if $link }}' }}<a href="{{ '{{ $link.url }}' }}">{{ '{{ $link.fullname }}' }}</a>{{ '{{ end }}' }}
```

## Referenced assemblies

Use `references` to include API from referenced assemblies (for example NuGet packages or referenced projects):

- `api.dotnet.references` applies to all configured projects
- `projects[i].references` applies only to one project
- both lists are merged (duplicates removed)
- if multiple projects pull in the same referenced assembly, duplicate UIDs from that assembly are deduplicated (preferring the copy with richer documentation); duplicate UIDs from different assemblies remain an error naming both assemblies

If XML docs are available for referenced assemblies (including `<ProjectReference>` reference assemblies under `obj/.../ref/` whose `.xml` file is emitted in the parent intermediate folder), summaries and remarks are surfaced.

## Namespace and member docs from Markdown

`api.dotnet` also merges extra Markdown docs into existing API UIDs.

Convention (automatic):

- Put Markdown files under your project `apidocs/` folder (`<project>/apidocs/**/*.md`)
- Add YAML frontmatter with `uid: <exact API uid>`
- Add sections using `# Summary`, `# Remarks`, and optionally repeated `# Example`

Example (`src/MyProject/apidocs/MyCompany.MyProduct.md`):

```markdown
---
uid: MyCompany.MyProduct
---

# Summary
Namespace summary from Markdown.

# Remarks
Longer namespace remarks from Markdown.
```

The `uid` can target a namespace, type, or member (trailing YAML comments like `uid: MyCompany.MyProduct # shared` are ignored). Content is merged into the generated model before rendering pages.

When multiple projects share a namespace, `summary`, `remarks`, and `example` are each taken from the first project that provides one. If two projects provide different values for the same section, Lunet keeps the first one and logs a warning naming both projects. On namespace pages, `remarks` are rendered above the type lists.

## Example in this repository

The Lunet docs site uses:

- `site/config.scriban` -> `api.dotnet` configuration (enabled only when `environment == "dev"`)
- `src/Lunet.ApiExample.Primitives/Lunet.ApiExample.Primitives.csproj` and `src/Lunet.ApiExample/Lunet.ApiExample.csproj` -> local multi-assembly sample projects rendered under `/api` (sharing the `Lunet.ApiExample` namespace)
- `src/Lunet.ApiExample/apidocs/*.md` -> namespace summary/remarks merged from Markdown (`Lunet.ApiExample`, `Lunet.ApiExample.Advanced`, `Lunet.ApiExample.Http`)
- sample API includes multiple namespaces and broad modern C# surface (C# 9-14 style features: records, required/init members, primary constructors, checked operators, unsigned right shift, ref/scoped APIs, static abstract interface members, `allows ref struct`, extension members, native/function pointer signatures)

Public cross-site examples generated with Lunet:

- <https://xenoatom.github.io/logging/api/>
- <https://xenoatom.github.io/commandline/api/>
- <https://xenoatom.github.io/terminal/api/>

## See also

- [API module](api.md) - the `site.api` registry
- [Markdown module](markdown.md) - `xref:` link resolution in content pages
- [Menus module](menus.md) - rendering the auto-generated API menu
- [Search module](search.md) - API pages are included in site search index
