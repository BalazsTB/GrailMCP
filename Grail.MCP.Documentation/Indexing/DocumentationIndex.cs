using System.Collections.Frozen;
using System.Collections.Immutable;
using Grail.MCP.Documentation.Models;
using Grail.MCP.Documentation.Relationships;
using Grail.MCP.Documentation.Search;

namespace Grail.MCP.Documentation.Indexing;

/// <summary>
/// Snapshot-local search, content and both directions of the document-to-code relationship.
/// </summary>
public sealed class DocumentationIndex
{
    public static DocumentationIndex Empty { get; } = new([], [], 0, [], CancellationToken.None);
    public FrozenDictionary<string, DocumentationEntry> Documents { get; }
    public DocumentationSearch Search { get; }
    public ImmutableArray<DocumentationWarning> Warnings { get; }
    public int HardwareCount { get; }
    public int SectionCount { get; }
    public int LinkCount { get; }
    public int UnresolvedCount { get; }
    private readonly ILookup<string, string> _symbols;
    private readonly ILookup<string, DocumentationEntry> _documents;

    /// <summary>
    /// Freezes resolved links and section search for a single publication.
    /// </summary>
    internal DocumentationIndex(List<DocumentationEntry> documents, DocumentationLink[] links,
        int unresolved, List<DocumentationWarning> warnings, CancellationToken token, DocumentationIndex? previous = null)
    {
        Documents = documents.ToFrozenDictionary(doc => doc.Id, StringComparer.OrdinalIgnoreCase);
        Search = new(documents, token, previous?.Search);
        Warnings = [.. warnings.OrderBy(w => w.Path, StringComparer.Ordinal).ThenBy(w => w.Message, StringComparer.Ordinal)];
        HardwareCount = documents.Count(doc => doc.Metadata is HardwareMetadata);
        SectionCount = documents.Sum(doc => doc.Sections.Length);
        LinkCount = links.Length;
        UnresolvedCount = unresolved;
        _symbols = links.ToLookup(link => link.DocumentId, link => link.SymbolId, StringComparer.OrdinalIgnoreCase);
        _documents = links.ToLookup(link => link.SymbolId, link => Documents[link.DocumentId]);
    }

    /// <summary>
    /// Gets resolved symbol IDs for visibility filtering by the C# index.
    /// </summary>
    public IEnumerable<string> Symbols(string id) => _symbols[id];

    /// <summary>
    /// Includes documents attached to a member's declaring type.
    /// </summary>
    public IEnumerable<DocumentationEntry> ForSymbol(string id, string? declaringType) =>
        _documents[id].Concat(declaringType is null ? [] : _documents[declaringType])
            .DistinctBy(entry => entry.Id).OrderBy(entry => entry.Id, StringComparer.Ordinal);
}
