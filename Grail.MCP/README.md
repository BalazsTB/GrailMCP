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

- .NET 10 SDK to build. .NET 10 runtime to run.
- The SDKs and targeting packs required by the indexed project, with NuGet packages restored.

## Build and test

```powershell
dotnet test Grail.MCP\Grail.MCP.slnx
```

## Publish

```powershell
dotnet publish Grail.MCP\Grail.MCP.csproj -c Release -o C:\Tools\Grail.MCP
```

Do not publish as a single file or self-contained. Roslyn starts MSBuild from the
`BuildHost-net472` and `BuildHost-netcore` folders next to `Grail.MCP.dll`.
The Visual Studio folder profile publishes to `publish\Grail.MCP` in this checkout.

## Configuration

The server reads one environment variable:

| Variable | Value |
|---|---|
| `BASE_LIBRARY_SOLUTION` | The path of a `.csproj`, `.sln` or `.slnx` file. Choose a project or solution that builds with MSBuild. |

When the value is a solution, the server keeps one project per assembly name: `x64` first,
then `AnyCPU`, then other platforms.

The server builds the index in the background when it starts. Indexing time depends on the project. Tools wait up to 120 seconds for the index. To see source changes, restart the
server.

The Windows examples launch `Grail.MCP.exe` directly so Task Manager shows
`Grail.MCP`. To update an existing host entry, set `command` to the published
executable and remove the DLL path from `args`. For a portable DLL launch,
use `dotnet` with the path to `Grail.MCP.dll` as its first argument.

### Copilot CLI and the Copilot app

Add the server to `~/.copilot/mcp-config.json`:

```json
{
  "mcpServers": {
    "Grail.MCP": {
      "type": "local",
      "command": "C:\\Tools\\Grail.MCP\\Grail.MCP.exe",
      "args": [],
      "env": {
        "BASE_LIBRARY_SOLUTION": "C:\\path\\to\\YourLibrary.csproj"
      },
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
    "Grail.MCP": {
      "type": "stdio",
      "command": "C:\\Tools\\Grail.MCP\\Grail.MCP.exe",
      "args": [],
      "env": {
        "BASE_LIBRARY_SOLUTION": "C:\\path\\to\\YourLibrary.csproj"
      }
    }
  }
}
```

### Visual Studio

Add the same `servers` block as for VS Code to `.mcp.json` in the solution folder, or to
`%USERPROFILE%\.mcp.json` for all solutions.

## Performance dashboard

Start the server from your MCP host, then open the dashboard in a separate terminal
from the repository root.

```powershell
dotnet run --project Grail.MCP.Dashboard -c Release
```

An ASCII grail spins while the live dashboard is connected. Metrics refresh once
per second. The dashboard shows server uptime, completed
requests, average request duration, CPU use, working-set memory, and thread count.
The updated server also reports requests in progress and the longest request.
Request durations include time spent waiting for the library index. The mean
includes completed requests with errors. A dash means no request has finished yet.

On Windows and Linux the dashboard also discovers servers launched through
`dotnet Grail.MCP.dll` or `dotnet Library.MCP.dll`. If several servers are
running, select one with `--pid`. Use `--once` for a single reading.

```powershell
dotnet run --project Grail.MCP.Dashboard -c Release -- --pid 1234 --once
```

Run the dashboard as the same user as the server, with .NET diagnostics enabled.
The updated server counts requests from startup. Older builds expose timings
from the point the dashboard attaches, shown as **since attach**. Ctrl+C closes
the dashboard and leaves the server running.

To publish the standalone viewer, run `dotnet publish Grail.MCP.Dashboard -c Release -o publish/Grail.MCP.Dashboard`.

## Troubleshooting

All logs go to stderr. Your MCP client shows them in its server log.

| Symptom | Cause |
|---|---|
| The server exits with code 1 and a `BASE_LIBRARY_SOLUTION` message. | The variable is not set, the file does not exist, or the extension is not `.csproj`, `.sln` or `.slnx`. |
| Tools return `Index unavailable: ...`. | MSBuild could not load the project. Read the log. Make sure that the project builds in Visual Studio. |
| Tools return `Index is still building. Retry shortly.` | The index was not ready after 120 seconds. Call the tool again. |
