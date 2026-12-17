using System.ComponentModel;
using Grail.MCP.Documentation.Indexing;
using Grail.MCP.Documentation.Models;
using Grail.MCP.Documentation.Search;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Grail.MCP.Tools.CSharp;

/// <summary>
/// Documentation discovery shares the same revision gate as C# navigation.
/// </summary>
public sealed partial class LibraryTools
{
    /// <summary>
    /// Pages matching Markdown sections and reports the original manual's provenance.
    /// </summary>
    private static object SearchDocuments(DocumentationIndex docs, string query, string kind,
        DocumentationFilter filter, int limit, int offset, bool explain)
    {
        filter = filter with
        {
            Kind = kind.ToLowerInvariant() switch
            {
                "hardware" => DocumentationKind.Hardware,
                "general" => DocumentationKind.General,
                _ => null
            }
        };
        if (filter.Kind == DocumentationKind.General && filter.HasHardware)
            throw new ArgumentException("Hardware filters cannot be used with general documentation.");
        var hits = docs.Search.Find(query, filter).ToArray();
        var page = hits.Skip(offset).Take(Math.Clamp(limit, 1, 50)).ToArray();
        return new
        {
            totalMatches = hits.Length, offset,
            nextOffset = offset + page.Length < hits.Length ? offset + page.Length : (int?)null,
            results = page.Select(hit =>
            {
                var metadata = hit.Document.Metadata;
                var hardware = metadata as HardwareMetadata;
                return new
                {
                    hit.Document.Id, metadata.Kind, metadata.Title, metadata.Projects,
                    section = hit.Section.Id, hit.Section.Heading, hit.Section.Breadcrumb,
                    hit.Excerpt, matchedOn = explain ? hit.MatchedOn : null,
                    manufacturer = hardware?.Manufacturer, models = hardware?.Models, category = hardware?.Category,
                    protocols = hardware?.Protocols, firmware = hardware?.Firmware,
                    documentRevision = hardware?.DocumentRevision, source = hardware?.Source
                };
            })
        };
    }

    /// <summary>
    /// Reads captured Markdown only. File paths and source references are never opened by the tool.
    /// </summary>
    [McpServerTool(Name = "read_context", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Read a general note or hardware manual from search_library. Use its id and optional section. Follow next for more content.")]
    public Task<CallToolResult> ReadContext(
        [Description("Indexed document ID returned by search_library.")] string id,
        [Description("Optional section ID from the search result.")] string? section = null,
        [Description("One-based part of the document or section.")] int part = 1,
        [Description("Require the discovery revision.")] string? expectedRevision = null,
        [Description("Visibility of linked symbols: public, internal or all.")] string scope = "public",
        [Description("Restrict linked symbols to a project or assembly.")] string? project = null,
        [Description("Include linked symbols in test projects.")] bool includeTests = true,
        CancellationToken cancellationToken = default) =>
        RunSnapshotAsync((index, docs, revision) =>
        {
            if (!docs.Documents.TryGetValue(id, out var entry))
                return new ErrorResult("Unknown document ID. Search documentation again.");
            var (content, more) = entry.Read(section, part);
            return new
            {
                entry.Id, entry.Metadata, section, part, content,
                symbols = docs.Symbols(id).SelectMany(index.ResolveSymbols).Select(SymbolViews.Brief),
                next = more ? new { entry.Id, section, part = part + 1, scope, project, includeTests, expectedRevision = revision } : null
            };
        }, expectedRevision, scope, project, includeTests, cancellationToken);
}
