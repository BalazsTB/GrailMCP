using System.Text.Json;
using Grail.MCP.Hosting;
using Grail.MCP.Control;
using Grail.MCP.Indexing.Snapshots;
using Grail.MCP.Indexing.Monitoring;
using Grail.MCP.Indexing.Refresh;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Grail.MCP.Tests;

/// <summary>
/// Exercises filesystem refresh against an isolated project through the production HTTP entry point.
/// </summary>
[Collection("HTTP server")]
public sealed class IndexRefreshTests
{
    /// <summary>
    /// Design-time WPF writes must not invalidate the workspace that produced them.
    /// </summary>
    [Fact]
    public void WpfIntermediateWritesDoNotInvalidateStartup()
    {
        var root = Directory.CreateTempSubdirectory("grail-wpf-");
        try
        {
            var manifest = new InputManifest(Path.Combine(root.FullName, "Library.csproj"));
            var source = Path.Combine(root.FullName, "View.xaml.cs");
            File.WriteAllText(source, "public class View {}");
            var before = manifest.Scan(default);
            var output = root.CreateSubdirectory("obj64/x64/Debug");
            var generated = Path.Combine(output.FullName, "View.g.i.cs");
            File.WriteAllText(generated, "partial class View {}");
            Assert.False(manifest.Relevant(generated));
            Assert.False(manifest.DirectoryChanged(output.FullName));
            Assert.True(InputManifest.Matches(before, manifest.Scan(default)));
            Assert.True(manifest.Relevant(source));
        }
        finally { root.Delete(true); }
    }

    /// <summary>
    /// Checks recovery, incremental source, structural changes, revision checks and reconciliation without restarting.
    /// </summary>
    [Fact]
    public async Task LiveProjectRecoversAndPublishesConsistentRevisions()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        var directory = Directory.CreateTempSubdirectory("grail-refresh-");
        try
        {
            var project = Path.Combine(directory.FullName, "Live.csproj");
            var source = Path.Combine(directory.FullName, "Live.cs");
            var extra = Path.Combine(directory.FullName, "Extra.cs");
            var fixture = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "../../../Fixtures/SampleLibrary/SampleLibrary.csproj"));
            File.Copy(fixture, project);
            File.WriteAllText(source, "public class Live { public int Old() => 1; private int Caller() => Old(); }");
            await using var app = LocalServer.Create(project, 0);
            await app.StartAsync(token);
            try
            {
                var uri = new Uri(new Uri(app.Urls.Single()), "/mcp");
                await using var client = await McpClient.CreateAsync(new HttpClientTransport(
                    new HttpClientTransportOptions { Endpoint = uri, TransportMode = HttpTransportMode.StreamableHttp }),
                    cancellationToken: token);
                var first = await InvokeAsync(client, "get_source", "Old", token);
                Assert.Contains("Old()", first.GetProperty("source").GetString());
                var revision = first.GetProperty("index").GetProperty("revision").GetString()!;

                var oldCalls = await client.CallToolAsync("find_callers", new Dictionary<string, object?>
                    { ["symbol"] = "Live.Old", ["scope"] = "all", ["expectedRevision"] = revision }, cancellationToken: token);
                Assert.Equal(1, oldCalls.StructuredContent!.Value.GetProperty("totalMatches").GetInt32());

                File.WriteAllText(source, "\npublic class Live {\n/// <summary>Updated</summary>\npublic int New(int i) => i;\n}");
                var next = await WaitAsync(client, revision, "Ready", token);
                Assert.Equal("Incremental", next.GetProperty("refreshType").GetString());
                var current = await InvokeAsync(client, "get_source", "New", token);
                Assert.Contains("Updated", current.GetProperty("source").GetString());
                Assert.Equal(3, current.GetProperty("startLine").GetInt32());
                Assert.Equal(0, (await InvokeAsync(client, "get_source", "Old", token)).GetProperty("totalMatches").GetInt32());
                var removed = await client.CallToolAsync("find_callers", new Dictionary<string, object?>
                    { ["symbol"] = "Live.Old", ["scope"] = "all" }, cancellationToken: token);
                Assert.Equal(0, removed.StructuredContent!.Value.GetProperty("totalMatches").GetInt32());
                var stale = await client.CallToolAsync("get_source", new Dictionary<string, object?>
                    { ["name"] = "New", ["expectedRevision"] = revision }, cancellationToken: token);
                Assert.True(stale.IsError);
                Assert.Equal("revision_mismatch", stale.StructuredContent!.Value.GetProperty("code").GetString());

                revision = next.GetProperty("revision").GetString()!;
                File.WriteAllText(source, File.ReadAllText(source).Replace("=> i;", "=> i + 1;") +
                    "\ninternal static class Helper { public static void Persist(string a, string b) => System.IO.File.Replace(a,b,null); }");
                next = await WaitAsync(client, revision, "Ready", token);
                Assert.Contains("i + 1", (await InvokeAsync(client, "get_source", "New", token)).GetProperty("source").GetString());
                var intent = new Dictionary<string, object?> { ["query"] = "File.Replace", ["scope"] = "internal", ["kind"] = "Method" };
                var hit = await client.CallToolAsync("search_library", intent, cancellationToken: token);
                Assert.Equal("Persist", hit.StructuredContent!.Value.GetProperty("results")[0].GetProperty("name").GetString());
                revision = next.GetProperty("revision").GetString()!;
                File.WriteAllText(extra, "public class Extra {}");
                next = await WaitAsync(client, revision, "Ready", token);
                Assert.Equal("Full", next.GetProperty("refreshType").GetString());
                Assert.Equal(1, (await InvokeAsync(client, "get_symbol", "Extra", token)).GetProperty("totalMatches").GetInt32());

                revision = next.GetProperty("revision").GetString()!;
                File.WriteAllText(project, "<broken>");
                var failed = await WaitAsync(client, revision, "Failed", token);
                Assert.True(failed.GetProperty("isStale").GetBoolean());
                Assert.Equal(revision, failed.GetProperty("revision").GetString());
                var unavailable = await client.CallToolAsync("list_namespaces", cancellationToken: token);
                Assert.True(unavailable.IsError);

                File.Delete(extra);
                File.WriteAllText(source, "internal class Ghost {}");
                File.Copy(fixture, project, true);
                next = await WaitAsync(client, revision, "Ready", token);
                Assert.Equal(0, next.GetProperty("symbolCount").GetInt32());
                var absent = await client.CallToolAsync("search_library", intent, cancellationToken: token);
                Assert.Equal(0, absent.StructuredContent!.Value.GetProperty("totalMatches").GetInt32());
                Assert.Equal(0, (await InvokeAsync(client, "get_symbol", "Extra", token)).GetProperty("totalMatches").GetInt32());

                // Simulate lost notifications, including a same-length rewrite with a restored timestamp.
                app.Services.GetRequiredService<IndexChangeMonitor>().Dispose();
                var timestamp = File.GetLastWriteTimeUtc(source);
                File.WriteAllText(source, "public class Visible {}");
                File.SetLastWriteTimeUtc(source, timestamp);
                app.Services.GetRequiredService<IndexSnapshotBuilder>().Reconcile(token);
                await WaitAsync(client, next.GetProperty("revision").GetString()!, "Ready", token);
                Assert.Equal(1, (await InvokeAsync(client, "get_symbol", "Visible", token)).GetProperty("totalMatches").GetInt32());
            }
            finally { await app.StopAsync(CancellationToken.None); }
        }
        finally { directory.Delete(true); }
    }

    /// <summary>
    /// A linked input outside the project roots changes the public ancestry of a dependent project.
    /// </summary>
    [Fact]
    public async Task LinkedFileUpdatesDependentProjectsAndProjectReferenceChangesReload()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        var directory = Directory.CreateTempSubdirectory("grail-dependencies-");
        try
        {
            var models = directory.CreateSubdirectory("Models");
            var api = directory.CreateSubdirectory("Api");
            var external = directory.CreateSubdirectory("Shared");
            var solution = Path.Combine(directory.FullName, "Graph.slnx");
            var linked = Path.Combine(external.FullName, "Base.cs");
            var consumer = Path.Combine(api.FullName, "Api.csproj");
            const string start = """
                <Project Sdk="Microsoft.NET.Sdk">
                <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                """;
            File.WriteAllText(solution, """
                <Solution><Project Path="Models/Models.csproj"/><Project Path="Api/Api.csproj"/></Solution>
                """);
            File.WriteAllText(Path.Combine(models.FullName, "Models.csproj"), start + """
                <ItemGroup><Compile Include="../Shared/Base.cs" Link="Base.cs" /></ItemGroup></Project>
                """);
            File.WriteAllText(consumer, start + """
                <ItemGroup><ProjectReference Include="../Models/Models.csproj"/></ItemGroup></Project>
                """);
            File.WriteAllText(Path.Combine(api.FullName, "Api.cs"), "public class Child : Parent {}");
            File.WriteAllText(linked, "public class Parent {}");
            await using var app = LocalServer.Create(solution, 0);
            await app.StartAsync(token);
            try
            {
                var provider = app.Services.GetRequiredService<IIndexSource>();
                var first = await provider.GetSnapshotAsync(token);
                Assert.Equal(2, first.ProjectCount);
                Assert.DoesNotContain("Ancestor", Assert.Single(first.Index.ResolveTypes("Child")).BaseTypes);
                File.WriteAllText(linked, "public class Ancestor {} public class Parent : Ancestor {}");
                var second = await ChangedAsync(provider, first.Revision, token);
                Assert.Equal("Incremental", provider.Status.RefreshType);
                Assert.Contains("Ancestor", Assert.Single(second.Index.ResolveTypes("Child")).BaseTypes);

                File.WriteAllText(consumer, start + "</Project>");
                var third = await ChangedAsync(provider, second.Revision, token);
                Assert.Equal("Full", provider.Status.RefreshType);
                Assert.True(third.ErrorCount > 0);
                Assert.DoesNotContain("Ancestor", Assert.Single(third.Index.ResolveTypes("Child")).BaseTypes);
            }
            finally { await app.StopAsync(CancellationToken.None); }
        }
        finally { directory.Delete(true); }
    }

    /// <summary>
    /// Waits for watcher delivery and the next completed revision.
    /// </summary>
    private static async Task<IndexSnapshot> ChangedAsync(
        IIndexSource provider, string revision, CancellationToken token)
    {
        while (provider.Status.Revision == revision && provider.Status.State == IndexState.Ready)
            await Task.Delay(30, token);
        return await provider.GetSnapshotAsync(token);
    }

    /// <summary>
    /// Waits on observed state transitions instead of assuming a fixed build time.
    /// </summary>
    private static async Task<JsonElement> WaitAsync(McpClient client, string previous, string state, CancellationToken token)
    {
        while (true)
        {
            var status = await InvokeAsync(client, "get_index_status", null, token);
            var current = status.GetProperty("state").GetString();
            if (current == state && (state == "Failed" || status.GetProperty("revision").GetString() != previous))
                return status;
            await Task.Delay(50, token);
        }
    }

    /// <summary>
    /// Verifies that real MCP clients receive usable structured results.
    /// </summary>
    private static async Task<JsonElement> InvokeAsync(McpClient client, string tool, string? name, CancellationToken token)
    {
        var args = name is null ? null : new Dictionary<string, object?> { ["name"] = name };
        var response = await client.CallToolAsync(tool, args, cancellationToken: token);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(response.Content)).Text;
        Assert.False(response.IsError == true, text);
        return response.StructuredContent!.Value;
    }
}
