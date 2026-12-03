using System.Text.RegularExpressions;
using Library.MCP.DataModels;

namespace Library.MCP.Indexing;

internal sealed record ContextSearchHit(ContextNote Note, ContextSection Section, string Snippet);
internal sealed record ContextSearchResult(int TotalMatches, IReadOnlyList<ContextSearchHit> Results);

/// <summary>Searches note sections in the immutable startup snapshot.</summary>
internal sealed partial class ContextSearch
{
    internal sealed record Row(ContextNote Note, ContextSection Section, bool First);
    internal sealed record Fields(string Title, string Heading, string Aliases, string Description, string Body)
    {
        public int Score(string[] terms) => terms.Sum(t =>
            (Title.Contains(t, StringComparison.OrdinalIgnoreCase) ? 10 : 0) +
            (Heading.Contains(t, StringComparison.OrdinalIgnoreCase) ? 5 : 0) +
            (Aliases.Contains(t, StringComparison.OrdinalIgnoreCase) ? 8 : 0) +
            (Description.Contains(t, StringComparison.OrdinalIgnoreCase) ? 4 : 0) +
            (Body.Contains(t, StringComparison.OrdinalIgnoreCase) ? 1 : 0));
    }

    private readonly Row[] _rows;
    private readonly Fields[] _memory;
    private readonly SqliteCatalogSearch? _sqlite;

    internal ContextSearch(IEnumerable<ContextNote> notes, SqliteCatalogSearch? sqlite)
    {
        _rows = notes.SelectMany(n => n.Sections.Select((s, i) => new Row(n, s, i == 0))).ToArray();
        _sqlite = sqlite;
        if (sqlite is null)
            _memory = _rows.Select(SearchFields).ToArray();
        else
        {
            _memory = [];
            if (_rows.Length > 0) sqlite.IndexContext(_rows);
        }
    }

    // Keep dots inside identifiers (Journal.Append). Sentence punctuation is a delimiter.
    [GeneratedRegex(@"[\p{L}\p{N}_][\p{L}\p{N}\p{M}_]*(?:\.[\p{L}\p{N}_][\p{L}\p{N}\p{M}_]*)*")]
    private static partial Regex Words();

    private static IEnumerable<string> Tokens(string text) => Words().Matches(text).Select(m => m.Value);

    internal static Fields SearchFields(Row row)
    {
        static string Field(string text) => " " + string.Join(' ', Tokens(text)) + " ";
        return new(Field(row.Note.Title), Field(row.Section.Heading), Field(string.Join(' ', row.Note.Aliases)),
            row.First ? Field(row.Note.Description) : "", Field(row.Section.Body));
    }

    internal ContextSearchResult Search(string query, string? project, int limit)
    {
        var terms = Tokens(query).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (_rows.Length == 0 || terms.Length == 0) return new(0, []);

        var ranked = _sqlite is null ? RankMemory(terms) : _sqlite.RankContext(terms);
        var projectName = project?.Trim();
        var matches = ranked.Where(h => string.IsNullOrEmpty(projectName) ||
                _rows[h.Row].Note.Projects.Contains(projectName, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(h => h.Score)
            .ThenBy(h => _rows[h.Row].Note.Id, StringComparer.Ordinal)
            .ThenBy(h => h.Row)
            .ToArray();
        var results = matches.Take(Math.Clamp(limit, 1, 50)).Select(h =>
        {
            var row = _rows[h.Row];
            return new ContextSearchHit(row.Note, row.Section, Snippet(row.Section.Body, terms));
        }).ToArray();
        return new(matches.Length, results);
    }

    private IEnumerable<SqliteCatalogSearch.Hit> RankMemory(string[] terms)
    {
        var words = terms.Select(t => " " + t + " ").ToArray();
        for (int i = 0; i < _memory.Length; i++)
        {
            var score = _memory[i].Score(words);
            if (score > 0) yield return new(i, score);
        }
    }

    private static string Snippet(string body, string[] terms)
    {
        const int width = 200;
        if (body.Length <= width) return body.Trim();
        var match = Words().Matches(body).FirstOrDefault(m => terms.Contains(m.Value, StringComparer.OrdinalIgnoreCase));
        int start = Math.Clamp((match?.Index ?? 0) - 45, 0, body.Length - width);
        int end = start + width;
        if (char.IsLowSurrogate(body[start])) start--;
        if (end < body.Length && char.IsLowSurrogate(body[end])) end++;
        return (start == 0 ? "" : "…") + body[start..end].Trim() + (end == body.Length ? "" : "…");
    }
}
