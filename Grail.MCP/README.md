# Grail.MCP

A local MCP server for a configurable C# library. It reads the library source
with Roslyn and gives coding agents tools to find existing functionality before they write
new code.

The `Grail.MCP/DataModels`, `Indexing` and `Tools` folders group code by
responsibility, with C#-specific code in their `CSharp` subfolders. XAML
indexing is not implemented yet; `Indexing/Xaml` is reserved for it.

## Tools

| Tool | Use it to |
|---|---|
| `search_library(query, kind?, limit?)` | Find symbols by functionality or name. |
| `get_symbol(name)` | Get the signature, documentation, modifiers, base types and source location of a symbol. |
| `list_namespaces()` | List the namespaces and their number of public types. |
| `get_namespace(namespaceName, offset?, limit?)` | List the public types in one namespace. |
| `find_extension_methods(typeName)` | Find the extension methods that you can call on a type. For an indexed library type, this includes extensions of its base types and interfaces. For other types, the result lists `receiverTypes`, so you can check their base types and interfaces yourself. |
| `get_type_members(typeName, includeInherited?)` | List the members of a type, including members inherited from indexed library base types. |
| `get_source(name)` | Get the C# source of a declaration, including its doc comment (maximum 400 lines). |

The server indexes public types and their public, protected and protected internal members.

## Requirements

- .NET 10 SDK to build. ASP.NET Core Runtime 10 to run the published server.
- The SDKs and targeting packs required by the indexed project, with NuGet packages restored.

## Build and test

```powershell
dotnet test Grail.MCP\Grail.MCP.slnx
```

## Publish

```powershell
dotnet publish Grail.MCP\Grail.MCP.csproj -c Release -o publish\Grail.MCP
```

Do not publish as a single file or self-contained. Roslyn starts MSBuild from the
`BuildHost-net472` and `BuildHost-netcore` folders next to `Grail.MCP.dll`.
The Visual Studio folder profile publishes to `publish\Grail.MCP` in this checkout.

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
