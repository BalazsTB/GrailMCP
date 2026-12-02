# Merlin MCP Server — Design

**Date:** 2026-11-26
**Status:** Approved design, ready for implementation plan
**Project:** `C:\Users\bbodi\source\repos\MerlinMCPServer\Merlin.MCP`

## 1. Goal

Coding agents that work in Merlin-based applications must find existing functionality in the
Merlin base library before they write their own code. `Merlin.MCP` is a local MCP server
that uses Roslyn to read the Merlin source and gives agents tools to search
and inspect its API.

## 2. Context

- **Base library:** `Labman.Merlin`, a legacy (non-SDK-style) .NET Framework 4.8 WPF class
  library, C# 7.3, approximately 816 source files and 230 XAML pages.
  Source: `C:\Users\bbodi\source\repos\MerlinBaseApplication\BaseApp Library\Source Code`.
- `BaseApp Library\Labman.sln` contains two projects, `Labman.Merlin32` and `Labman.Merlin64`.
  Both produce assembly `Labman.Merlin` from the same source files.
- Consumer applications use a **DLL reference** to
  `External References\Labman\Merlin\64bit\Labman.Merlin.dll`. No XML documentation file is
  next to that DLL.
- The build machine has Visual Studio 18 Professional, the .NET Framework 4.8 reference
  assemblies, and .NET SDKs 10.0.301 and 11.0.100. The Merlin64 project is NuGet-restored
  (`PackageReference`).
- `Merlin.MCP` already exists as a scaffold: `net10.0`, packages `ModelContextProtocol` 2.4.0,
  `Microsoft.Extensions.Hosting` 11.0.0, `Microsoft.CodeAnalysis.CSharp.Workspaces` 5.12.0,
  `Microsoft.CodeAnalysis.Workspaces.MSBuild` 5.12.0, `Microsoft.Build.Locator` 1.11.2.
  `Program.cs` refers to a `LibraryIndex` type that does not exist yet.

## 3. Decisions

| Topic | Decision |
|---|---|
| Source of truth | The latest library **source**. One shared index. No version awareness. |
| Source loading | Roslyn `MSBuildWorkspace` (approach A). An early spike verifies that the legacy WPF project loads. |
| Configuration | Environment variable `BASE_LIBRARY_SOLUTION` only. The value is the path of a `.csproj`, `.sln` or `.slnx`. Recommended value: the path of `Labman.Merlin64.csproj`. |
| Indexed accessibility | Public types. Their public, protected and protected internal members. |
| Index freshness | Build once at startup, in the background. Restart the server to see source changes. |
| Storage | In memory only. |
| Distribution | Framework-dependent publish folder. Clients start it with `dotnet <folder>\Merlin.MCP.dll`. |
| Transport | stdio. |
| Tools (v1) | `search_library`, `get_symbol`, `list_namespaces`, `get_namespace`, `find_extension_methods`, `get_type_members`, `get_source`. |

### Non-goals (v1)

- Exposing the `merlin-kb` markdown knowledge base.
- Version awareness (indexing the DLL that a consumer project references).
- File watching, a `refresh_index` tool, or any automatic re-index.
- SQLite, vector embeddings, semantic search.
- `.NET global tool` packaging.
- Resolution of `<inheritdoc/>`.
- `find_implementations`, DI registration discovery, usage examples from tests.

## 4. Architecture

```mermaid
flowchart LR
  Env[BASE_LIBRARY_SOLUTION] --> Loader
  subgraph Merlin.MCP
    Provider[IndexProvider<br/>background build] --> Loader[SolutionLoader<br/>MSBuildWorkspace]
    Loader --> Extractor[SymbolExtractor]
    Extractor --> Index[(LibraryIndex<br/>in memory)]
    Tools[LibraryTools<br/>7 MCP tools] --> Provider
  end
  Agent[Coding agent] -- stdio --> Tools
```

### 4.1 Components

| Component | File | Responsibility | Depends on |
|---|---|---|---|
| `Program` | `Program.cs` | Validate config. Configure logging to stderr. Register services. Start the MCP stdio server. | All below |
| `LibrarySymbol` | `DataModels\LibrarySymbol.cs` | Immutable record for one indexed symbol (section 5). | — |
| `SolutionLoader` | `Indexing\SolutionLoader.cs` | Open the project or solution with `MSBuildWorkspace`. Select projects. Force doc-comment parsing. Return `Compilation`s. | Roslyn MSBuild |
| `SymbolExtractor` | `Indexing\SymbolExtractor.cs` | Convert one `Compilation` into `LibrarySymbol`s. No MSBuild dependency. | Roslyn |
| `DocumentationText` | `Indexing\DocumentationText.cs` | Convert doc-comment XML to plain text (summary, search text). | — |
| `LibraryIndex` | `Indexing\LibraryIndex.cs` | Immutable lookups and queries (search, type resolution, extensions, members). | `LibrarySymbol` |
| `IndexProvider` | `Indexing\IndexProvider.cs` | `IHostedService`. Starts the build on a background task. Exposes `Task<LibraryIndex> GetIndexAsync(CancellationToken)`. | Loader, Extractor |
| `LibraryTools` | `Tools\LibraryTools.cs` | The 7 MCP tools. Format JSON results. | `IndexProvider` |

### 4.2 Startup flow

1. `Program` reads `BASE_LIBRARY_SOLUTION`. If the variable is missing, the file does not
   exist, or the extension is not `.csproj`, `.sln` or `.slnx`, write one line to stderr and
   exit with code 1.
2. No `MSBuildLocator` registration. Roslyn 5.x `MSBuildWorkspace` runs MSBuild in an
   out-of-process BuildHost (`BuildHost-net472` for the legacy project). The spike (9.1)
   proved that the in-process registration is not necessary, so the call and the
   `Microsoft.Build.Locator` package are removed.
3. The host starts with the application folder (`AppContext.BaseDirectory`) as the content
   root, not the MCP client's working directory. `IndexProvider.StartAsync` starts the index build on a background task and
   returns immediately. The MCP server answers `initialize` and `tools/list` without waiting
   for the index.
4. Build steps:
    1. `SolutionLoader` opens the path. For `.csproj`, it calls `OpenProjectAsync`. For `.sln`
      or `.slnx`, it calls `OpenSolutionAsync` and groups projects by `AssemblyName`. In each
      group it keeps one project: `CompilationOptions.Platform` `X64` first, then `AnyCpu` or
      `AnyCpu32BitPreferred`, then any other platform; on a tie, the first in solution order.
      This matches the 64-bit DLL that consumer applications reference. It logs a warning
      for each skipped project.
    2. For each kept project, set the parse options to `DocumentationMode.Parse`. This makes
      `GetDocumentationCommentXml()` work even when the project does not generate a
      documentation file.
    3. Get the `Compilation` for each kept project.
    4. `SymbolExtractor` extracts symbols from each compilation.
    5. Build the `LibraryIndex`. Dispose the workspace. Keep only the records.
5. Log: chosen projects, skipped projects, workspace diagnostic count (with the first 20
   diagnostics), symbol count, and elapsed time.

## 5. Data model

```csharp
public sealed record LibrarySymbol(
    string Id,                 // Doc-comment ID, e.g. "M:Labman.X.Y.Run(System.Int32)"
    string Name,               // Simple name, e.g. "Run". Constructors use the containing type's name.
    string FullName,           // Namespace + containing types + Name, e.g. "Labman.X.Y.Run"; ctor: "Labman.X.Y.Y"
    string Namespace,
    string Kind,               // Class|Struct|Interface|Enum|Delegate|Method|Constructor|Property|Field|Event|EnumMember
    string Accessibility,      // Public|Protected|ProtectedInternal
    string Signature,          // C# display string (see 5.2)
    string Summary,            // Plain text of <summary>, whitespace collapsed; "" if none
    string Documentation,      // Raw doc-comment XML; "" if none
    string SearchText,         // Lowercase plain text of summary, remarks, param, returns
    string? ContainingTypeId,
    bool IsStatic, bool IsAbstract, bool IsVirtual, bool IsOverride, bool IsSealed,
    string? ObsoleteMessage,   // null if not [Obsolete]; "" if [Obsolete] without message
    string Project,            // Assembly name
    string? FilePath,          // First non-generated source location
    int? StartLine,            // 1-based, see 5.4
    int? EndLine,              // 1-based, inclusive, see 5.4
    IReadOnlyList<string> OtherFilePaths, // Other non-generated files of a partial type
    IReadOnlyList<string> BaseTypes,   // Types only: base chain, most-derived first, fully qualified, no generic args
    IReadOnlyList<string> Interfaces,  // Types only: AllInterfaces, fully qualified, no generic args
    bool IsExtension,
    string? ReceiverTypeKey,   // Extension methods only (see 6.5); null when receiver is a type parameter
    bool IsGenericReceiver);
```

### 5.1 Inclusion rules

A symbol is indexed when all of these are true:

1. It is a type, or a member of an indexed type.
2. Types: `DeclaredAccessibility == Public`, and every containing type is indexed.
3. Members: accessibility is `Public`, `Protected` or `ProtectedOrInternal`. Protected and
   protected internal members of **sealed** types are excluded.
4. It is not implicitly declared.
5. Methods: `MethodKind` is `Ordinary` or `Constructor`. Accessors, operators, conversions,
   static constructors and destructors are excluded.
6. It has no `[GeneratedCode]` attribute.
7. At least one source location is not in a file that ends with `.g.cs` or `.g.i.cs`.

### 5.2 Signature format

Use a `SymbolDisplayFormat` with: minimally qualified types; accessibility and modifiers;
type keyword (`class`, `interface`); member type; parameters with type, name, default value,
`params`/`ref`/`out` and the extension `this`; type parameters and constraints.

### 5.3 Documentation text

- `Summary`: the inner text of `<summary>`. `<see cref="X:Ns.Type.Member"/>` becomes
  `Member`. `<paramref name="x"/>` and `<typeparamref name="T"/>` become the name.
  Collapse whitespace.
- `SearchText`: the same conversion for `<summary>`, `<remarks>`, `<param>`, `<returns>`,
  joined with spaces, lowercase.
- Malformed XML: `Summary` and `SearchText` are the raw text with tags removed.

### 5.4 Declaration span

The declaration node is the syntax node of the first non-generated location. For a field,
use the enclosing `FieldDeclarationSyntax` (one declaration can declare several fields).
`StartLine` is the line of the first doc-comment trivia of that node, or of the node start
when it has no doc comment. Attributes are part of the node. `EndLine` is the line of the
node end.

## 6. Tool contracts

All tools are async. They wait for the index with `GetIndexAsync(...).WaitAsync(timeout)`.
The timeout comes from an options value (default 120 s) so that tests can set a short value.
They return compact JSON (camelCase, null properties omitted). The serializer uses
`JavaScriptEncoder.UnsafeRelaxedJsonEscaping`, so `<`, `>` and `'` in signatures and documentation
stay readable (`IEnumerable<T>`, not `IEnumerable\u003CT\u003E`).

**Brief item** (used in lists): `{ id, kind, name, namespace, signature, summary, obsolete? }`.
`obsolete` is present only when the symbol is obsolete; its value is the message.

**Full item:** all `LibrarySymbol` fields except `SearchText`.

### 6.1 `search_library(query, kind?, limit = 20)`

Description for agents: *"Search the shared Merlin base library for existing functionality.
Use this before you implement reusable code."*

- Terms: split `query` on `\w+`. Also split each term at PascalCase, underscore and digit
  boundaries. Lowercase, remove duplicates, drop terms shorter than 2 characters.
- Score per term (case-insensitive `Contains`): `Name` +5, `Signature` +3, `SearchText` +1.
- +10 when `Name` equals the trimmed query (case-insensitive).
- Obsolete symbols: score × 0.5.
- Keep only score > 0.
- `kind` (optional, case-insensitive): exact match on `Kind`. The value `Type` matches all
  type kinds.
- Order: score descending, then types before members, then shorter `Name`, then `Id` ordinal.
- `limit` is clamped to 1–50.
- Returns `{ totalMatches, results: [brief item] }`.

### 6.2 `get_symbol(name)`

Resolution tiers. Return the first tier that has matches:

1. `Id` equals `name` (ordinal).
2. `FullName` equals `name` (case-insensitive). Returns all overloads.
3. `Name` equals `name` (case-insensitive).

In tiers 2 and 3, when at least one match is a type, return only the type matches. A
constructor has the same `Name` and `FullName` as its type, so without this rule
`get_symbol("Widget")` and `get_source("Widget")` would be ambiguous.

Returns `{ totalMatches, results: [full item] }`, max 20 results. No match returns
`{ totalMatches: 0, hint }`, where the hint suggests `search_library`.

### 6.3 `list_namespaces()`

Returns `[{ namespace, typeCount }]` ordered by namespace.

### 6.4 `get_namespace(namespaceName, offset = 0, limit = 100)`

Types only (no members) whose `Namespace` equals `namespaceName` (case-insensitive), ordered
by `Name`. `limit` is clamped to 1–500. Returns `{ total, offset, results: [brief item] }`.
Unknown namespace returns `{ total: 0, hint }`, where the hint suggests `list_namespaces`.

### 6.5 `find_extension_methods(typeName)`

**Type-name normalization** (also used by 6.6): trim, remove `global::`, remove generic
arguments (`List<int>` → `List`, `` IEnumerable`1 `` → `IEnumerable`), remove an array
suffix (`byte[]` → `byte`) and a nullable `?`, map C# keywords to
`System` types (`string` → `System.String`, `int` → `System.Int32`, `object` →
`System.Object`, and the other built-in keywords).

**Receiver key:** the fully qualified name of the receiver type's original definition,
without generic arguments (for example `System.Collections.Generic.IEnumerable`).
An array receiver uses the key of its element type (`this int[] values` → `System.Int32`),
so that `find_extension_methods("int[]")` finds it. A lookup for the element type
(`int`) also returns these methods; the signature shows the array receiver.
When the receiver is a type parameter, or an array of a type parameter (`this T[] items`),
the key is null and `IsGenericReceiver` is true.

**Matching:**

1. Resolve `typeName` to library types: an exact type `Id` first (for example
   `` T:Labman.RelayCommand`1 ``), then `FullName`, then `Name`. The `Id` tier is the only way
   to select one of two types that share a `FullName`, such as `Foo` and `Foo<T>`.
   If more than one library type matches, return `{ ambiguous: true, candidates: [brief item], hint }`,
   where the hint says to pass the `id` of one candidate as `typeName`.
2. Target keys:
    - Library type found: its `FullName`, plus its `BaseTypes`, plus its `Interfaces`.
    - No library type: the normalized name. A method matches when its receiver key equals
     the name, or the last segment of its receiver key equals the name.
3. Returns `{ type, matches: [{ matchedOn, method: brief item }], genericReceiver: [brief item], receiverTypes?, hint? }`.
   `genericReceiver` lists all extension methods with a type-parameter receiver; their
   signature shows the constraints.
   `receiverTypes` and `hint` appear only when no library type matched. `receiverTypes` is
   the ordered, distinct list of all receiver keys in the index. The hint tells the agent that
   extensions of base types and interfaces are not found automatically for non-library types,
   and that it should call the tool again for each base type or interface in `receiverTypes`
   (for example `IEnumerable<T>` for `List<T>` or `string[]`).

### 6.6 `get_type_members(typeName, includeInherited = true)`

1. Resolve `typeName` as in 6.5 step 1. The type must be in the library. Otherwise, return
   `{ found: false, suggestions: [brief item] }` with the top 5 `search_library` results of
   kind `Type`.
2. Returns:
    - `type`: full item of the type.
    - `declared`: brief items of members where `ContainingTypeId` is the type's `Id`, ordered
     by kind then name. Each item adds `isStatic`, `isAbstract`, `isVirtual`, `isOverride`.
       inherited member when a more-derived type already has a member with the same key.
    - `inherited` (when `includeInherited`): groups `[{ declaringType, members }]`.
        - Classes and structs: walk `BaseTypes`. Interfaces: walk `Interfaces`.
        - Include only base types that are library types. Constructors are excluded.
        - Member key = `Kind` + `Name` + the parameter part of `Id` (text from `(`). Skip an
    - `externalBaseTypes`: entries of `BaseTypes` and `Interfaces` that are not library types.

### 6.7 `get_source(name)`

1. Resolve `name` as in 6.2.
2. More than one match: return `{ ambiguous: true, totalMatches, candidates: [brief item] (max 20), hint }`,
   where the hint says to pass the `id` of one candidate as `name`.
3. One match: read `FilePath`, lines `StartLine`–`EndLine` (see 5.4; the span includes
   attributes and the doc comment).
4. More than 400 lines: return the first 400 lines, `truncated: true` and `totalLines`.
5. Partial types: use the first declaration. Add `otherFiles` from `OtherFilePaths`.
6. Returns `{ id, filePath, startLine, endLine, truncated, totalLines?, otherFiles?, source }`.
7. File missing or unreadable: return `{ error }`.

### 6.8 Server instructions

Set `McpServerOptions.ServerInstructions` to tell agents: the server describes the Merlin
base library (`Labman.Merlin`); search it before you write reusable code; use
`find_extension_methods` for types that you already have; use `get_type_members` before you
derive from a Merlin base class.

## 7. Error handling

| Situation | Behavior |
|---|---|
| Config invalid (4.2 step 1) | Exit code 1, one line on stderr. |
| Workspace diagnostics | Log as warnings. Continue. |
| Load exception, or zero symbols extracted | `GetIndexAsync` faults. Every tool returns `{ error: "Index unavailable: <reason>" }`. The server keeps running. |
| Index not ready after 120 s | Tool returns `{ error: "Index is still building. Retry shortly." }`. A build that itself failed with a `TimeoutException` is reported as "Index unavailable". |
| Unknown symbol, type or namespace | Empty result with a `hint`. No exception. |
| Unexpected exception in a tool | Log it. Return `{ error }`. |

All logging goes to stderr (`LogToStandardErrorThreshold = Trace`). stdout carries only the
MCP protocol.

## 8. Project layout

```
MerlinMCPServer\
  docs\superpowers\specs\2026-11-26-merlin-mcp-server-design.md
  README.md                                  (publish + client configuration)
  Merlin.MCP\
    Merlin.MCP.slnx                          (add ..\Merlin.MCP.Tests\Merlin.MCP.Tests.csproj)
    Merlin.MCP.csproj
    Program.cs
    Configuration\ConfigValidator.cs
    DataModels\LibrarySymbol.cs
    Indexing\SolutionLoader.cs, SymbolExtractor.cs, DocumentationText.cs, TypeNames.cs,
             SearchScorer.cs, LibraryIndex.cs, IndexProvider.cs
    Tools\LibraryTools.cs, SymbolViews.cs, SourceReader.cs
  Merlin.MCP.Tests\                          (sibling folder: SDK globbing must not compile it into Merlin.MCP)
    Merlin.MCP.Tests.csproj                  (xUnit; <Compile Remove="Fixtures\**" />)
    TestCompilation.cs, TestSymbols.cs       (test helpers)
    DocumentationTextTests.cs, TypeNamesTests.cs, SymbolExtractorTests.cs, SearchScorerTests.cs,
    LibraryIndexTests.cs, IndexProviderTests.cs, LibraryToolsTests.cs,
    SolutionLoaderTests.cs, ConfigValidatorTests.cs, StdioEndToEndTests.cs
    Fixtures\SampleLibrary.slnx
    Fixtures\SampleLibrary\SampleLibrary.csproj, Batching.cs
```

The README documents:

- Publish: `dotnet publish Merlin.MCP\Merlin.MCP.csproj -c Release -o <folder>`
  (framework-dependent, not single-file, because `MSBuildWorkspace` needs its BuildHost
  folders next to the DLL).
- Client configuration examples for Copilot CLI / Copilot app (`~/.copilot/mcp-config.json`),
  VS Code (`.vscode/mcp.json`) and Visual Studio (`.mcp.json`). Each example sets
  `BASE_LIBRARY_SOLUTION`.

## 9. Testing and acceptance

### 9.1 Spike (done during planning)

A throwaway `net10.0` console loaded `Labman.Merlin64.csproj` with `MSBuildWorkspace` 5.12.0,
**without** `MSBuildLocator`. Results:

- Load time 20.8 s. 0 workspace diagnostics. 1040 documents (223 are XAML-generated `.g.cs`).
- `CompilationOptions.Platform` = `X64`. `DocumentationMode` was already `Parse`. LangVersion 7.3.
- Compilation ready at about 24 s with 8 errors (missing `Microsoft.WindowsAPICodePack`
  types). These do not affect symbol extraction.
- 1834 public types, 1651 of them with doc comments. Approximately 187 MB memory.
- `Labman.sln` lists Merlin32 (`X86`) first and Merlin64 (`X64`) second. The duplicate rule
  (4.2 step 4.1) keeps Merlin64.
- The package ships `BuildHost-net472` and `BuildHost-netcore` as content files. Publish must
  be framework-dependent and not single-file.

**Result:** approach A works. `MSBuildLocator` is removed.

### 9.2 Automated tests (`dotnet test` on the `.slnx`)

- `SymbolExtractorTests` (in-memory `CSharpCompilation`, `DocumentationMode.Parse`):
  inclusion rules 5.1 (public, protected, sealed exclusion, accessors, generated code),
  doc text 5.3, obsolete, extension receiver key, generic receiver, base types and interfaces.
- `LibraryIndexTests`: PascalCase query split, scoring and ordering, `kind` filter, `get_symbol`
  tiers, extension matching through base types and interfaces, keyword mapping,
  inherited-member override skip, ambiguity.
- `LibraryToolsTests`: JSON shapes, `limit` clamping, hints, the faulted-index error, and the
  not-ready timeout (with a short timeout injected for the test).
- `SolutionLoaderTests`: load `Fixtures\SampleLibrary\SampleLibrary.csproj` and verify that a
  documented public method has its summary (proves the forced `DocumentationMode`).

### 9.3 Acceptance against Merlin

With `BASE_LIBRARY_SOLUTION` set to `Labman.Merlin64.csproj`:

1. The index builds in less than 2 minutes on the development machine.
2. `search_library` returns at least one result for each of `process`, `settings`,
   `parameter`, `position`, `telemetry`.
3. `get_type_members("BaseClass")` returns members.
4. `get_source("BaseClass")` returns source text.
5. A configured MCP client (Copilot CLI) lists all 7 tools and can call `search_library`.

## 10. Risks

| Risk | Mitigation |
|---|---|
| The legacy WPF project does not load correctly from .NET 10 | Spike first (9.1). Fallback approaches B or C, decided with the user. |
| XAML-generated code is missing (`InitializeComponent`, named elements) | Not part of the public API that we index. Compilation errors from it are logged and do not stop the build. |
| Memory use during the load | Dispose the workspace after extraction. Keep only records. |
| Agents call tools before the index is ready | Tools wait up to 120 s, then return a retry message. |
