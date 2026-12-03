using System.Globalization;
using System.Text;
using Library.MCP.Indexing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Library.MCP.Tools;

internal static class ContextResources
{
    private const int PageSize = 50;
    internal const string MarkdownType = "text/markdown";

    internal static IMcpServerBuilder WithContextResources(this IMcpServerBuilder builder)
    {
        builder.Services.AddSingleton<ContextTools>();
        return builder.WithTools<ContextTools>()
            .WithListResourceTemplatesHandler((_, _) => ValueTask.FromResult(new ListResourceTemplatesResult
            {
                ResourceTemplates = [], TimeToLive = TimeSpan.Zero, CacheScope = CacheScope.Private,
            }))
            .WithListResourcesHandler(async (request, token) =>
            {
                var index = await IndexAsync(request, token);
                var notes = index.Context.Notes;
                var start = DecodeCursor(request.Params?.Cursor, notes.Count);
                var resources = notes.Skip(start).Take(PageSize).Select(note => new Resource
                {
                    Uri = note.Uri, Name = note.Id, Title = note.Title, Description = note.Description,
                    MimeType = MarkdownType, Annotations = new() { LastModified = note.LastModified },
                }).ToList();
                var end = start + resources.Count;
                return new ListResourcesResult
                {
                    Resources = resources, NextCursor = end < notes.Count ? EncodeCursor(end) : null,
                    TimeToLive = TimeSpan.Zero, CacheScope = CacheScope.Private,
                };
            })
            .WithReadResourceHandler(async (request, token) =>
            {
                var index = await IndexAsync(request, token);
                // Only URIs issued by this snapshot may select a file.
                var uri = request.Params?.Uri;
                const string prefix = "grail://context/";
                var note = uri?.StartsWith(prefix, StringComparison.Ordinal) is true
                    ? index.Context.Find(Uri.UnescapeDataString(uri[prefix.Length..])) : null;
                var read = note is null || note.Uri != uri ? null : await index.Context.ReadAsync(note.Id, token);
                if (read is null)
                {
                    var version = request.JsonRpcMessage.Context?.ProtocolVersion ?? request.Server.NegotiatedProtocolVersion;
                    var error = string.CompareOrdinal(version, "2026-07-28") >= 0
                        ? McpErrorCode.InvalidParams : McpErrorCode.ResourceNotFound;
                    throw new McpProtocolException("Note not found.", error);
                }
                return new ReadResourceResult
                {
                    Contents = [new TextResourceContents { Uri = read.Note.Uri, MimeType = MarkdownType, Text = read.Markdown }],
                    TimeToLive = TimeSpan.Zero, CacheScope = CacheScope.Private,
                };
            });
    }

    private static Task<LibraryIndex> IndexAsync(MessageContext request, CancellationToken token) =>
        request.Services!.GetRequiredService<ContextTools>().IndexAsync(token);

    private static string EncodeCursor(int offset) =>
        Convert.ToBase64String(Encoding.ASCII.GetBytes(offset.ToString(CultureInfo.InvariantCulture)));

    private static int DecodeCursor(string? cursor, int count)
    {
        if (cursor is null) return 0;
        Span<byte> bytes = stackalloc byte[12];
        if (Convert.TryFromBase64String(cursor, bytes, out var length)
            && int.TryParse(bytes[..length], NumberStyles.None, CultureInfo.InvariantCulture, out var offset)
            && offset > 0 && offset < count && offset % PageSize == 0 && cursor == EncodeCursor(offset))
            return offset;
        throw new McpProtocolException("Invalid resource list cursor.", McpErrorCode.InvalidParams);
    }
}
