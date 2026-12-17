using Grail.MCP.Documentation.Models;
using Grail.MCP.Documentation.Relationships;

namespace Grail.MCP.Documentation.Indexing;

/// <summary>
/// Builds a consistent document collection and resolves links against the candidate C# index.
/// </summary>
public static class DocumentationIndexBuilder
{
    /// <summary>
    /// Excludes all conflicting IDs. Missing or ambiguous symbols leave the rest of the note available.
    /// </summary>
    public static DocumentationIndex Build(DocumentationFiles files, Func<string, string?> resolve,
        CancellationToken token, DocumentationIndex? previous = null)
    {
        var warnings = files.Files.Values.Select(input => input.Warning).OfType<string>().ToList();
        var documents = new List<DocumentationEntry>();
        var links = new List<DocumentationLink>();
        var unresolved = 0;
        foreach (var group in files.Files.Where(pair => pair.Value.Entry is not null)
            .GroupBy(pair => pair.Value.Entry!.Id, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (group.Count() != 1)
            {
                warnings.Add($"Duplicate documentation ID {group.Key}: {string.Join(", ", group.Select(p => p.Key))}");
                continue;
            }
            var entry = group.First().Value.Entry!;
            documents.Add(entry);
            foreach (var reference in entry.Metadata.Symbols)
            {
                if (resolve(reference) is { } symbol) links.Add(new(entry.Id, symbol));
                else
                {
                    unresolved++;
                    warnings.Add($"Missing or ambiguous C# link in {entry.Id}: {reference}");
                }
            }
        }
        return new(documents, links.Distinct().ToArray(), unresolved, warnings, token, previous);
    }
}
