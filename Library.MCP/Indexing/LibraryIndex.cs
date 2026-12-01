using Library.MCP.DataModels;

namespace Library.MCP.Indexing;

public sealed record SearchResult(int TotalMatches, IReadOnlyList<LibraryEntry> Results);

/// <summary>The immutable startup index. C# relationship queries use only Roslyn symbols.</summary>
public sealed partial class LibraryIndex
{
    private readonly Dictionary<string, LibraryEntry> _byId;
    private readonly ILookup<string, LibraryEntry> _xamlByName;
    public IReadOnlyList<LibraryEntry> Entries { get; }

    public LibraryIndex(IEnumerable<LibrarySymbol> symbols, IEnumerable<LibraryEntry>? xaml = null)
    {
        _symbols = symbols.DistinctBy(s => s.Id, StringComparer.Ordinal).ToArray();
        _byFullName = _symbols.ToLookup(s => s.FullName, StringComparer.OrdinalIgnoreCase);
        _byName = _symbols.ToLookup(s => s.Name, StringComparer.OrdinalIgnoreCase);
        _typesByFullName = _symbols.Where(s => s.IsType).ToLookup(s => s.FullName, StringComparer.Ordinal);
        _membersByTypeId = _symbols.Where(s => !s.IsType && s.ContainingTypeId is not null)
            .ToLookup(s => s.ContainingTypeId!, StringComparer.Ordinal);
        _extensionReceiverTypes = _symbols.Where(s => s.IsExtension && s.ReceiverTypeKey is not null)
            .Select(s => s.ReceiverTypeKey!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        var resources = (xaml ?? []).DistinctBy(e => e.Id, StringComparer.Ordinal).OrderBy(e => e.Id, StringComparer.Ordinal).ToArray();
        Entries = _symbols.Select(LibraryEntry.FromCSharp).Concat(resources).ToArray();
        _byId = Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        _xamlByName = resources.SelectMany(e => XamlNames(e).Distinct(StringComparer.Ordinal)
                .Select(name => (name, entry: e)))
            .ToLookup(pair => pair.name, pair => pair.entry, StringComparer.Ordinal);
    }

    private static IEnumerable<string> XamlNames(LibraryEntry entry)
    {
        yield return entry.Name;
        var details = (XamlDetails)entry.Details;
        if (details.DictionaryId is null)
            yield return details.LogicalPath;
        if (details.ClassName is not null)
            yield return details.ClassName;
    }

    public IReadOnlyList<LibraryEntry> ResolveSymbols(string name)
    {
        var key = name.Trim();
        if (_byId.TryGetValue(key, out var exact))
            return [exact];

        var csharp = PreferTypes(_byFullName[key]);
        if (csharp.Count == 0)
            csharp = PreferTypes(_byName[key]);
        return csharp.Count > 0 ? csharp.Select(s => _byId[s.Id]).ToArray() : _xamlByName[key].ToArray();
    }

    public SearchResult Search(string query, string? kind, int limit)
    {
        var terms = SearchScorer.GetTerms(query);
        var filter = kind?.Trim();
        var matches = Entries
            .Where(e => string.IsNullOrEmpty(filter) || e.Kind.Equals(filter, StringComparison.OrdinalIgnoreCase)
                || (filter.Equals("Type", StringComparison.OrdinalIgnoreCase) && e.Details is LibrarySymbol { IsType: true }))
            .Select(e => (Entry: e, Score: Score(e, terms, query)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Entry.Details is LibrarySymbol { IsType: true } ? 0 : 1)
            .ThenBy(x => x.Entry.Name.Length)
            .ThenBy(x => x.Entry.Id, StringComparer.Ordinal)
            .Select(x => x.Entry)
            .ToArray();
        return new(matches.Length, matches.Take(Math.Clamp(limit, 1, 50)).ToArray());
    }

    private static double Score(LibraryEntry entry, IReadOnlyList<string> terms, string query) => entry.Details switch
    {
        LibrarySymbol symbol => SearchScorer.Score(symbol, terms, query),
        XamlDetails xaml => SearchScorer.Score(entry.Name, xaml.Signature, xaml.SearchText, terms, query),
        _ => throw new InvalidOperationException($"Unknown entry language {entry.Language}."),
    };
}
