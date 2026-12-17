using Grail.MCP.Indexing.CSharp;
using Grail.MCP.Indexing.Models;
using Grail.MCP.Indexing.Relationships;

namespace Grail.MCP.Indexing.Search;

/// <summary>
/// A ranked declaration with the evidence that contributed to its score.
/// </summary>
public sealed record SearchHit(LibrarySymbol Symbol, double Score, string[] MatchedOn, string[] Evidence, bool Suggestion);

/// <summary>
/// A deterministic page of matching symbols.
/// </summary>
public sealed record SearchPage(int TotalMatches, IReadOnlyList<SearchHit> Hits);

/// <summary>
/// Immutable field-weighted inverted index. Filtering happens before ranking and pagination.
/// </summary>
internal sealed class SearchIndex
{
    /// <summary>
    /// A term in a field. Contributor identifies evidence borrowed from a caller.
    /// </summary>
    private sealed record Posting(LibrarySymbol Symbol, string Field, string Label, double Weight,
        int Frequency, int Length, LibrarySymbol? Contributor);

    /// <summary>
    /// Keeps only the strongest explanation for each concept in the query.
    /// </summary>
    private sealed class Match
    {
        internal Dictionary<string, (double Score, string Field, string Label)> Terms { get; } = [];
        internal double Bonus;
    }

    private readonly Dictionary<string, List<Posting>> _terms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<LibrarySymbol>> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _documentFrequency = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _lengths = [];
    private readonly int _count;

    /// <summary>
    /// Builds postings from the latest contributions of all projects.
    /// </summary>
    internal SearchIndex(IReadOnlyDictionary<string, LibrarySymbol> symbols, RelationshipIndex relationships,
        IReadOnlyDictionary<string, BodyEvidence> bodies)
    {
        _count = symbols.Count;
        var counts = new Dictionary<string, int>();
        foreach (var s in symbols.Values)
        {
            var name = s.Name.ToLowerInvariant();
            if (!_names.TryGetValue(name, out var group)) _names[name] = group = [];
            group.Add(s);
            Add(s, "Name", s.Name, 10);
            Add(s, "Signature", s.Signature, 3);
            Add(s, "Summary", s.Summary, 5);
            Add(s, "Documentation", s.SearchText, 2);
            Add(s, "Namespace", s.Namespace, 1);
            Add(s, "Project", s.Project, 0.65);
            if (s.ContainingTypeId is { } parent && symbols.TryGetValue(parent, out var type))
                Add(s, "ContainingType", type.Name, 4);
            if (bodies.TryGetValue(s.Id, out var body))
            {
                foreach (var call in body.Calls) Add(s, "Invocation", call, 5);
                foreach (var behaviour in body.Behaviours) Add(s, "Behaviour", behaviour, 5);
                Add(s, "Identifier", string.Join(' ', body.Identifiers), 1.3);
            }
            foreach (var caller in relationships.Incoming(s.Id).Where(r => r.Site.IsCall).Select(r => r.Owner).DistinctBy(o => o.Id))
                Add(s, caller.IsTest ? "Test" : "Caller", caller.Name, 0.6, caller);
        }
        foreach (var field in counts.Keys) _lengths[field] /= counts[field];

        void Add(LibrarySymbol symbol, string field, string value, double weight, LibrarySymbol? contributor = null)
        {
            var words = QueryAnalyzer.Words(value).ToArray();
            if (words.Length == 0) return;
            _lengths[field] = _lengths.GetValueOrDefault(field) + words.Length;
            counts[field] = counts.GetValueOrDefault(field) + 1;
            foreach (var term in words.GroupBy(w => w))
            {
                if (!_terms.TryGetValue(term.Key, out var postings)) _terms[term.Key] = postings = [];
                // Each declaration contributes all of its fields contiguously.
                if (postings.Count == 0 || !ReferenceEquals(postings[^1].Symbol, symbol))
                    _documentFrequency[term.Key] = _documentFrequency.GetValueOrDefault(term.Key) + 1;
                var label = field is "Invocation" or "Behaviour" or "Caller" or "Test" ? value : term.Key;
                postings.Add(new(symbol, field, label, weight, term.Count(), words.Length, contributor));
            }
        }
    }

    /// <summary>
    /// Scores exact identifiers, lexical evidence and controlled fallbacks before projecting member hits to types.
    /// </summary>
    internal SearchPage Find(LibraryIndex index, string query, string? kind, int limit, int offset, string mode)
    {
        query = query.Trim();
        if (query.Length == 0) return new(0, []);
        var words = QueryAnalyzer.Words(query).Distinct().Take(32).ToArray();
        var matches = new Dictionary<LibrarySymbol, Match>(ReferenceEqualityComparer.Instance);
        var identifier = mode == "identifier";
        var raw = query.ToLowerInvariant();
        foreach (var exact in index.ResolveSymbols(query))
            Get(exact).Bonus = exact.Id == query || exact.DocumentationId == query ? 100000 : 10000;

        if (!raw.Any(char.IsWhiteSpace))
        {
            foreach (var (name, group) in _names)
            {
                if (!name.Contains(raw, StringComparison.Ordinal)) continue;
                foreach (var symbol in group.Where(index.Visible))
                    Get(symbol).Bonus = Math.Max(Get(symbol).Bonus, name == raw ? 10000 : 120);
            }
        }

        if (!identifier && raw.Length >= 3 && !raw.Any(char.IsWhiteSpace))
        {
            foreach (var (word, postings) in _terms)
            {
                if (word == raw || !word.Contains(raw, StringComparison.Ordinal)) continue;
                foreach (var posting in postings)
                    if (posting.Field == "Signature" && index.Visible(posting.Symbol))
                        AddTerm(posting.Symbol, raw, 1, "Signature", word);
            }
        }

        foreach (var term in words)
        {
            Score(term, term, 1);
            if (!identifier)
                foreach (var alternative in QueryAnalyzer.Alternatives(term)) Score(term, alternative, .55);
        }
        if (!identifier && !matches.Any(pair => pair.Value.Bonus > 0 ||
            pair.Value.Terms.Count == words.Length && pair.Value.Terms.Values.Any(t => t.Field == "Name")))
        {
            foreach (var term in words.Where(w => w.Length >= 4 && !_names.ContainsKey(w)))
                foreach (var (name, group) in _names)
                    if (QueryAnalyzer.Near(term, name))
                        foreach (var symbol in group.Where(index.Visible))
                            AddTerm(symbol, term, 16, "Spelling", symbol.Name);
        }

        var ranked = new Dictionary<string, SearchHit>();
        foreach (var (symbol, match) in matches)
        {
            var coverage = match.Terms.Count / (double)Math.Max(1, words.Length);
            var best = match.Terms.Values.OrderByDescending(t => t.Score).ToArray();
            var score = match.Bonus + best.Sum(t => t.Score) * (0.25 + coverage * coverage);
            if (match.Bonus == 120) score = match.Bonus;
            if (symbol.Summary.Contains(query, StringComparison.OrdinalIgnoreCase) && match.Bonus == 0) score += 15;
            if (best.Any(t => t.Field == "Invocation" && t.Label.Equals(query, StringComparison.OrdinalIgnoreCase))) score += 80;
            if (symbol.ObsoleteMessage is not null && match.Bonus < 10000) score *= .5;
            var weak = match.Bonus == 0 && (coverage < .5 || best.All(t => t.Field is "Namespace" or "Project" or "Caller" or "Test"));
            if (match.Bonus == 0 && words.Length > 1 && coverage < .5) continue;
            if (match.Bonus == 0 && best.All(t => t.Field is "Namespace" or "Project" or "Caller" or "Test" or "Identifier")
                && words.Length > 1) continue;
            var fields = best.Select(t => t.Field).Distinct().Take(4).ToArray();
            var evidence = best.Select(t => $"{t.Field}: {t.Label}").Distinct().Take(3).ToArray();
            if (match.Bonus > 0 && fields.Length == 0) fields = ["Identifier"];
            Offer(new(symbol, score, fields, evidence, weak));
            if (!identifier && (mode == "intent" || words.Length > 1 || best.Any(t => t.Field is "Behaviour" or "Invocation")) &&
                symbol.ContainingTypeId is { } parent && index.ById(parent) is { } type &&
                best.Any(t => t.Field is "Invocation" or "Behaviour" or "Name" or "Summary"))
                Offer(new(type, Math.Min(score, 150) * .45, ["Member"], [$"{symbol.Name}: {evidence.FirstOrDefault()}"], weak));
        }
        var ordered = ranked.Values.OrderBy(h => h.Suggestion).ThenByDescending(h => h.Score)
            .ThenByDescending(h => h.Symbol.IsType).ThenBy(h => h.Symbol.Name.Length)
            .ThenBy(h => h.Symbol.Id, StringComparer.Ordinal);
        return new(ranked.Count, ordered.Skip(Math.Max(0, offset)).Take(Math.Clamp(limit, 1, 50)).ToArray());

        Match Get(LibrarySymbol symbol)
        {
            if (!matches.TryGetValue(symbol, out var match)) matches[symbol] = match = new();
            return match;
        }

        void AddTerm(LibrarySymbol symbol, string term, double value, string field, string label)
        {
            var match = Get(symbol);
            if (value > match.Terms.GetValueOrDefault(term).Score) match.Terms[term] = (value, field, label);
        }

        void Score(string concept, string word, double factor)
        {
            if (!_terms.TryGetValue(word, out var postings)) return;
            var frequency = _documentFrequency[word];
            foreach (var p in postings)
            {
                if (!index.Visible(p.Symbol) || p.Contributor is not null && !index.Visible(p.Contributor)) continue;
                if (identifier && p.Field is not ("Name" or "ContainingType" or "Namespace")) continue;
                var score = SearchScorer.Score(_count, frequency, p.Frequency, p.Length, _lengths[p.Field]);
                AddTerm(p.Symbol, concept, score * p.Weight * factor, p.Field, p.Label);
            }
        }

        void Offer(SearchHit hit)
        {
            if (!LibraryIndex.MatchesKind(hit.Symbol, kind)) return;
            if (!ranked.TryGetValue(hit.Symbol.Id, out var other) || hit.Score > other.Score)
                ranked[hit.Symbol.Id] = hit;
        }
    }
}
