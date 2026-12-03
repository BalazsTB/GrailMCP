using Library.MCP.Indexing;
using ModelContextProtocol.Protocol;

namespace Library.MCP.Tools;

public sealed partial class LibraryTools
{
    private static object SearchContext(LibraryIndex index, string query, string? project, int limit,
        List<ResourceLinkBlock> links)
    {
        var result = index.ContextSearch.Search(query, project, limit);
        foreach (var note in result.Results.Select(h => h.Note).DistinctBy(n => n.Id))
        {
            links.Add(new ResourceLinkBlock
            {
                Uri = note.Uri, Name = note.Id, Title = note.Title, Description = note.Description, MimeType = "text/markdown"
            });
        }
        return new
        {
            result.TotalMatches,
            results = result.Results.Select(h => new
            {
                kind = "Context", h.Note.Id, section = h.Section.Id, h.Note.Title, h.Section.Heading,
                h.Note.Description, h.Snippet, symbols = index.ContextLinks.SymbolsFor(h.Note.Id), h.Note.Uri
            })
        };
    }
}
