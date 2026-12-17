using System.Text.RegularExpressions;

namespace Grail.MCP.Indexing.Search;

/// <summary>
/// Shared normalization for search documents and natural-language questions.
/// </summary>
internal static partial class QueryAnalyzer
{
    private static readonly HashSet<string> Stop = new(
        "a an and are as at be before by can do does for from has how in into is it my of on or the this to us we what where which who with would you our i".Split(' '));

    private static readonly string[][] Concepts =
    [
        ["validate", "validation", "check", "validator", "verify"],
        ["batch", "chunk", "split", "segment", "group", "parcel"],
        ["collection", "sequence", "enumerable", "items"],
        ["size", "sized", "capacity"], ["database", "db"],
        ["save", "persist", "write", "store", "saving"],
        ["replace", "replacement", "overwrite"], ["atomic", "atomically"],
        ["load", "read", "open", "loading"], ["create", "build", "factory"],
        ["cancel", "cancellation", "cancelled"], ["stop", "shutdown", "drain", "close", "stopping"],
        ["configuration", "config", "setting", "settings"],
        ["dependency", "di", "injection"], ["register", "registration"],
        ["watch", "monitor", "monitoring", "watcher"], ["doc", "documentation"],
        ["declaration", "definition"], ["async", "asynchronous"], ["convert", "converts", "conversion"]
    ];

    /// <summary>
    /// Splits identifiers while retaining whole words for exact matching.
    /// </summary>
    internal static IEnumerable<string> Words(string text)
    {
        foreach (Match word in WordPattern().Matches(text))
        {
            var whole = word.Value.ToLowerInvariant();
            if (whole.Length >= 2 && !Stop.Contains(whole)) yield return whole;
            foreach (Match part in PartPattern().Matches(word.Value))
            {
                var value = part.Value.ToLowerInvariant();
                if (value != whole && value.Length >= 2 && !Stop.Contains(value)) yield return value;
            }
        }
    }

    /// <summary>
    /// Expands a single concept without compounding synonym weights.
    /// </summary>
    internal static IEnumerable<string> Alternatives(string term)
    {
        var singular = term.Length > 4 && term.EndsWith('s') && !term.EndsWith("ss", StringComparison.Ordinal)
            ? term[..^1] : term;
        yield return singular == term ? term + "s" : singular;
        foreach (var group in Concepts)
            if (group.Contains(term) || group.Contains(singular))
                foreach (var word in group)
                    if (word != term) yield return word;
    }

    /// <summary>
    /// Bounded edit distance for one substitution, insertion, deletion or adjacent transposition.
    /// </summary>
    internal static bool Near(string left, string right)
    {
        if (left.Length < 4 || right.Length < 4 || Math.Abs(left.Length - right.Length) > 1) return false;
        if (left.Length > right.Length) (left, right) = (right, left);
        var i = 0;
        while (i < left.Length && left[i] == right[i]) i++;
        if (left.Length != right.Length) return left.AsSpan(i).SequenceEqual(right.AsSpan(i + 1));
        if (i == left.Length) return false;
        if (left.AsSpan(i + 1).SequenceEqual(right.AsSpan(i + 1))) return true;
        return i + 1 < left.Length && left[i] == right[i + 1] && left[i + 1] == right[i] &&
               left.AsSpan(i + 2).SequenceEqual(right.AsSpan(i + 2));
    }

    /// <summary>
    /// Treats punctuation and underscores as boundaries.
    /// </summary>
    [GeneratedRegex(@"[\p{L}\p{Nd}]+")]
    private static partial Regex WordPattern();

    /// <summary>
    /// Preserves acronym and number boundaries in programming identifiers.
    /// </summary>
    [GeneratedRegex("[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+")]
    private static partial Regex PartPattern();
}
