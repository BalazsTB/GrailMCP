using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Grail.MCP.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Grail.MCP.Tests;

/// <summary>
/// Exercises the shared server over real loopback connections without occupying the installed server's port.
/// </summary>
[Collection("HTTP server")]
public class HttpEndToEndTests
{
    private static readonly DirectoryInfo Output = new(AppContext.BaseDirectory);
    private static readonly string TestsDirectory = Path.GetFullPath(Path.Combine(Output.FullName, "..", "..", ".."));
    private static readonly string Fixture = Path.Combine(TestsDirectory, "Fixtures", "SampleLibrary", "SampleLibrary.csproj");

    /// <summary>
    /// Concurrent clients, a reconnecting client and the dashboard all see one live server.
    /// </summary>
    [Fact]
    public async Task ClientsShareAnIndexAndDashboardAcrossDisconnects()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        await using var app = LocalServer.Create(Fixture, 0);
        await app.StartAsync(token);
        try
        {
            var endpoint = new Uri(new Uri(app.Urls.Single()), "/mcp");
            await CheckOriginAndHostAsync(endpoint, token);

            await using (var first = await ConnectAsync(endpoint, "2025-11-25", token))
            {
                await using (var second = await ConnectAsync(endpoint, "2026-07-28", token))
                {
                    Assert.Equal("Grail.MCP", first.ServerInfo?.Name);
                    Assert.Equal("Grail.MCP", second.ServerInfo?.Name);
                    await Task.WhenAll(SearchAsync(first, token), SearchAsync(second, token));
                    await Task.WhenAll(CheckRelationshipsAsync(first, token), CheckRelationshipsAsync(second, token));
                }

                var tools = await first.ListToolsAsync(cancellationToken: token);
                Assert.Equal(
                    ["find_callers", "find_extension_methods", "find_implementations", "find_usages", "get_index_status", "get_namespace", "get_source", "get_symbol", "get_type_members", "list_namespaces", "read_context", "search_library"],
                    tools.Select(t => t.Name).Order(StringComparer.Ordinal));
            }

            // Both original clients have exited. The same listener can still accept a fresh client.
            await using var reconnected = await ConnectAsync(endpoint, "2025-11-25", token);
            await SearchAsync(reconnected, token);
            var snapshot = await ReadDashboardAsync(token);
            // Three handshakes, nine tool calls and one tools/list request.
            Assert.Matches(@"Completed requests \(since startup\)\s+13\b", snapshot);
            Assert.Matches(@"Average request duration\s+[\d.,]+ ms", snapshot);
            Assert.Contains("0 in progress", snapshot);
            Assert.Contains("C# LIBRARY", snapshot);
            Assert.Contains("DOCUMENTATION", snapshot);
            Assert.Contains("REQUESTS", snapshot);
            Assert.Contains("SERVER", snapshot);
            Assert.Contains("Index state", snapshot);
            Assert.Contains("Ready", snapshot);
            Assert.DoesNotContain("@@", snapshot);
            await reconnected.ListToolsAsync(cancellationToken: token);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>
    /// Closing one client's response stream cancels its active handler while a second client can keep working.
    /// </summary>
    [Fact]
    public async Task DisconnectCancelsOnlyTheDepartingClientsRequest()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = LocalServer.Create(Fixture, 0);
        var waitingTool = McpServerTool.Create(async (CancellationToken requestToken) =>
        {
            entered.SetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, requestToken);
            }
            catch (OperationCanceledException) when (requestToken.IsCancellationRequested)
            {
                cancelled.TrySetResult();
                throw;
            }
        }, new McpServerToolCreateOptions { Name = "wait_for_disconnect" });
        var transport = app.Services.GetRequiredService<IOptions<HttpServerTransportOptions>>().Value;
        transport.ConfigureSessionOptions = (_, options, _) =>
        {
            options.ToolCollection!.Add(waitingTool);
            return Task.CompletedTask;
        };
        await app.StartAsync(token);
        try
        {
            var endpoint = new Uri(new Uri(app.Urls.Single()), "/mcp");
            await using var survivor = await ConnectAsync(endpoint, "2026-07-28", token);
            await using (var leaving = await ConnectAsync(endpoint, "2026-07-28", token))
            {
                using var disconnect = CancellationTokenSource.CreateLinkedTokenSource(token);
                var request = leaving.CallToolAsync("wait_for_disconnect", cancellationToken: disconnect.Token).AsTask();
                Assert.Same(entered.Task, await Task.WhenAny(entered.Task, request).WaitAsync(token));
                var lookup = SearchAsync(survivor, token);
                disconnect.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await request);
                await cancelled.Task.WaitAsync(token);
                await lookup;
            }
            await SearchAsync(survivor, token);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>
    /// A collision with another listener fails startup before the index starts building.
    /// </summary>
    [Fact]
    public async Task OccupiedPortPreventsIndexStartup()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        await using var app = LocalServer.Create(Fixture, port);
        await Assert.ThrowsAsync<IOException>(() => app.StartAsync());
        Assert.False(app.Lifetime.ApplicationStarted.IsCancellationRequested);
    }

    /// <summary>
    /// Creates an independent client using the specified MCP protocol revision.
    /// </summary>
    private static Task<McpClient> ConnectAsync(Uri endpoint, string version, CancellationToken token) =>
        McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint,
            TransportMode = HttpTransportMode.StreamableHttp,
        }), new McpClientOptions { ProtocolVersion = version }, cancellationToken: token);

    /// <summary>
    /// Requires indexed source results so the check goes beyond transport discovery.
    /// </summary>
    private static async Task SearchAsync(McpClient client, CancellationToken token)
    {
        var result = await client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = "batch" },
            cancellationToken: token);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        using var json = JsonDocument.Parse(text);
        Assert.True(json.RootElement.GetProperty("totalMatches").GetInt32() > 0, text);
    }

    /// <summary>
    /// The standalone sample exposes Batch but has no callers, implementations or other references to it.
    /// </summary>
    private static async Task CheckRelationshipsAsync(McpClient client, CancellationToken token)
    {
        var arguments = new Dictionary<string, object?> { ["symbol"] = "Batch", ["scope"] = "all" };
        foreach (var tool in new[] { "find_callers", "find_usages", "find_implementations" })
        {
            var result = await client.CallToolAsync(tool, arguments, cancellationToken: token);
            Assert.False(result.IsError);
            var response = result.StructuredContent!.Value;
            Assert.Equal("Batch", response.GetProperty("target").GetProperty("name").GetString());
            Assert.Equal(0, response.GetProperty("totalMatches").GetInt32());
            Assert.Empty(response.GetProperty("results").EnumerateArray());
            arguments["expectedRevision"] = response.GetProperty("index").GetProperty("revision").GetString();
        }
    }

    /// <summary>
    /// Rejects foreign origins and hostnames, including a different service on loopback.
    /// </summary>
    private static async Task CheckOriginAndHostAsync(Uri endpoint, CancellationToken token)
    {
        using var http = new HttpClient();
        foreach (var origin in new[] { "https://example.org", "http://localhost:1", "null" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.Add("Origin", origin);
            using var response = await http.SendAsync(request, token);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var foreignHost = new HttpRequestMessage(HttpMethod.Get, endpoint);
        foreignHost.Headers.Host = $"example.org:{endpoint.Port}";
        using var rejected = await http.SendAsync(foreignHost, token);
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);

        using var local = new HttpRequestMessage(HttpMethod.Get, endpoint);
        local.Headers.Add("Origin", endpoint.GetLeftPart(UriPartial.Authority));
        using var accepted = await http.SendAsync(local, token);
        Assert.NotEqual(HttpStatusCode.Forbidden, accepted.StatusCode);
    }

    /// <summary>
    /// Attaches the actual standalone dashboard to the process serving both clients.
    /// </summary>
    private static async Task<string> ReadDashboardAsync(CancellationToken token)
    {
        var name = OperatingSystem.IsWindows() ? "Grail.MCP.Dashboard.exe" : "Grail.MCP.Dashboard";
        var path = Path.Combine(TestsDirectory, "..", "Grail.MCP.Dashboard", "bin", Output.Parent!.Name, Output.Name, name);
        using var dashboard = Process.Start(new ProcessStartInfo(path)
        {
            ArgumentList = { "--pid", Environment.ProcessId.ToString(), "--once" },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        try
        {
            var output = dashboard.StandardOutput.ReadToEndAsync(token);
            var error = dashboard.StandardError.ReadToEndAsync(token);
            await dashboard.WaitForExitAsync(token);
            Assert.True(dashboard.ExitCode == 0, await error);
            return await output;
        }
        finally
        {
            if (!dashboard.HasExited) dashboard.Kill();
        }
    }
}
