using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Grail.MCP.Tests;

public class StdioEndToEndTests
{
    private static readonly DirectoryInfo Output = new(AppContext.BaseDirectory);
    private static readonly string TestsDirectory = Path.GetFullPath(Path.Combine(Output.FullName, "..", "..", ".."));
    private static readonly string Fixture = Path.Combine(TestsDirectory, "Fixtures", "SampleLibrary", "SampleLibrary.csproj");

    private static string Executable(string project)
    {
        var filename = OperatingSystem.IsWindows() ? project + ".exe" : project;
        return Path.GetFullPath(Path.Combine(TestsDirectory, "..", project, "bin", Output.Parent!.Name, Output.Name, filename));
    }

    [Fact]
    public async Task Server_ListsToolsAndSearchesTheFixtureLibrary()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));

        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "Grail.MCP",
            Command = Executable("Grail.MCP"),
            EnvironmentVariables = new Dictionary<string, string?> { ["BASE_LIBRARY_SOLUTION"] = Fixture },
        });
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        Assert.Equal("Grail.MCP", client.ServerInfo?.Name);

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
    public async Task Dashboard_CountsCompletedRequestsBeforeAttach_AndLeavesTheServerConnected()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var start = new ProcessStartInfo(Executable("Grail.MCP"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            Environment = { ["BASE_LIBRARY_SOLUTION"] = Fixture },
        };
        using var server = Process.Start(start)!;
        try
        {
            var transport = new StreamClientTransport(server.StandardInput.BaseStream, server.StandardOutput.BaseStream);
            var options = new McpClientOptions { ProtocolVersion = "2025-11-25" };
            await using var client = await McpClient.CreateAsync(transport, options, cancellationToken: timeout.Token);
            await client.ListToolsAsync(cancellationToken: timeout.Token);
            await client.CallToolAsync("list_namespaces", cancellationToken: timeout.Token);

            using var dashboard = Process.Start(new ProcessStartInfo(Executable("Grail.MCP.Dashboard"))
            {
                ArgumentList = { "--pid", server.Id.ToString(), "--once" },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            try
            {
                var output = dashboard.StandardOutput.ReadToEndAsync(timeout.Token);
                var error = dashboard.StandardError.ReadToEndAsync(timeout.Token);
                await dashboard.WaitForExitAsync(timeout.Token);
                Assert.True(dashboard.ExitCode == 0, await error);
                var text = await output;
                // The three requests share the stdio stream with an initialized notification.
                Assert.Matches(@"Completed requests \(since startup\)\s+3\b", text);
                Assert.Matches(@"Average request duration\s+[\d.,]+ ms", text);
                Assert.Matches(@"Requests in progress\s+0\b", text);
                Assert.DoesNotContain("@@", text);
            }
            finally
            {
                if (!dashboard.HasExited) dashboard.Kill();
            }

            await client.ListToolsAsync(cancellationToken: timeout.Token);
        }
        finally
        {
            server.StandardInput.Close();
            if (!server.HasExited && !server.WaitForExit(5000)) server.Kill(entireProcessTree: true);
        }
    }
}
