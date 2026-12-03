using Library.MCP.DataModels;
using Microsoft.CodeAnalysis.Text;

namespace Library.MCP.Indexing;

internal sealed record UsageDocument(string Project, string Language, string FilePath, SourceText Text);
internal sealed record UsageLocation(SymbolIdentity Symbol, UsageDocument Document, int Offset, bool IsMethodCall = false);
internal sealed record UsageExample(string Project, string Language, string FilePath, int Line, string Snippet);

internal sealed class UsageIndex
{
    private readonly ILookup<SymbolIdentity, UsageLocation> _bySymbol;

    internal UsageIndex(IEnumerable<UsageLocation> references, DependencyProperties properties)
    {
        // Attached accessor calls are both calls to the exact method and uses of the underlying property.
        IEnumerable<UsageLocation> IndexLocations(UsageLocation hit)
        {
            var owner = properties.Canonical(hit.Symbol);
            if (hit.IsMethodCall && owner != hit.Symbol) yield return hit;
            if (owner != hit.Symbol || hit.IsMethodCall || !hit.Symbol.Id.StartsWith("M:", StringComparison.Ordinal))
                yield return hit with { Symbol = owner };
        }
        _bySymbol = references.SelectMany(IndexLocations)
            .DistinctBy(r => (r.Symbol, r.Document.Project, r.Document.FilePath, r.Offset))
            .OrderByDescending(r => r.Document.Language == "xaml")
            .ThenBy(r => r.Document.Project, StringComparer.Ordinal)
            .ThenBy(r => r.Document.FilePath, StringComparer.Ordinal)
            .ThenBy(r => r.Offset)
            .ToLookup(r => r.Symbol);
    }

    internal object Find(SymbolIdentity symbol, string? language, int limit, IReadOnlyList<ContextReference>? context)
    {
        var hits = _bySymbol[symbol].Where(r => language is null || r.Document.Language == language).ToArray();
        return new { totalMatches = hits.Length, results = hits.Take(Math.Clamp(limit, 1, 20)).Select(Example), context };
    }

    private static UsageExample Example(UsageLocation hit)
    {
        const int maxLength = 400;
        var text = hit.Document.Text;
        var line = text.Lines.GetLineFromPosition(hit.Offset);
        var first = text.Lines[Math.Max(0, line.LineNumber - 1)].Start;
        var last = text.Lines[Math.Min(text.Lines.Count - 1, line.LineNumber + 1)].End;
        if (last - first > maxLength)
        {
            first = Math.Clamp(hit.Offset - maxLength / 2, first, last - maxLength);
            last = first + maxLength;
        }
        return new(hit.Document.Project, hit.Document.Language, hit.Document.FilePath, line.LineNumber + 1,
            text.ToString(TextSpan.FromBounds(first, last)).Trim());
    }
}
