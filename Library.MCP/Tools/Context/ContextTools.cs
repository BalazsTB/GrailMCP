using System.ComponentModel;
using Library.MCP.Indexing;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Library.MCP.Tools;

[McpServerToolType]
internal sealed class ContextTools(IIndexSource source, IndexOptions options, ILogger<ContextTools> logger)
{
    internal async Task<LibraryIndex> IndexAsync(CancellationToken token)
    {
        Task<LibraryIndex>? build = null;
        try
        {
            build = source.GetIndexAsync(token);
            return await build.WaitAsync(options.WaitTimeout, token);
        }
        catch (TimeoutException) when (build is not { IsFaulted: true })
        {
            throw new McpProtocolException("Index is still building. Retry shortly.", McpErrorCode.InternalError);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            logger.LogError(ex, "The context note index is unavailable.");
            throw new McpProtocolException("Index unavailable.", McpErrorCode.InternalError);
        }
    }

    [McpServerTool(Name = "read_context", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Read a project note or a section of it. Use the returned next arguments for the following page.")]
    public async Task<CallToolResult> ReadContext(
        [Description("Note ID from search_library or a symbol's context list.")] string id,
        [Description("Optional section ID from the search hit or the note's sections list.")] string? section = null,
        [Description("One-based page number.")] int part = 1,
        [Description("Version from next, used to detect edits between pages.")] string? version = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id) || part < 1)
            return Result(new ErrorResult("Provide a note ID and a positive part number."), true);

        LibraryIndex index;
        try { index = await IndexAsync(cancellationToken); }
        catch (McpProtocolException ex) { return Result(new ErrorResult(ex.Message), true); }
        if (index.Context.Find(id) is null)
        {
            var suggestions = index.Context.Notes.OrderByDescending(n => LibraryIndex.Similarity(n.Id, id))
                .ThenBy(n => n.Id, StringComparer.Ordinal).Take(5).Select(n => n.Id).ToArray();
            return Result(new { error = "Unknown note ID.", suggestions }, true);
        }
        var note = await index.Context.ReadAsync(id, cancellationToken);
        if (note is null) return Result(new ErrorResult("Note not found or no longer available."), true);
        var selected = section is null ? null : note.Sections.FirstOrDefault(s => s.Id == section);
        var unknownSection = section is not null && selected is null;
        var page = ContextPages.Read(note, index.ContextLinks.SymbolsFor(id), section, selected?.Markdown,
            unknownSection, part, version, cancellationToken);
        return Result(page, unknownSection || page is ErrorResult);
    }

    private static CallToolResult Result(object value, bool isError)
    {
        var text = LibraryTools.Serialize(value);
        if (System.Text.Encoding.UTF8.GetByteCount(text) > PageBudget.MaxBytes)
        {
            text = LibraryTools.Serialize(new ErrorResult("The note metadata exceeds the page budget. Select a section."));
            isError = true;
        }
        return new() { IsError = isError, Content = [new TextContentBlock { Text = text }] };
    }
}
