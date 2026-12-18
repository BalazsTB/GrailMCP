using System.Collections.Immutable;
using Grail.MCP.Control;
using Grail.MCP.Documentation.Indexing;
using Grail.MCP.Indexing.CSharp;

namespace Grail.MCP.Indexing.Snapshots;

/// <summary>
/// Publication unit for a discovery request. The index owns each declaration's immutable source text.
/// </summary>
public sealed record IndexSnapshot(string Revision, DateTimeOffset CreatedAtUtc, LibraryIndex Index,
    int ProjectCount, int DocumentCount, int WarningCount, int ErrorCount, TimeSpan BuildDuration, double ExtractionMs = 0)
{
    public DocumentationIndex Documentation { get; init; } = DocumentationIndex.Empty;
    public ImmutableArray<IndexIssue> Issues { get; init; } = [];
    public bool HasWarnings => WarningCount > 0 || ErrorCount > 0;
}
