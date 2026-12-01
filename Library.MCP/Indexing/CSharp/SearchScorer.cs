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
        double score = 0;
        foreach (var term in terms)
        {
            if (symbol.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
                score += 5;
            if (symbol.Signature.Contains(term, StringComparison.OrdinalIgnoreCase))
                score += 3;
            if (symbol.SearchText.Contains(term, StringComparison.Ordinal))
                score += 1;
        }

        if (symbol.Name.Equals(query.Trim(), StringComparison.OrdinalIgnoreCase))
            score += 10;

        if (symbol.ObsoleteMessage is not null)
            score *= 0.5;

        return score;
    }

    [GeneratedRegex(@"\w+")]
    private static partial Regex WordRegex();

    [GeneratedRegex("[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+")]
    private static partial Regex PartRegex();
}
