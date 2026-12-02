using Library.MCP.DataModels;

namespace Library.MCP.Indexing;

internal sealed record LookupSuggestion(string Id, string Name, string? Signature, string? DeclaringType = null,
    string? Accessibility = null, string? FilePath = null, int? Line = null, string? Reason = null, string? Tool = null,
    string? Project = null);

public sealed partial class LibraryIndex
{
    private readonly Dictionary<string, SourceDeclaration> _declarations;

    private IEnumerable<SourceDeclaration> SourceMembersOf(LibrarySymbol owner) =>
        owner.BaseTypes.Select(FindTypeByFullName).OfType<LibrarySymbol>().Prepend(owner)
            .SelectMany(t => t.SourceMembers).DistinctBy(d => d.Id);

    internal SourceDeclaration[] SourceMembersNamed(LibrarySymbol owner, string member)
    {
        foreach (var type in owner.BaseTypes.Select(FindTypeByFullName).OfType<LibrarySymbol>().Prepend(owner))
        {
            var matches = type.SourceMembers.Where(s => s.Name.Equals(member, StringComparison.OrdinalIgnoreCase) || s.Id == member).ToArray();
            if (matches.Length > 0) return matches;
        }
        return [];
    }

    internal SourceDeclaration[] ResolveSource(string name)
    {
        if (_declarations.TryGetValue(name, out var declaration)) return [declaration];
        var qualified = QualifiedMember(name.Replace('+', '.'));
        return qualified is { } q ? q.Owners.SelectMany(t => SourceMembersNamed(t, q.Name)).DistinctBy(d => d.Id).ToArray() : [];
    }

    internal LookupSuggestion SourceSuggestion(SourceDeclaration d) =>
        new(d.Id, d.Name, d.Signature, d.DeclaringType, d.Accessibility,
            RelativePath(d.Project, d.Parts[0].FilePath), d.Parts[0].StartLine,
            Tool: _byId.ContainsKey(d.Id) ? "get_symbol" : "get_source", Project: d.Project);

    internal IEnumerable<LookupSuggestion> Suggest(string input, string? kind = null, LibrarySymbol? owner = null)
    {
        var qualified = QualifiedMember(input.Replace('+', '.'));
        var name = (qualified?.Name ?? input).TrimEnd('*');
        var owners = owner is null ? qualified?.Owners ?? [] : [owner];
        if (owners.Count > 0)
        {
            var local = owners.SelectMany(SourceMembersOf).DistinctBy(d => d.Id)
                .Select(d => (Declaration: d, Score: Similarity(d.Name, name))).Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score).ThenBy(x => x.Declaration.Id, StringComparer.Ordinal)
                .Select(x => SourceSuggestion(x.Declaration));
            if (owners.Count == 1 && name.Equals("Value", StringComparison.OrdinalIgnoreCase) &&
                Examples.Primary(this, owners[0]) is { } primary && ResolveMember(owners[0], primary.Name).FirstOrDefault() is { } property)
                return new[] { new LookupSuggestion(property.Id, property.Name, property.Signature, Reason: primary.Basis) }.Concat(local).Take(5);
            return local.Take(5);
        }
        var near = Entries.Where(e => string.IsNullOrWhiteSpace(kind) || e.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase)
                || kind.Equals("Type", StringComparison.OrdinalIgnoreCase) && e.Details is LibrarySymbol { IsType: true })
            .Select(e => (Entry: e, Score: Similarity(e.Name, input))).Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score).ThenBy(x => x.Entry.Id, StringComparer.Ordinal).Select(x => x.Entry);
        return near.Take(5).Concat(Search(input, kind, 5).Results).DistinctBy(e => e.Id).Take(5)
            .Select(e => new LookupSuggestion(e.Id, e.Name, (e.Details as LibrarySymbol)?.Signature));
    }

    internal static int Similarity(string candidate, string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return 0;
        if (candidate.Equals(input, StringComparison.OrdinalIgnoreCase)) return 100;
        if (candidate.Contains(input, StringComparison.OrdinalIgnoreCase)) return 80 - Math.Min(40, candidate.Length - input.Length);
        if (Math.Abs(candidate.Length - input.Length) > 2 || Math.Min(candidate.Length, input.Length) < 3 || input.Length > 128) return 0;
        var row = Enumerable.Range(0, input.Length + 1).ToArray();
        for (int i = 1; i <= candidate.Length; i++)
        {
            var previous = row[0];
            row[0] = i;
            for (int j = 1; j <= input.Length; j++)
            {
                var old = row[j];
                row[j] = Math.Min(Math.Min(row[j - 1], old) + 1,
                    previous + (char.ToUpperInvariant(candidate[i - 1]) == char.ToUpperInvariant(input[j - 1]) ? 0 : 1));
                previous = old;
            }
        }
        return row[^1] <= (input.Length < 5 ? 1 : 2) ? 50 - row[^1] : 0;
    }
}
