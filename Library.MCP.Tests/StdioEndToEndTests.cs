using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Library.MCP.Tests;

public class StdioEndToEndTests
{
    [Fact]
    public async Task Server_ListsToolsAndSearchesTheFixtureLibrary()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));

        // AppContext.BaseDirectory is <root>\Library.MCP.Tests\bin\<Configuration>\net10.0\
        var outputDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var configuration = Path.GetFileName(Path.GetDirectoryName(outputDirectory))!;
        var testsDirectory = Path.GetFullPath(Path.Combine(outputDirectory, "..", "..", ".."));
        var serverDll = Path.GetFullPath(Path.Combine(testsDirectory, "..", "Library.MCP", "bin", configuration, "net10.0", "Library.MCP.dll"));
        var fixture = Path.Combine(testsDirectory, "Fixtures", "SampleLibrary", "SampleLibrary.csproj");

        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "library-mcp",
            Command = "dotnet",
            Arguments = [serverDll],
            EnvironmentVariables = new Dictionary<string, string?> { ["BASE_LIBRARY_SOLUTION"] = fixture },
        });
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.Equal(
            ["find_extension_methods", "get_namespace", "get_source", "get_symbol", "get_type_members", "list_namespaces", "search_library"],
            tools.Select(t => t.Name).Order(StringComparer.Ordinal));

        var result = await client.CallToolAsync(
            "search_library",
            new Dictionary<string, object?> { ["query"] = "batch" },
            cancellationToken: timeout.Token);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        using var json = JsonDocument.Parse(text);
        Assert.True(json.RootElement.GetProperty("totalMatches").GetInt32() > 0, text);
    }
}
