using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace Library.MCP.Tests;

public partial class StdioEndToEndTests
{
    [Theory]
    [InlineData("memory")]
    [InlineData("fts5")]
    public async Task ContextSearch_ReturnsMatchingSectionsAndOneResourceLinkPerNote(string engine)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var notes = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../Fixtures/ContextNotes"));
        await using var client = await ConnectAsync("Ledger.slnx", timeout.Token, engine, notes);
        async Task<CallToolResult> Search(string query, string? project = null, int limit = 20)
        {
            var arguments = new Dictionary<string, object?> { ["kind"] = "Context", ["query"] = query, ["limit"] = limit };
            if (project is not null) arguments["project"] = project;
            return await client.CallToolAsync("search_library", arguments, cancellationToken: timeout.Token);
        }
        static JsonElement Payload(CallToolResult response)
        {
            var text = Assert.IsType<TextContentBlock>(response.Content[0]).Text;
            return JsonSerializer.Deserialize<JsonElement>(text);
        }

        var byIdentifier = await Search("\"Journal.Append\".", "ledgerkit");
        var hit = Assert.Single(Payload(byIdentifier).GetProperty("results").EnumerateArray());
        Assert.Equal("record-a-receipt", hit.GetProperty("section").GetString());
        Assert.Contains("receiving clerk", hit.GetProperty("snippet").GetString());
        Assert.Contains("T:LedgerKit.Journal", hit.GetProperty("symbols").EnumerateArray().Select(s => s.GetString()));
        var link = Assert.IsType<ResourceLinkBlock>(byIdentifier.Content[1]);
        Assert.Equal(hit.GetProperty("uri").GetString(), link.Uri);
        Assert.Equal("text/markdown", link.MimeType);

        var alias = await Search("goods-in", limit: 2);
        var aliasHits = Payload(alias);
        Assert.Equal(3, aliasHits.GetProperty("totalMatches").GetInt32());
        Assert.Equal(2, aliasHits.GetProperty("results").GetArrayLength());
        Assert.Single(alias.Content.OfType<ResourceLinkBlock>());
        var descriptionOnly = Payload(await Search("procedure"));
        Assert.Equal(1, descriptionOnly.GetProperty("totalMatches").GetInt32());
        Assert.Equal(0, Payload(await Search("goods-in", "LedgerJobs")).GetProperty("totalMatches").GetInt32());
        Assert.Equal(0, Payload(await Search("\"?!*")).GetProperty("totalMatches").GetInt32());
    }
}
