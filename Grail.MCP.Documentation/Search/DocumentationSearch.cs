using System.Text.RegularExpressions;
using Grail.MCP.Documentation.Models;

namespace Grail.MCP.Documentation.Search;

/// <summary>
/// Section postings use whole device identifiers as well as their individual words.
/// </summary>
public sealed partial class DocumentationSearch
{
    /// <summary>
    /// A term's strongest field and location in the captured document.
    /// </summary>
    private readonly record struct Evidence(int Weight, string Field, int Position = -1);

    /// <summary>
    /// One hit in the inverted index.
    /// </summary>
    private readonly record struct Posting(DocumentationSection Section, Evidence Evidence);

    /// <summary>
    /// Per-file postings can be reused when unrelated documents or C# sources change.
    /// </summary>
    private sealed class DocumentTerms : Dictionary<string, List<Posting>>
    {
        /// <summary>
        /// Stores identifiers with case-insensitive lookup.
        /// </summary>
        public DocumentTerms() : base(StringComparer.OrdinalIgnoreCase) { }
    }

    /// <summary>
    /// Aggregates query evidence for a candidate without copying document text.
    /// </summary>
    private sealed class Match
    {
        public int Score;
        public int Count;
        public int Position = -1;
        public readonly HashSet<string> Fields = [];
    }

    private readonly Dictionary<DocumentationEntry, DocumentTerms> _documents = new(ReferenceEqualityComparer.Instance);
    private static readonly HashSet<string> Stop = new(
        "a an and are for how in is of on or the to what where with do i can".Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Builds searchable field postings from immutable Markdown sections.
    /// </summary>
    internal DocumentationSearch(IEnumerable<DocumentationEntry> documents, CancellationToken token,
        DocumentationSearch? previous = null)
    {
        foreach (var document in documents)
        {
            token.ThrowIfCancellationRequested();
            if (previous is not null && previous._documents.TryGetValue(document, out var existing))
            {
                _documents.Add(document, existing);
                continue;
            }
            var terms = new DocumentTerms();
            _documents.Add(document, terms);
            var metadata = document.Metadata;
            var shared = new Dictionary<string, Evidence>(StringComparer.OrdinalIgnoreCase);
            Add(shared, metadata.Title, 9, "Title");
            Add(shared, metadata.Description, 4, "Description");
            foreach (var alias in metadata.Aliases) Add(shared, alias, 10, "Alias");
            foreach (var tag in metadata.Tags.Concat(metadata.Projects)) Add(shared, tag, 5, "Tag");
            if (metadata is HardwareMetadata hardware)
            {
                foreach (var model in hardware.Models) Add(shared, model, 14, "Model");
                Add(shared, hardware.Manufacturer, 6, "Manufacturer");
                Add(shared, hardware.Category, 5, "Category");
                foreach (var protocol in hardware.Protocols) Add(shared, protocol, 6, "Protocol");
                foreach (var version in hardware.Firmware) Add(shared, version, 5, "Firmware");
            }
            foreach (var section in document.Sections)
            {
                token.ThrowIfCancellationRequested();
                var fields = new Dictionary<string, Evidence>(shared, StringComparer.OrdinalIgnoreCase);
                Add(fields, section.Breadcrumb, 6, "Parent");
                Add(fields, section.Heading, 8, "Heading");
                Add(fields, document.Content.Substring(section.Start, section.Length), 2, "Body", section.Start);
                foreach (var (word, evidence) in fields)
                {
                    if (!terms.TryGetValue(word, out var postings)) terms[word] = postings = [];
                    postings.Add(new(section, evidence));
                }
            }
        }
    }

    /// <summary>
    /// Keeps exact punctuation for identifiers, also allowing a query for a component.
    /// </summary>
    private static void Add(Dictionary<string, Evidence> fields, string? text, int weight, string field, int start = -1)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        foreach (System.Text.RegularExpressions.Match token in Tokens().Matches(text))
        {
            var word = token.Value;
            var position = start < 0 ? -1 : start + token.Index;
            var code = start >= 0 && (word.Any(char.IsDigit) || word.Length > 2 && word.All(char.IsUpper));
            Record(word, new(code ? 8 : weight, code ? "Identifier" : field, position));
            if (word.Any(c => !char.IsLetterOrDigit(c)))
                foreach (var part in Components().Split(word))
                    Record(part, new(weight, field, position));
        }

        void Record(string key, Evidence evidence)
        {
            if (evidence.Weight > fields.GetValueOrDefault(key).Weight) fields[key] = evidence;
        }
    }

    /// <summary>
    /// Ranks by coverage, then matching fields. Filter-only queries return one row per document.
    /// </summary>
    public IEnumerable<DocumentationSearchResult> Find(string query, DocumentationFilter filter)
    {
        query = query.Trim();
        if (query.Length == 0 && !filter.HasHardware && string.IsNullOrWhiteSpace(filter.Project))
            throw new ArgumentException("Provide a query or a metadata filter.");
        var all = Tokens().Matches(query).Select(t => t.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToArray();
        var words = all.Where(term => !Stop.Contains(term)).ToArray();
        if (words.Length == 0) words = all;
        var matches = new Dictionary<DocumentationSection, (DocumentationEntry Doc, Match Evidence)>(
            ReferenceEqualityComparer.Instance);
        foreach (var (document, terms) in _documents)
        {
            if (!filter.Allows(document.Metadata)) continue;
            if (query.Length == 0)
            {
                matches[document.Sections[0]] = (document, new Match { Fields = { "Metadata" } });
                continue;
            }
            foreach (var word in words)
            {
                if (!terms.TryGetValue(word, out var postings)) continue;
                foreach (var (section, evidence) in postings)
                {
                    if (!matches.TryGetValue(section, out var hit)) matches[section] = hit = (document, new());
                    var match = hit.Evidence;
                    match.Score += evidence.Weight;
                    match.Count++;
                    match.Fields.Add(evidence.Field);
                    if (evidence.Position >= 0 && match.Position < 0) match.Position = evidence.Position;
                }
            }
        }

        return matches.Where(pair => pair.Value.Evidence.Count * 2 >= words.Length)
            .Select(pair =>
            {
                var section = pair.Key;
                var (doc, match) = pair.Value;
                var metadata = doc.Metadata;
                var score = match.Score + match.Count * 20;
                if (metadata is HardwareMetadata hw && hw.Models.Contains(query, StringComparer.OrdinalIgnoreCase))
                    score += 1000;
                if (metadata.Title.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                    metadata.Aliases.Contains(query, StringComparer.OrdinalIgnoreCase)) score += 800;
                if (section.Heading.Equals(query, StringComparison.OrdinalIgnoreCase)) score += 100;
                var length = Math.Min(300, section.Length);
                var start = Math.Clamp(match.Position - 90, section.Start, section.Start + section.Length - length);
                return new DocumentationSearchResult(doc, section, doc.Content.Substring(start, length).Trim(),
                    [.. match.Fields], score);
            })
            .OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Document.Id, StringComparer.Ordinal)
            .ThenBy(hit => hit.Section.Start);
    }

    /// <summary>
    /// Recognizes model numbers, dotted versions and command identifiers.
    /// </summary>
    [GeneratedRegex(@"[\p{L}\p{N}]+(?:[-_.:/][\p{L}\p{N}]+)*")]
    private static partial Regex Tokens();

    /// <summary>
    /// Splits identifiers for partial word matches.
    /// </summary>
    [GeneratedRegex(@"[-_.:/]")]
    private static partial Regex Components();
}
