# Grail.MCP

<<<<<<< Updated upstream
A local MCP server for a configurable C# library. It reads the library source
with Roslyn and gives coding agents tools to find existing functionality before they write
new code.

The `Grail.MCP/DataModels`, `Indexing` and `Tools` folders group code by
responsibility, with C#-specific code in their `CSharp` subfolders.
`Grail.MCP/DataModels/Xaml` is reserved for XAML data models and
`Grail.MCP/Indexing/Xaml` for XAML indexing.
=======
A local MCP server for finding reusable C# APIs, WPF views and resources, and
Markdown guidance for a configured library. It builds the index at startup.

The `Grail.MCP/DataModels`, `Indexing` and `Tools` folders group code by
responsibility. The `CSharp`, `Xaml` and `Context` subfolders hold C# code, WPF markup
and Markdown note support respectively.
>>>>>>> Stashed changes

## Tools

| Tool | Use it to |
|---|---|
<<<<<<< Updated upstream
| `search_library(query, kind?, limit?)` | Find symbols by functionality or name. |
| `get_symbol(name)` | Get the signature, documentation, modifiers, base types and source location of a symbol. |
=======
| `search_library(query, kind?, limit?, project?)` | Discover an API or XAML resource, or pass `kind="Context"` to search sections of project notes. A type hit can identify a matching member. XAML resource hits include merge URIs. |
| `read_context(id, section?, part?)` | Read a project note or one section. Follow the returned `next` arguments for subsequent pages. Available when note roots are configured. |
| `get_symbol(name?, targetType?, names?, detail?)` | Look up one known symbol or compare up to 20 in order. Compact details include summaries, enum values, namespace declarations and dependency-property evidence. Use `detail="full"` for raw XML and inheritance details. |
| `find_usages(symbol, language?, limit?)` | Find verified C# calls to a method or extension, or XAML and C# uses of a type or property. Each result includes its project, file, line and snippet. |
>>>>>>> Stashed changes
| `list_namespaces()` | List the namespaces and their number of public types. |
| `get_namespace(namespaceName, offset?, limit?)` | List the public types in one namespace. |
| `find_extension_methods(typeName)` | Find the extension methods that you can call on a type. For an indexed library type, this includes extensions of its base types and interfaces. For other types, the result lists `receiverTypes`, so you can check their base types and interfaces yourself. |
| `get_type_members(typeName, includeInherited?)` | List the members of a type, including members inherited from indexed library base types. |
| `get_source(name)` | Get the C# source of a declaration, including its doc comment (maximum 400 lines). |

The server indexes public types and their public, protected and protected internal members.

<<<<<<< Updated upstream
=======
For a known symbol or receiver, go directly to the matching tool. Use `get_symbol(names=["Gauge.Value","Gauge.Caption"])` for independent lookups. Each batch item has its input name and an individual result. Resource and symbol IDs resolve directly. General searches group constructors with their types. Use `kind="Constructor"` for overloads.

For source navigation, pass `name="Gauge", member="IsValueAllowed"` to open a specific declaration. An outline identifies overloads, declaration parts and one-based inclusive line ranges. Use `mode="text"` and optionally `range={"startLine":10,"endLine":25}` within a selected part. Pass the returned `next` object as the arguments to `get_source` for the following page.

### Looking up a control or property

If the control name is unknown, search once by functionality. `get_xaml_example(type="XNumericUpDown", properties=["Text","DecimalPlaces","EndContent"])` returns one original opening tag and identifies any requested attributes it lacks. The primary binding property comes from declared metadata or the uniquely most frequent writable binding target seen in at least two files on that exact control.

Use `get_type_members(typeName="XNumericUpDown", names=["Text","MinValue","MaxValue","CanBeEmpty","DecimalPlaces","EndContent"], xamlSettableOnly=true)` for defaults, enum choices and effective binding flags together. Public writable CLR properties and verified attached setters qualify. Use `includeXamlMetadata=true` to include the same facts while also inspecting read-only members. Related enum choices appear once per page.

Pass a control name to `get_symbol` to get `clrNamespace`, `assemblyName`, and a paste-ready
`xmlns` declaration. For example, `XNumericUpDown` in Merlin returns
`xmlns:cc="clr-namespace:Labman.UserInterface.CustomControls;assembly=Labman.Merlin"`.
Both `XNumericUpDown.NumberCategory` and `XNumericUpDown+NumberCategory` return the
same enum members and their numeric values in declaration order. Exact symbol IDs also work.

Use `find_usages("XNumericUpDown.ValidationCounter", language="xaml")` to see examples with
file paths, one-based line numbers, and source excerpts. Set `language="cs"` for C# or
omit it for both. The default limit is 5, the maximum is 20, and `totalMatches` counts
all verified hits for the selected language. C# references use Roslyn symbol binding.
For a service discovered with `kind="Type"`, pass the method's `matchedMember.id` directly
to `find_usages`. Both extension-call spellings resolve to the same method. Overloaded
names return candidate IDs. A resolved method with zero explicit calls returns an empty
`results` array. An unresolved name returns `found: false` with suggestions.
Use the attached property name (`Owner.Property`) for property usage across both
languages and the accessor name (`Owner.SetProperty`) for explicit C# calls to that setter.
XAML usage search reads evaluated WPF `Page`, `Resource`, `ApplicationDefinition`, and
`.xaml` `Content` items, including linked files.
XAML examples include control elements, property assignments, attached properties,
style setters, and explicit type references. A binding assignment counts as a use of
its target property. Source paths require a resolvable source, such as `ElementName` or
`RelativeSource Self`. An ordinary `{Binding Value}` with an unknown data context
supplies no evidence about which `Value` property it reads.

Use `get_type_members("XNumericUpDown", kind="Property", nameContains="Validation")` to
inspect a short list. Filters ignore case. Pass `declaredOnly=true` or `includeInherited=false`
to restrict it to the named type. Use `nextOffset` for the next page of the filtered
`total`, and `compact=false` for member IDs, modifiers, and the full type header.
The maximum page size is 100.

For a dependency property, pass `Type.Property` or its backing field ID to `get_symbol`.
Attached names such as `ButtonAssist.IsBusy` also work. Qualified names use the named
control as the target. Pass `targetType` to inspect an override when starting from a field
ID. The `dependencyProperty` result includes the registered value type, known default,
two-way flag, callback evidence, and registration or override locations. For example,
`XNumericUpDown.ValidationCounter` inherits an `Int32` default of `0` and two-way binding
from `XTextBox`. An explicit null default has `defaultValueKnown=true`. A computed default
has `defaultValueKnown=false` and its source expression when available. A null
`bindsTwoWayByDefault` means the indexed source could not establish the flag.
When a control overrides a framework property, its qualified name also exposes the
library’s override expression and location, even when the original registration is external.

### Reusing WPF resources

The index reads the selected projects’ evaluated WPF `Page` and `.xaml` `Resource` items.
Searchable kinds include `View`, `ResourceDictionary`, `Resource`, `Style`, `ControlTemplate`
and `DataTemplate`. Standalone dictionaries expose their direct entries. An explicit `x:Key`
identifies a resource. Implicit styles use `TargetType` and implicit data templates use `DataType`.
View-local resources, nested controls and attached-property assignments are visible in the enclosing markup.

For example, the test library defines `AccentButton` in both `Themes/Light.xaml` and
`Themes/Dark.xaml`. Search for `AccentButton` with kind `Style` and select the result by its
`logicalPath`. Use the search hit’s `mergeUri` in the consuming project’s merged dictionaries.

```xml
<ResourceDictionary.MergedDictionaries>
    <ResourceDictionary Source="/ThemeKit;component/Themes/Dark.xaml"/>
</ResourceDictionary.MergedDictionaries>
```

Apply `Style="{StaticResource AccentButton}"` on the button. Pass the same ID to `get_source`
to retrieve that style’s markup. A bare ambiguous key returns candidates. When a view
and its C# code-behind share a name, the name resolves to C# and the XAML ID resolves to the view.

### Project context notes

Set `BASE_LIBRARY_NOTES` to one or more Markdown folders separated by a semicolon,
for example `docs;C:\Notes\Engineering`. Relative paths start at the directory
containing `BASE_LIBRARY_SOLUTION`. Files under that directory can use ordinary
Markdown. Each note outside it must opt in with `grail: true` in YAML front matter.
The scanner skips dot-prefixed subdirectories. Each note ID is its path relative
to the notes folder, with `/` separators and the `.md` extension removed. If two
files have the same ID, the server logs their paths and skips both.

```markdown
---
grail: true
description: When the receiving team should append a shipment receipt.
aliases: [goods-in]
projects: [LedgerKit]
symbols:
  - T:LedgerKit.Journal
---
# Receiving shipments

## Recording a receipt
Append the shipment tracking ID before posting stock.
```

For a file named `receiving.md`, search with `search_library("posting stock", kind="Context")`,
then pass its `id` and `section` to `read_context`. Here, the matching section is
`recording-a-receipt`. An optional `project` filter matches note project tags.
Hosts with a resource picker can open the same note at `grail://context/receiving`.
The tool returns up to 8 KiB of JSON per page. Pass the returned `next` arguments
to continue, or start again at part 1 if the note has changed.

Link a note to code with a documentation comment ID or a trailing wildcard such as
`M:LedgerKit.Journal.Append*`. A type link also appears on its members. Up to three
linked notes appear in code lookups. Startup logs identify unknown IDs and patterns
matching zero or more than 200 symbols.

The server builds search text, symbol links and resource listings at startup. Reads
use the current file and check that an external note still opts in. Restart after
adding, renaming or removing files, changing link metadata, or updating text that
should be searchable. Removing a note or its opt-in prevents live reads, but its
startup search snippets and metadata can remain visible until restart.

>>>>>>> Stashed changes
## Requirements

- .NET 10 SDK to build. ASP.NET Core Runtime 10 to run the published server.
- The SDKs and targeting packs required by the indexed project, with NuGet packages restored.

## Build and test

```powershell
dotnet test Grail.MCP\Grail.MCP.slnx
```

## Publish

```powershell
dotnet publish Grail.MCP\Grail.MCP.csproj -c Release
```

Do not publish as a single file or self-contained. Roslyn starts MSBuild from the
`BuildHost-net472` and `BuildHost-netcore` folders next to `Grail.MCP.dll`.
This command and Visual Studio's folder profile both publish to `publish\Grail.MCP` under the repository root.

## Configuration

Run the following from the repository root to save the library path, start Grail,
and register it to start at Windows sign-in under your account.

```powershell
.\scripts\Install-GrailServer.ps1 -SolutionPath 'C:\path\to\YourLibrary.csproj'
```

The installer writes `%LOCALAPPDATA%\Grail.MCP\settings.json`. To carry over
an existing notes location, pass `-NotesPath`. Use `-ExecutablePath` if you
published the server to a different folder. For a standalone launch without
the settings file, set `BASE_LIBRARY_SOLUTION` in the server environment.

| Setting | Value |
|---|---|
| `BASE_LIBRARY_SOLUTION` | The path of a `.csproj`, `.sln` or `.slnx` file. Choose a project or solution that builds with MSBuild. |
<<<<<<< Updated upstream
=======
| `BASE_LIBRARY_NOTES` | Optional. Semicolon-separated folders containing project context notes. Leave empty to disable note indexing. |
| `BASE_LIBRARY_SEARCH` | Optional. The default `fts5` uses an EF Core managed, in-memory SQLite database for the current snapshot. Its trigram index matches the same case-insensitive substrings as `memory`; queries with a 2-character term use substring scoring. Select `memory` to use weighted substring scoring on the same fields. |
>>>>>>> Stashed changes

When the value is a solution, the server keeps one project per assembly name: `x64` first,
then `AnyCPU`, then other platforms.

The server builds the index in the background when it starts. Indexing time depends on the project. Tools wait up to 120 seconds for the index. To see source changes, restart the
server.

All local hosts connect to `http://127.0.0.1:48765/mcp` and share one index.
The Windows task runs `Grail.MCP.exe` in the background and retries after a
failure. A second launch exits immediately. Closing a client or the dashboard
leaves the server running. After editing the settings, stop and start the
`Grail.MCP` task to load the new configuration.

### Copilot CLI and the Copilot app

Add the server to `~/.copilot/mcp-config.json`:

```json
{
  "mcpServers": {
    "Grail MCP": {
      "type": "http",
      "url": "http://127.0.0.1:48765/mcp",
      "tools": ["*"]
    }
  }
}
```

### VS Code

Add the server to `.vscode/mcp.json` in the workspace:

```json
{
  "servers": {
    "Grail MCP": {
      "type": "http",
      "url": "http://127.0.0.1:48765/mcp"
    }
  }
}
```

### Visual Studio

Add the same `servers` block as for VS Code to `.mcp.json` in the solution folder, or to
`%USERPROFILE%\.mcp.json` for all solutions.

### Stdio-only clients

A host that only accepts a command can launch the `mcp-proxy` adapter with
`--transport streamablehttp http://127.0.0.1:48765/mcp` as its arguments.
Install the adapter on that host first. It forwards calls to the running
Grail process. [Adapter installation and usage](https://github.com/sparfenyuk/mcp-proxy)

## Performance dashboard

With the shared server running, open the dashboard from the repository root.
The request totals and timings include all connected clients.

```powershell
dotnet run --project Grail.MCP.Dashboard -c Release
```

An ASCII grail spins while the live dashboard is connected. Metrics refresh once
per second. The dashboard shows server uptime, completed
requests, average request duration, CPU use, working-set memory, and thread count.
The updated server also reports requests in progress and the longest request.
Request durations include time spent waiting for the library index. The mean
includes completed requests with errors. A dash means no request has finished yet.

The dashboard discovers the local server automatically, including a
`dotnet Grail.MCP.dll` launch on Windows or Linux. Use `--pid` to attach
directly by process ID and `--once` for a single reading.

```powershell
dotnet run --project Grail.MCP.Dashboard -c Release -- --pid 1234 --once
```

Run the dashboard as the same user as the server, with .NET diagnostics enabled.
The updated server counts requests from startup. Older builds expose timings
from the point the dashboard attaches, shown as **since attach**. Ctrl+C closes
the dashboard and leaves the server running.

To publish the standalone viewer, run `dotnet publish Grail.MCP.Dashboard -c Release -o publish/Grail.MCP.Dashboard`.

## Troubleshooting

Check the `Grail.MCP` task in Task Scheduler for its status and last result.
To see startup and indexing logs, stop the task and run
`dotnet .\publish\Grail.MCP\Grail.MCP.dll` in a terminal.

| Symptom | Cause |
|---|---|
| The server exits with code 1 and a `BASE_LIBRARY_SOLUTION` message. | Check the project or solution path in the server settings. |
| Startup reports another listener on port 48765. | Run `Get-NetTCPConnection -LocalPort 48765 -State Listen` to identify the process using the port. |
| Tools return `Index unavailable: ...`. | MSBuild could not load the project. Read the log. Make sure that the project builds in Visual Studio. |
| Tools return `Index is still building. Retry shortly.` | The index was not ready after 120 seconds. Call the tool again. |
