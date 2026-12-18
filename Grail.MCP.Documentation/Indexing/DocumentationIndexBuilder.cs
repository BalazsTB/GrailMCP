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
        var warnings = files.Files.Values.Select(input => input.Warning).OfType<DocumentationWarning>().ToList();
        var documents = new List<DocumentationEntry>();
        var links = new List<DocumentationLink>();
        var unresolved = 0;
        foreach (var group in files.Files.Where(pair => pair.Value.Entry is not null)
            .GroupBy(pair => pair.Value.Entry!.Id, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (group.Count() != 1)
            {
                warnings.Add(new(string.Join(", ", group.Select(p => p.Key).Order(StringComparer.Ordinal)),
                    $"Duplicate documentation ID {group.Key}.", "Rename one file or change its relative folder."));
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
                    warnings.Add(new(group.First().Key, $"Missing or ambiguous C# link: {reference}",
                        "Check the symbols list. Use an exact, project-qualified ID from get_symbol for ambiguous links."));
                }
            }
        }
        return new(documents, links.Distinct().ToArray(), unresolved, warnings, token, previous);
    }
}
