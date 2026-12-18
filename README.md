# Grail.MCP

A local MCP server for discovering C# APIs, project guidance and hardware manuals.
Grail publishes code and Markdown together so a client can follow links using one
consistent revision. The server indexes only the solution and documentation folders
you configure.

## Tools

| Tool | Use it to |
|---|---|
| `search_library(query?, kind?, …)` | Find C# symbols by default. Use `Documentation`, `General` or `Hardware` for Markdown. |
| `get_symbol(name)` | Inspect a declaration, its relationships and linked documentation. |
| `read_context(id, section?, part?)` | Read a document or section, including links to visible C# symbols. |
| `get_index_status()` | Check revision, refresh progress, project and document coverage, diagnostics and the last failure. |
| `find_usages(symbol, kind?)` | Find reference locations, including reads, writes, method references and DI registrations. |
| `find_callers(symbol)` | Group direct calls and construction sites by caller, with invocation counts. |
| `find_implementations(symbol)` | Find implementing types or members, derived types and overrides. |
| `list_namespaces()` | List the namespaces and their number of visible types in the `namespaces` array. |
| `get_namespace(namespaceName, offset?, limit?)` | List the visible types in one namespace. |
| `find_extension_methods(typeName)` | Find the extension methods that you can call on a type. For an indexed library type, this includes extensions of its base types and interfaces. For other types, the result lists `receiverTypes`, so you can check their base types and interfaces yourself. |
| `get_type_members(typeName, includeInherited?)` | List the members of a type, including members inherited from indexed library base types. |
| `get_source(name)` | Get the C# source of a declaration, including its doc comment (maximum 400 lines). |

By default, C# discovery shows the public API. See [C# discovery](#c-discovery) for visibility and search options.

## Project guidance and hardware manuals

Set the **Notes folders** field in the dashboard or use the installer with
`-NotesPath 'docs;D:\Engineering\Hardware'`. Relative folders start at the configured
solution or project directory. Restart the server after changing folders. The same
external hardware library can be shared across solutions. Leave the setting empty
to disable documentation indexing.

Copy a [general note](docs/templates/general.md) or [hardware manual](docs/templates/hardware.md)
into a configured folder and replace the example values. Use UTF-8 Markdown with a
leading YAML block. Only files with `grail: true` are indexed. Removing that flag
withdraws the document from the next revision.

| Field | General | Hardware |
| --- | --- | --- |
| `grail` | Required, `true` | Required, `true` |
| `kind` | Required, `General` | Required, `Hardware` |
| `title` | Required | Required |
| `description` | Optional text | Optional text |
| `aliases`, `tags`, `projects`, `symbols` | Optional lists | Optional lists |
| `manufacturer` | — | Required text |
| `models` | — | Required list with at least one model |
| `category`, `documentRevision`, `source` | — | Optional text |
| `protocols`, `firmware` | — | Optional lists |

Quote version strings and identifiers to preserve punctuation and leading zeros.
The optional `source` is a citation only. Grail never opens a referenced PDF or URL.
Keep commands, register tables and error codes in the Markdown itself.

### Find and read a manual

1. Call `search_library(kind="Hardware", query="E-104", model="MX-200")`.
2. Pass the returned `id`, `section` and `index.revision` to
   `read_context(id="ExampleAutomation/MX-200", section="error-codes", expectedRevision="…")`.
   Omit `section` for the entire Markdown body. Sections run from one heading to
   the next heading. The breadcrumb identifies the parent headings.
3. Pass the complete `next` object as the arguments for each subsequent call.
   Each part contains up to 8 KiB of UTF-8 Markdown. For `revision_mismatch`,
   repeat the search and start reading from the new revision.

Use `kind="General"` for guidance or `kind="Documentation"` to search both.
Use `project` to match a project tag. Hardware filters are `manufacturer`, `model`,
`category`, `protocol` and `firmware`. Filters require complete case-insensitive
values. A firmware version is a documented value, with no inferred compatibility.
Without a query, supply at least one filter to get one result per matching document.
Text searches return matching sections. Use `limit`, `offset` and `nextOffset` to page.

### Connect documentation to code

Put exact compiler IDs such as `T:WarehouseControl.Devices.BarcodeScanner` in the
`symbols` list. Copy the complete project-qualified `id` from `get_symbol` when
multiple assemblies contain the same documentation ID. Quote IDs containing commas
in inline YAML lists. A type link appears on its members too. `get_symbol` returns
`documentationLinks`. Use `read_context` to follow links back to code, optionally
setting `scope`, `project` and `includeTests` to filter the visible symbols.

### Refresh and troubleshooting

Document IDs are relative paths with forward slashes and no `.md` extension.
Overlapping folders use the outermost root. If two files have the same ID, rename
one so both can be indexed. Hidden, linked, `bin` and `obj` entries are excluded.

Markdown changes refresh automatically without rebuilding C#. The server publishes
the content, search results and code links together. Check `get_index_status()`
or the dashboard for document, section, link and warning counts. Press **W** on
the dashboard to inspect invalid documents, conflicting IDs and unresolved links. Correcting a
file triggers another refresh. A broken symbol link leaves its document readable.
An invalid document is excluded until corrected.

## Requirements

- .NET 10 SDK to build. ASP.NET Core Runtime 10 to run the published server.
- The SDKs and targeting packs required by the indexed project, with NuGet packages restored.

## Build and test

```powershell
dotnet test Grail.MCP\Grail.MCP.slnx
```

## Publish

On Windows, open the repository's **`build`** folder and double-click **Grail Dashboard**
or **Grail MCP Server**. The dashboard can start the server directly with **X**.
The server runs in the background. Both shortcuts point to the Release executables in
`publish\Grail.MCP.Dashboard` and `publish\Grail.MCP`. Keep each executable together
with its dependencies.

To refresh both apps and their shortcuts, close the dashboard and run
`./scripts/Publish-Grail.ps1` from PowerShell with the server stopped. If this checkout's
installed server is running, use `./scripts/Publish-Grail.ps1 -Restart` in PowerShell
7.6 or later to drain requests, switch builds and verify the restart. Previous binaries
are kept under `artifacts`. Publishing preserves the existing settings and task registration.

To publish only the server, run the following command.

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
| `BASE_LIBRARY_NOTES` | Optional. Semicolon-separated folders for general notes and hardware manuals. |

When the value is a solution, the server keeps one project per assembly name: `x64` first,
then `AnyCPU`, then other platforms.

### C# discovery

Start with `search_library(query="atomic file replacement", kind="Method", mode="intent")`.
The local search index ranks terms from names, signatures, documentation, identifiers,
bound calls, recognised behaviours and caller names. The default `mode="auto"` combines
name and intent matches. Use `mode="identifier"` for names without behavioural expansion.
Use `explain=false` to omit match details. A suggestion is a weak match. Inspect source
before reusing it.

Discovery accepts `scope="public"` (default), `"internal"` (also assembly-visible
declarations) or `"all"` (also private helpers). Containing types restrict their
members' visibility. Set `includeTests=false` to exclude test projects, or `project`
to a project or assembly name. Test classification uses the build flag when available
and otherwise checks for known test framework references.

Use the returned project-qualified `id` to select one overload or distinguish projects
with identical documentation IDs. Keep the scope and pass `index.revision` as
`expectedRevision` to subsequent tools. For example, to trace configuration validation,
call `find_callers(symbol="ConfigValidator.Validate", scope="all", includeTests=false)`.
On ambiguity, retry with one candidate's `id`. Relationship filters for project and tests
apply to returned locations so you can find callers in a different project.

Search and relationship pages use `limit` (1–50) and zero-based `offset`. Continue with
`nextOffset` when present. Relationship rows include a source excerpt and one-based
line and column. Calls are bound statically. For an interface, inspect callers of the
contract as well as its implementations. Constructor injection and DI registrations
are marked `Inferred`. Dynamic dispatch, reflection and runtime wiring can leave gaps.
Check `get_index_status()` for unresolved calls and coverage counts.

### Automatic C# index refresh

The server indexes the configured library after HTTP startup. Saving a C# file refreshes
the affected projects and their dependants. Changes to project membership, build settings
or Git branches cause a full reload. The watcher batches saves for 500 ms, up to three
seconds per batch. A fingerprint scan every minute catches missed changes.

Each discovery result includes `index.revision`, `index.indexedAt` and `index.hasWarnings`.
Source comes from the same immutable Roslyn text as the declaration. Pass the returned
revision as `expectedRevision` on related calls. On `revision_mismatch`, repeat discovery.
Revisions identify snapshots within a server lifetime, including uncommitted edits.

After Grail observes a change, new discovery calls wait up to 120 seconds for a current
snapshot. `get_index_status` responds immediately, even during startup or a failed reload.
A failed build returns `index_unavailable`. Retries run after 2, 5, 15 and then every 60
seconds, or sooner on a new change. A timeout returns `index_timeout`. Check the dashboard
or status tool for details. Declaration errors can leave gaps in a usable snapshot.
Changing the configured library path still requires restarting the server.

All local hosts connect to `http://127.0.0.1:48765/mcp` and share one index.
The Windows task runs `Grail.MCP.exe` in the background and retries after a
failure. A second launch exits immediately. Closing a client or the dashboard
leaves the server running. Use **Restart** in the dashboard to load saved settings.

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

## Local control panel

Open the dashboard from the repository root. On Windows it opens even when the
server is stopped. The request totals and timings include all connected clients.

```powershell
dotnet run --project Grail.MCP.Dashboard -c Release
```

| Key | Action |
|---|---|
| **S** | Start the installed Grail.MCP Windows task and attach when the server is listening. |
| **X** | Start the published `Grail.MCP.exe` directly under your Windows account and attach. |
| **W** | View warnings and errors for the most recently published index. |
| **T** | Stop admitting requests, finish active responses, and return to the stopped panel. |
| **R** | Restart using the method this dashboard used to start the running server. When attaching to a server started elsewhere, choose the executable or the task before shutdown. |
| **E** | Edit the project or solution and optional notes folders. |
| **Q** | Close the dashboard. The server continues running. |

In a repository checkout, **X** runs `publish\Grail.MCP\Grail.MCP.exe` with the
repository root as its working directory. For a standalone installation, keep
the published `Grail.MCP.Dashboard` and `Grail.MCP` folders side by side.
Direct starts work without registering a scheduled task. **Save and restart now**
uses the same launch method as **R**.

The server accepts control commands through a local named pipe restricted to its
Windows account. This also works for a manually launched server. While stopped,
you can save settings for the next start. While running, choose **Save for next
start** or **Save and restart now**.

### Settings

Press **E**, then use **Up/Down** to select the project or the notes folders.
Press **B** to browse for a `.csproj`, `.sln` or `.slnx` file, or to add a notes
folder. Repeat **B** to add more folders. **Del** clears the notes list.

Press **Enter** on a path to type or paste a replacement. Separate multiple
notes folders with semicolons. Relative folders resolve from the project or
solution directory. **Enter** applies the edit to the draft and **Esc** undoes
the current edit. From the menu, **S** saves for the next start and **Esc**
discards the draft. To restart immediately, select **Save and restart now**
and press **Enter**.

### Dashboard readings

The dashboard groups readings into **Index**, **C# library**, **Documentation**,
**Requests** and **Server**. The warning count in Index includes the documentation warnings.

### Warning viewer

Press **W** while connected to see the first page and its selected issue.
Use **Up/Down** to select an issue, **PgUp/PgDn** or **Left/Right** to change
pages, and **Home/End** to jump to the first or last issue. The detail
panel shows the file, location and diagnostic code when available, the reason and
a suggested fix. **R** refreshes the list inside the viewer. **Esc** returns to
the dashboard. If the index changes while paging, the list returns to the first
page of the new revision.

To print the list without opening the interactive dashboard, run
`./publish/Grail.MCP.Dashboard/Grail.MCP.Dashboard.exe --warnings`.
Warning details travel on the local control pipe only. During a failed refresh,
the viewer shows the last failure alongside the last published diagnostics.

While connected, the live dashboard shows a spinning gold Grail with three
rubies. The falling lights run continuously, even when the index is idle.
Check **Index state** for actual indexing activity. Narrow terminals use a
compact design or hide the animation when space runs out.

Metrics refresh once per second. The dashboard shows server uptime, completed
requests, average request duration, CPU use, working-set memory, and thread count.
The updated server also reports requests in progress and the longest request.
Request durations include time spent waiting for the library index. The mean
includes completed requests with errors. A dash means no request has finished yet.

Use `--pid` for the diagnostics viewer on Windows or Linux and `--once` for a
single reading. Redirected output also produces one reading.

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
