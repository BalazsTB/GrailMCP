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
        await using var client = await ConnectAsync(Path.Combine("SampleLibrary", "SampleLibrary.csproj"), timeout.Token);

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

    [Fact]
    public async Task Server_ResolvesReusableWpfMarkupAndKeepsCSharpNamePrecedence()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var client = await ConnectAsync("ThemeKit.slnx", timeout.Token);
        async Task<JsonElement> Call(string tool, Dictionary<string, object?> arguments)
        {
            var result = await client.CallToolAsync(tool, arguments, cancellationToken: timeout.Token);
            using var json = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
            return json.RootElement.Clone();
        }

        var hits = (await Call("search_library", new() { ["query"] = "AccentButton", ["kind"] = "Style" })).GetProperty("results");
        Assert.Equal(2, hits.GetArrayLength());
        var dark = Assert.Single(hits.EnumerateArray(), h => h.GetProperty("logicalPath").GetString() == "Themes/Dark.xaml");
        var byId = new Dictionary<string, object?> { ["name"] = dark.GetProperty("id").GetString() };
        var details = (await Call("get_symbol", byId)).GetProperty("results")[0];
        Assert.Equal("/ThemeKit;component/Themes/Dark.xaml", details.GetProperty("mergeUri").GetString());
        Assert.Equal("DarkButtons.xaml", Path.GetFileName(details.GetProperty("filePath").GetString()));
        var markup = (await Call("get_source", byId)).GetProperty("source").GetString();
        Assert.StartsWith("<Style ", markup);
        Assert.Contains("ui:ButtonAssist.IsBusy", markup);
        Assert.EndsWith("</Style>", markup);

        var templates = await Call("search_library", new() { ["query"] = "Customer", ["kind"] = "DataTemplate" });
        Assert.Equal("local:Customer", Assert.Single(templates.GetProperty("results").EnumerateArray()).GetProperty("dataType").GetString());
        var implicitStyles = await Call("search_library", new() { ["query"] = "TextBox", ["kind"] = "Style" });
        Assert.False(Assert.Single(implicitStyles.GetProperty("results").EnumerateArray()).TryGetProperty("key", out _));
        var local = await Call("get_symbol", new() { ["name"] = "LocalBrush" });
        Assert.Equal(0, local.GetProperty("totalMatches").GetInt32());

        var view = (await Call("search_library", new() { ["query"] = "CustomersView", ["kind"] = "View" })).GetProperty("results")[0];
        var xaml = await Call("get_source", new() { ["name"] = view.GetProperty("id").GetString() });
        Assert.Contains("<Button ui:ButtonAssist.IsBusy=", xaml.GetProperty("source").GetString());
        var code = await Call("get_source", new() { ["name"] = "CustomersView" });
        Assert.Equal("T:ThemeKit.CustomersView", code.GetProperty("id").GetString());
        Assert.Contains("partial class CustomersView", code.GetProperty("source").GetString());
        var attached = await Call("get_source", new() { ["name"] = "F:ThemeKit.Behaviors.ButtonAssist.IsBusyProperty" });
        Assert.Contains("RegisterAttached", attached.GetProperty("source").GetString());
        var otherProject = await Call("get_symbol", new() { ["name"] = "Batch" });
        Assert.Equal("SampleLibrary", otherProject.GetProperty("results")[0].GetProperty("project").GetString());
    }

    private static Task<McpClient> ConnectAsync(string fixturePath, CancellationToken cancellationToken)
    {
        var outputDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var configuration = Path.GetFileName(Path.GetDirectoryName(outputDirectory))!;
        var testsDirectory = Path.GetFullPath(Path.Combine(outputDirectory, "..", "..", ".."));
        var serverDll = Path.GetFullPath(Path.Combine(testsDirectory, "..", "Library.MCP", "bin", configuration, "net10.0", "Library.MCP.dll"));
        var fixture = Path.Combine(testsDirectory, "Fixtures", fixturePath);
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "library-mcp",
            Command = "dotnet",
            Arguments = [serverDll],
            EnvironmentVariables = new Dictionary<string, string?> { ["BASE_LIBRARY_SOLUTION"] = fixture },
        });
        return McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
    }
}
