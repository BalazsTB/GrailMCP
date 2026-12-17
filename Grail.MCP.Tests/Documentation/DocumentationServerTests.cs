using System.Text.Json;
using Grail.MCP.Control;
using Grail.MCP.Hosting;
using Grail.MCP.Indexing.Monitoring;
using Grail.MCP.Indexing.Refresh;
using Grail.MCP.Indexing.Snapshots;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Grail.MCP.Tests.Documentation;

/// <summary>
/// Verifies both supported protocol versions and code/document consistency under live edits.
/// </summary>
[Collection("HTTP server")]
public sealed class DocumentationServerTests
{
    /// <summary>
    /// A driver and its external manual can change independently while sharing one revision.
    /// </summary>
    [Fact]
    public async Task DocumentationAndCodeShareOneSnapshot()
    {
        var root = Directory.CreateTempSubdirectory("grail-documentation-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        try
        {
            var src = root.CreateSubdirectory("src");
            var notes = root.CreateSubdirectory("manuals");
            var project = Path.Combine(src.FullName, "Devices.csproj");
            var code = Path.Combine(src.FullName, "Scanner.cs");
            var general = Path.Combine(src.CreateSubdirectory("docs").FullName, "guide.md");
            var manual = Path.Combine(notes.FullName, "device.md");
            File.WriteAllText(project, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                </Project>
                """);
            File.WriteAllText(code, """
                namespace Devices;
                public class Scanner { public void Trigger() {} private void Reset() {} }
                """);
            File.WriteAllText(general, MarkdownTests.Guide);
            File.WriteAllText(manual, MarkdownTests.Manual + "\n" + new string('x', 9000));
            await using var app = LocalServer.Create(project, 0, notesPath: $"docs;{notes.FullName}");
            await app.StartAsync(token);
            try
            {
                var provider = app.Services.GetRequiredService<IIndexSource>();
                var snapshot = await provider.GetSnapshotAsync(token);
                Assert.Equal(1, provider.Status.GeneralDocumentationCount);
                Assert.Equal(1, provider.Status.HardwareManualCount);
                Assert.Equal(6, provider.Status.DocumentationSectionCount);
                Assert.Equal(3, provider.Status.DocumentationLinkCount);
                var uri = new Uri(new Uri(app.Urls.Single()), "/mcp");
                foreach (var version in new[] { "2025-11-25", "2026-07-28" })
                {
                    await using var client = await ConnectAsync(uri, version, token);
                    var search = await CallAsync(client, "search_library", new()
                    {
                        ["kind"] = "Hardware", ["query"] = "E-104", ["manufacturer"] = "Example Automation",
                        ["firmware"] = "01.20", ["model"] = "MX-200"
                    }, token);
                    var hit = Assert.Single(search.GetProperty("results").EnumerateArray());
                    Assert.Equal("device", hit.GetProperty("id").GetString());
                    Assert.Equal("errors", hit.GetProperty("section").GetString());
                    Assert.Equal("manual.pdf", hit.GetProperty("source").GetString());
                    var filtered = await CallAsync(client, "search_library",
                        new() { ["kind"] = "Documentation", ["protocol"] = "TCP" }, token);
                    Assert.Equal(1, filtered.GetProperty("totalMatches").GetInt32());
                    var generalSearch = await CallAsync(client, "search_library",
                        new() { ["kind"] = "General", ["query"] = "goods in", ["project"] = "Warehouse", ["limit"] = 1 }, token);
                    Assert.Equal(1, generalSearch.GetProperty("nextOffset").GetInt32());
                    var read = await CallAsync(client, "read_context", new() { ["id"] = "device", ["section"] = "errors" }, token);
                    Assert.Contains("E-104", read.GetProperty("content").GetString());
                    Assert.Equal("MX-200", read.GetProperty("metadata").GetProperty("models")[0].GetString());
                    Assert.False(read.GetProperty("metadata").TryGetProperty("symbols", out _));
                    Assert.Equal("Trigger", Assert.Single(read.GetProperty("symbols").EnumerateArray()).GetProperty("name").GetString());
                    var next = read.GetProperty("next");
                    Assert.Equal(snapshot.Revision, next.GetProperty("expectedRevision").GetString());
                    var content = read.GetProperty("content").GetString();
                    var page = read;
                    while (page.TryGetProperty("next", out next))
                    {
                        page = await CallAsync(client, "read_context", next.Deserialize<Dictionary<string, object?>>()!, token);
                        content += page.GetProperty("content").GetString();
                    }
                    Assert.Equal((MarkdownTests.Manual + "\n" + new string('x', 9000)).Split("## Errors")[1],
                        content!["## Errors".Length..]);
                    var all = await CallAsync(client, "read_context", new() { ["id"] = "device", ["scope"] = "all" }, token);
                    Assert.Equal(2, all.GetProperty("symbols").GetArrayLength());
                    var other = await CallAsync(client, "read_context", new() { ["id"] = "device", ["project"] = "Other" }, token);
                    Assert.Empty(other.GetProperty("symbols").EnumerateArray());
                    var lookup = await CallAsync(client, "get_symbol", new() { ["name"] = "Scanner.Trigger" }, token);
                    var links = lookup.GetProperty("results")[0].GetProperty("documentationLinks");
                    Assert.Equal(["device", "guide"], links.EnumerateArray().Select(link => link.GetProperty("id").GetString()));
                    await CallAsync(client, "read_context", new() { ["id"] = "../src/Scanner.cs" }, token, true);
                }

                await using var live = await ConnectAsync(uri, "2025-11-25", token);
                var previous = snapshot;
                var reads = Enumerable.Range(0, 8).Select(_ => CallAsync(live, "read_context",
                    new() { ["id"] = "device", ["section"] = "errors" }, token)).ToList();
                File.WriteAllText(manual, MarkdownTests.Manual.Replace("MX-200", "MX-300").Replace("E-104", "E-105"));
                reads.AddRange(Enumerable.Range(0, 8).Select(_ => CallAsync(live, "read_context",
                    new() { ["id"] = "device", ["section"] = "errors" }, token)));
                snapshot = await ChangedAsync(provider, previous, token);
                foreach (var response in await Task.WhenAll(reads))
                {
                    var revision = response.GetProperty("index").GetProperty("revision").GetString();
                    Assert.True(revision == previous.Revision || revision == snapshot.Revision);
                    var old = revision == previous.Revision;
                    Assert.Equal(old ? "MX-200" : "MX-300", response.GetProperty("metadata").GetProperty("models")[0].GetString());
                    Assert.Contains(old ? "E-104" : "E-105", response.GetProperty("content").GetString());
                }
                Assert.Same(previous.Index, snapshot.Index);
                Assert.Contains("E-104", previous.Documentation.Documents["device"].Content);
                Assert.Contains("E-105", snapshot.Documentation.Documents["device"].Content);
                Assert.Empty(snapshot.Documentation.Search.Find("MX-200", new()));
                Assert.Equal("Documentation", provider.Status.RefreshType);
                var stale = await CallAsync(live, "read_context",
                    new() { ["id"] = "device", ["expectedRevision"] = previous.Revision }, token, true);
                Assert.Equal("revision_mismatch", stale.GetProperty("code").GetString());

                File.WriteAllText(code, File.ReadAllText(code).Replace("Trigger", "Start"));
                snapshot = await ChangedAsync(provider, snapshot, token);
                Assert.Equal(1, provider.Status.UnresolvedDocumentationLinkCount);
                Assert.Equal(2, provider.Status.DocumentationLinkCount);
                Assert.DoesNotContain(snapshot.Documentation.Symbols("device"), id => id.Contains("Trigger"));

                File.WriteAllText(manual, "---\ngrail: true\nkind: Hardware\n---");
                snapshot = await ChangedAsync(provider, snapshot, token);
                Assert.Equal(1, provider.Status.DocumentationWarningCount);
                Assert.Single(snapshot.Documentation.Documents);
                Assert.Single(snapshot.Index.ResolveSymbols("Scanner.Start"));
                File.WriteAllText(manual, MarkdownTests.Manual.Replace("Scanner.Trigger", "Scanner.Start"));
                snapshot = await ChangedAsync(provider, snapshot, token);
                Assert.Equal(0, provider.Status.DocumentationWarningCount);
                var renamed = Path.Combine(notes.FullName, "new-manual.md");
                File.Move(manual, renamed);
                snapshot = await ChangedAsync(provider, snapshot, token);
                Assert.DoesNotContain("device", snapshot.Documentation.Documents.Keys);
                Assert.Contains("new-manual", snapshot.Documentation.Documents.Keys);
                File.Delete(renamed);
                snapshot = await ChangedAsync(provider, snapshot, token);
                Assert.Equal(1, provider.Status.DocumentationLinkCount);
                File.WriteAllText(renamed, MarkdownTests.Manual);
                snapshot = await ChangedAsync(provider, snapshot, token);
                Assert.Equal(2, snapshot.Documentation.Documents.Count);

                // Force the periodic scan path without relying on watcher timing.
                app.Services.GetRequiredService<IndexChangeMonitor>().Dispose();
                File.WriteAllText(general, MarkdownTests.Guide.Replace("grail: true", "grail: false"));
                app.Services.GetRequiredService<IndexSnapshotBuilder>().Reconcile(token);
                var reconciled = await ChangedAsync(provider, snapshot, token);
                Assert.Same(snapshot.Index, reconciled.Index);
                Assert.DoesNotContain("guide", reconciled.Documentation.Documents.Keys);
            }
            finally { await app.StopAsync(CancellationToken.None); }
        }
        finally { root.Delete(true); }
    }

    /// <summary>
    /// Waits through duplicate file events until a different publication is ready.
    /// </summary>
    private static async Task<IndexSnapshot> ChangedAsync(IIndexSource provider, IndexSnapshot previous, CancellationToken token)
    {
        while (provider.Status.Revision == previous.Revision && provider.Status.State != IndexState.Failed)
            await Task.Delay(40, token);
        return await provider.GetSnapshotAsync(token);
    }

    /// <summary>
    /// Opens an isolated MCP session.
    /// </summary>
    private static Task<McpClient> ConnectAsync(Uri uri, string version, CancellationToken token) =>
        McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = uri, TransportMode = HttpTransportMode.StreamableHttp
        }), new McpClientOptions { ProtocolVersion = version }, cancellationToken: token);

    /// <summary>
    /// Validates matching text and structured payloads for both successful and failed tool calls.
    /// </summary>
    private static async Task<JsonElement> CallAsync(McpClient client, string tool, Dictionary<string, object?> args,
        CancellationToken token, bool error = false)
    {
        var result = await client.CallToolAsync(tool, args, cancellationToken: token);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.True((result.IsError == true) == error, text);
        var data = result.StructuredContent!.Value;
        using var parsed = JsonDocument.Parse(text);
        Assert.True(JsonElement.DeepEquals(data, parsed.RootElement));
        return data;
    }
}
