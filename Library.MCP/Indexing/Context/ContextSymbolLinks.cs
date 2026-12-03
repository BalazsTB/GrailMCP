using Library.MCP.DataModels;

namespace Library.MCP.Indexing;

internal sealed class ContextSymbolLinks
{
    private const int MaxPatternMatches = 200;
    private readonly Dictionary<string, string[]> _symbolsByNote = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Link>> _links = new(StringComparer.Ordinal);
    private sealed record Link(ContextReference Note, bool FromPattern);

    internal ContextSymbolLinks(IReadOnlyList<ContextNote> notes, IReadOnlyList<LibrarySymbol> symbols, Action<string>? warn)
    {
        if (notes.Count == 0) return;
        var ids = symbols.Select(s => s.Id).Order(StringComparer.Ordinal).ToArray();
        foreach (var note in notes)
        {
            var reference = new ContextReference(note.Id, note.Title, note.Description);
            var matched = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (var entry in note.SymbolReferences)
            {
                string value = entry.Value;
                void Report(string message) => warn?.Invoke($"context: {note.FilePath}:{entry.Line} {message} {value}");
                var pattern = value.EndsWith('*');
                var prefix = pattern ? value[..^1] : value;
                if (prefix.Length < 2 || prefix[1] != ':' || !"TMPEFN".Contains(prefix[0]))
                {
                    Report("invalid symbol reference");
                    continue;
                }
                var start = Array.BinarySearch(ids, prefix, StringComparer.Ordinal);
                if (!pattern)
                {
                    if (start < 0) Report("unknown symbol");
                    else matched[value] = false;
                    continue;
                }
                if (start < 0) start = ~start;
                var end = start;
                while (end < ids.Length && end - start <= MaxPatternMatches && ids[end].StartsWith(prefix, StringComparison.Ordinal)) end++;
                if (end == start) Report("pattern matches no symbols");
                else if (end - start > MaxPatternMatches) Report($"pattern matches more than {MaxPatternMatches} symbols");
                else
                {
                    for (var i = start; i < end; i++) matched.TryAdd(ids[i], true);
                }
            }
            _symbolsByNote[note.Id] = matched.Keys.Order(StringComparer.Ordinal).ToArray();
            foreach (var (symbol, pattern) in matched)
            {
                if (!_links.TryGetValue(symbol, out var links)) _links[symbol] = links = [];
                links.Add(new(reference, pattern));
            }
        }
    }

    internal IReadOnlyList<string> SymbolsFor(string noteId) => _symbolsByNote.GetValueOrDefault(noteId) ?? [];

    internal IReadOnlyList<ContextReference>? For(LibrarySymbol symbol)
    {
        var direct = _links.GetValueOrDefault(symbol.Id);
        var owner = symbol.ContainingTypeId is { } id ? _links.GetValueOrDefault(id) : null;
        if (direct is null && owner is null) return null;
        return (direct ?? []).Select(link => (Link: link, FromOwner: false))
            .Concat((owner ?? []).Select(link => (Link: link, FromOwner: true)))
            .OrderBy(x => x.Link.FromPattern).ThenBy(x => x.FromOwner)
            .ThenBy(x => x.Link.Note.Id, StringComparer.Ordinal)
            .Select(x => x.Link.Note).DistinctBy(note => note.Id).Take(3).ToArray();
    }
}
