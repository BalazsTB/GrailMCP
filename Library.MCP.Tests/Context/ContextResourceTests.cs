using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Library.MCP.Tests;

public partial class StdioEndToEndTests
{
    [Fact]
    public async Task ContextResources_PageTheStartupListAndReadCurrentMarkdown()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var folder = Directory.CreateTempSubdirectory("grail-notes-");
        try
        {
            const string header = "---\ngrail: true\n---\n";
            const string id = "journal receipt";
            string path = Path.Combine(folder.FullName, id + ".md");
            string body = string.Concat(Enumerable.Repeat("Journal 📗 \"receipt\"\n", 1300));
            string markdown = "# Journal receipt\n\n## Receipts\n" + body;
            await File.WriteAllTextAsync(path, header + markdown, token);
            for (var i = 0; i < 50; i++)
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, $"other-{i}.md"), header + "# Other\n", token);

            await using var client = await ConnectAsync("Ledger.slnx", token, notesRoot: folder.FullName);
            var caps = client.ServerCapabilities.Resources;
            Assert.NotNull(caps);
            Assert.False(caps.Subscribe is true || caps.ListChanged is true);
            Assert.Contains(await client.ListToolsAsync(cancellationToken: token), t => t.Name == "read_context");
            var page = await client.ListResourcesAsync(new ListResourcesRequestParams(), token);
            Assert.NotNull(page.NextCursor);
            Assert.Equal(TimeSpan.Zero, page.TimeToLive);
            Assert.Equal(CacheScope.Private, page.CacheScope);
            var following = await client.ListResourcesAsync(new ListResourcesRequestParams { Cursor = page.NextCursor }, token);
            Assert.Null(following.NextCursor);
            var resources = page.Resources.Concat(following.Resources).ToArray();
            Assert.Equal(51, resources.Select(r => r.Uri).Distinct().Count());
            var resource = Assert.Single(resources, r => r.Name == id);
            Assert.Equal("grail://context/journal%20receipt", resource.Uri);
            Assert.NotNull(resource.Annotations?.LastModified);
            Assert.Equal("text/markdown", resource.MimeType);
            Assert.Empty(await client.ListResourceTemplatesAsync(cancellationToken: token));
            var invalidCursor = await Assert.ThrowsAsync<McpProtocolException>(() =>
                client.ListResourcesAsync(new ListResourcesRequestParams { Cursor = "invalid" }, token).AsTask());
            Assert.Equal(McpErrorCode.InvalidParams, invalidCursor.ErrorCode);

            async Task<JsonElement> Read(Dictionary<string, object?> args, bool error = false)
            {
                var result = await client.CallToolAsync("read_context", args, cancellationToken: token);
                Assert.Equal(error, result.IsError is true);
                string text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
                Assert.True(Encoding.UTF8.GetByteCount(text) <= 8192);
                using var json = JsonDocument.Parse(text);
                return json.RootElement.Clone();
            }
            var first = await Read(new() { ["id"] = id });
            Assert.Contains(first.GetProperty("sections").EnumerateArray(), s => s.GetProperty("id").GetString() == "receipts");
            var joined = new StringBuilder(first.GetProperty("body").GetString());
            var current = first;
            while (current.GetProperty("truncated").GetBoolean())
            {
                current = await Read(current.GetProperty("next").Deserialize<Dictionary<string, object?>>()!);
                joined.Append(current.GetProperty("body").GetString());
            }
            Assert.Equal(markdown, joined.ToString());
            string edited = "# Edited\n\n## Current section\nFresh content.\n";
            await File.WriteAllTextAsync(path, header + edited, token);
            var stale = await Read(first.GetProperty("next").Deserialize<Dictionary<string, object?>>()!, true);
            Assert.Contains("changed", stale.GetProperty("error").GetString());
            var missingSection = await Read(new() { ["id"] = id, ["section"] = "receipts" }, true);
            Assert.Contains(missingSection.GetProperty("sections").EnumerateArray(), s => s.GetProperty("id").GetString() == "current-section");
            var section = await Read(new() { ["id"] = id, ["section"] = "current-section" });
            Assert.Equal("## Current section\nFresh content.\n", section.GetProperty("body").GetString());
            var content = await client.ReadResourceAsync(resource.Uri, cancellationToken: token);
            Assert.Equal(edited, Assert.IsType<TextResourceContents>(Assert.Single(content.Contents)).Text);
            Assert.Equal(TimeSpan.Zero, content.TimeToLive);
            Assert.Equal(CacheScope.Private, content.CacheScope);
            var missing = await Read(new() { ["id"] = "journal reciept" }, true);
            Assert.Contains(missing.GetProperty("suggestions").EnumerateArray(), suggestion => suggestion.GetString() == id);
            var escaped = await Assert.ThrowsAsync<McpProtocolException>(() =>
                client.ReadResourceAsync("grail://context/../journal%20receipt", cancellationToken: token).AsTask());
            Assert.Equal(McpErrorCode.InvalidParams, escaped.ErrorCode);
            await File.WriteAllTextAsync(path, edited, token);  // External note withdrew its opt-in.
            var unavailable = await Assert.ThrowsAsync<McpProtocolException>(() =>
                client.ReadResourceAsync(resource.Uri, cancellationToken: token).AsTask());
            Assert.Equal(McpErrorCode.InvalidParams, unavailable.ErrorCode);
            await Read(new() { ["id"] = id }, true);
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
