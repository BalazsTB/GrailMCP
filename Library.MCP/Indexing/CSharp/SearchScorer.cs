using System.Text.RegularExpressions;
using Library.MCP.DataModels;

namespace Library.MCP.Indexing;

/// <summary>Keyword scoring for search_library.</summary>
public static partial class SearchScorer
{
    public static IReadOnlyList<string> GetTerms(string query)
    {
        var terms = new List<string>();
        foreach (Match word in WordRegex().Matches(query))
        {
            terms.Add(word.Value.ToLowerInvariant());
            foreach (Match part in PartRegex().Matches(word.Value))
                terms.Add(part.Value.ToLowerInvariant());
        }

        return terms.Where(t => t.Length >= 2).Distinct().ToArray();
    }

    public static double Score(LibrarySymbol symbol, IReadOnlyList<string> terms, string query)
    {
        var score = Score(symbol.Name, symbol.Signature, symbol.SearchText, terms, query);
        return symbol.ObsoleteMessage is null ? score : score * 0.5;
    }

    internal static double Score(string name, string signature, string searchText, IReadOnlyList<string> terms, string query)
    {
        double score = 0;
        foreach (var term in terms)
        {
            if (name.Contains(term, StringComparison.OrdinalIgnoreCase))
                score += 5;
            if (signature.Contains(term, StringComparison.OrdinalIgnoreCase))
                score += 3;
            if (searchText.Contains(term, StringComparison.Ordinal))
                score += 1;
        }

        if (name.Equals(query.Trim(), StringComparison.OrdinalIgnoreCase))
            score += 10;

        return score;
    }

    [GeneratedRegex(@"\w+")]
    private static partial Regex WordRegex();

    internal static string ExpandIdentifiers(string text) => WordRegex().Replace(text, word =>
    {
        var parts = PartRegex().Matches(word.Value);
        return parts.Count > 1 ? word.Value + " " + string.Join(" ", parts.Select(p => p.Value)) : word.Value;
    });

    [GeneratedRegex("[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+")]
    private static partial Regex PartRegex();
}
