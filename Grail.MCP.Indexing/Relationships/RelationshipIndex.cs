using Grail.MCP.Indexing.Models;
using Microsoft.CodeAnalysis.Text;

namespace Grail.MCP.Indexing.Relationships;

/// <summary>
/// A source-bound edge. The text is shared with the declarations in the same syntax tree.
/// </summary>
public sealed record ReferenceSite(string Target, string Owner, string Kind, string File,
    int Line, int Column, SourceText Text, bool Inferred = false)
{
    public bool IsImplementation => Kind is "Implementation" or "Inheritance" or "Override";
    public bool IsCall => Kind is "Invocation" or "Construction";

    /// <summary>
    /// Returns a bounded excerpt from the captured revision.
    /// </summary>
    public string Snippet()
    {
        var line = Text.Lines[Line - 1].ToString();
        if (line.Length <= 300) return line.Trim();
        var start = Math.Clamp(Column - 121, 0, line.Length - 300);
        return line.Substring(start, 300).Trim();
    }
}

/// <summary>
/// Bidirectional edges for one immutable revision. External and excluded declarations never become results.
/// </summary>
public sealed class RelationshipIndex
{
    private readonly ILookup<string, ReferenceSite> _incoming;
    private readonly ILookup<string, ReferenceSite> _outgoing;
    private readonly IReadOnlyDictionary<string, LibrarySymbol> _symbols;
    public int Count { get; }

    /// <summary>
    /// Removes duplicate bindings from partial declarations and normalizes pagination order.
    /// </summary>
    internal RelationshipIndex(IReadOnlyDictionary<string, LibrarySymbol> symbols, IEnumerable<ReferenceSite> edges)
    {
        _symbols = symbols;
        var verified = edges.Where(e => symbols.ContainsKey(e.Owner) && symbols.ContainsKey(e.Target))
            .DistinctBy(e => (e.Target, e.Owner, e.Kind, e.File, e.Line, e.Column))
            .OrderBy(e => symbols[e.Owner].Project, StringComparer.Ordinal)
            .ThenBy(e => e.File, StringComparer.Ordinal).ThenBy(e => e.Line).ThenBy(e => e.Column)
            .ThenBy(e => e.Kind, StringComparer.Ordinal).ThenBy(e => e.Owner, StringComparer.Ordinal).ToArray();
        Count = verified.Length;
        _incoming = verified.ToLookup(e => e.Target);
        _outgoing = verified.ToLookup(e => e.Owner);
    }

    /// <summary>
    /// Looks up sites and their containing declarations for a target.
    /// </summary>
    internal IEnumerable<(ReferenceSite Site, LibrarySymbol Owner)> Incoming(string target) =>
        _incoming[target].Select(e => (e, _symbols[e.Owner]));

    /// <summary>
    /// Lists contracts and overridden members declared by this symbol.
    /// </summary>
    internal IEnumerable<LibrarySymbol> Contracts(string owner) =>
        _outgoing[owner].Where(e => e.IsImplementation).Select(e => _symbols[e.Target]).DistinctBy(s => s.Id);
}
