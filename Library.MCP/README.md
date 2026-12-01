# Library.MCP

A local MCP server for finding reusable C# APIs and WPF views, styles, templates
and resources in a configured library. It builds one in-memory index at startup.

The `Library.MCP/DataModels`, `Indexing` and `Tools` folders group code by
responsibility. Their `CSharp` and `Xaml` subfolders contain language-specific code.

## Tools

| Tool | Use it to |
|---|---|
| `search_library(query, kind?, limit?)` | Find C# symbols or search WPF entries by key, view name, target/data type or dictionary path. |
| `get_symbol(name)` | Get C# declaration details or a WPF entry’s type, key, source location and dictionary merge URI. |
| `list_namespaces()` | List the namespaces and their number of public types. |
| `get_namespace(namespaceName, offset?, limit?)` | List the public types in one namespace. |
| `find_extension_methods(typeName)` | Find the extension methods that you can call on a type. For an indexed library type, this includes extensions of its base types and interfaces. For other types, the result lists `receiverTypes`, so you can check their base types and interfaces yourself. |
| `get_type_members(typeName, includeInherited?)` | List the members of a type, including members inherited from indexed library base types. |
| `get_source(name)` | Get a C# declaration including its doc comment, or the original XAML element (maximum 400 lines). |

The server indexes public types and their public, protected and protected internal members.

### Reusing WPF resources

The index reads the selected projects’ evaluated WPF `Page` and `.xaml` `Resource` items.
Searchable kinds include `View`, `ResourceDictionary`, `Resource`, `Style`, `ControlTemplate`
and `DataTemplate`. Standalone dictionaries expose their direct entries. An explicit `x:Key`
identifies a resource. Implicit styles use `TargetType` and implicit data templates use `DataType`.
View-local resources, nested controls and attached-property assignments are visible in the enclosing markup.

For example, the test library defines `AccentButton` in both `Themes/Light.xaml` and
`Themes/Dark.xaml`. Search for `AccentButton` with kind `Style` and select the result by its
`logicalPath`. Pass its `id`, such as `xaml:ThemeKit/Themes/Dark.xaml#key=AccentButton`,
to `get_symbol`. Use the returned `mergeUri` in the consuming project’s merged dictionaries.

```xml
<ResourceDictionary.MergedDictionaries>
    <ResourceDictionary Source="/ThemeKit;component/Themes/Dark.xaml"/>
</ResourceDictionary.MergedDictionaries>
```

Apply `Style="{StaticResource AccentButton}"` on the button. Pass the same ID to `get_source`
to retrieve that style’s markup. A bare ambiguous key returns candidates. When a view
and its C# code-behind share a name, the name resolves to C# and the XAML ID resolves to the view.

## Requirements

- .NET 10 SDK to build. .NET 10 runtime to run.
- The SDKs and targeting packs required by the indexed project, with NuGet packages restored.
- XAML item discovery uses the project’s .NET SDK and `dotnet msbuild -getItem` (MSBuild 17.8 or later).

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
