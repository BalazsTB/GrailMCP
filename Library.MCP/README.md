# Library.MCP

A local MCP server for a configurable C# library. It reads the library source
with Roslyn and gives coding agents tools to find existing functionality before they write
new code.

The `Library.MCP/DataModels`, `Indexing` and `Tools` folders group code by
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
dotnet test Library.MCP\Library.MCP.slnx
```

## Publish

```powershell
dotnet publish Library.MCP\Library.MCP.csproj -c Release -o C:\Tools\Library.MCP
```

Do not publish as a single file or self-contained. Roslyn starts MSBuild from the
`BuildHost-net472` and `BuildHost-netcore` folders next to `Library.MCP.dll`.

## Configuration

The server reads one environment variable:

| Variable | Value |
|---|---|
| `BASE_LIBRARY_SOLUTION` | The path of a `.csproj`, `.sln` or `.slnx` file. Choose a project or solution that builds with MSBuild. |

When the value is a solution, the server keeps one project per assembly name: `x64` first,
then `AnyCPU`, then other platforms.

The server builds the index in the background when it starts. Indexing time depends on the project. Tools wait up to 120 seconds for the index. To see source changes, restart the
server.

### Copilot CLI and the Copilot app

Add the server to `~/.copilot/mcp-config.json`:

```json
{
  "mcpServers": {
    "library-mcp": {
      "type": "local",
      "command": "dotnet",
      "args": ["C:\\Tools\\Library.MCP\\Library.MCP.dll"],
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
    "library-mcp": {
      "type": "stdio",
      "command": "dotnet",
      "args": ["C:\\Tools\\Library.MCP\\Library.MCP.dll"],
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

## Troubleshooting

All logs go to stderr. Your MCP client shows them in its server log.

| Symptom | Cause |
|---|---|
| The server exits with code 1 and a `BASE_LIBRARY_SOLUTION` message. | The variable is not set, the file does not exist, or the extension is not `.csproj`, `.sln` or `.slnx`. |
| Tools return `Index unavailable: ...`. | MSBuild could not load the project. Read the log. Make sure that the project builds in Visual Studio. |
| Tools return `Index is still building. Retry shortly.` | The index was not ready after 120 seconds. Call the tool again. |
