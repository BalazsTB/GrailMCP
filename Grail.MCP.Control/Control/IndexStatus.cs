using System.Text.Json.Serialization;

namespace Grail.MCP.Control;

/// <summary>
/// Visibility of the shared index to new requests.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<IndexState>))]
public enum IndexState { Initializing, Ready, Dirty, Refreshing, Failed, Stopping }

/// <summary>
/// Read-only health of the current build and most recently published snapshot.
/// </summary>
public sealed record IndexStatus(
    IndexState State, string? Revision = null, DateTimeOffset? IndexedAt = null,
    long AgeSeconds = 0, int ProjectCount = 0, int DocumentCount = 0, int SymbolCount = 0,
    int PendingChanges = 0, string? RefreshType = null, double LastRefreshDurationMs = 0,
    int WarningCount = 0, int ErrorCount = 0, string? LastError = null,
    int InternalSymbolCount = 0, int PrivateSymbolCount = 0, int RelationshipCount = 0,
    int SearchDocumentCount = 0, double ExtractionMs = 0, int UnresolvedCallCount = 0,
    int GeneralDocumentationCount = 0, int HardwareManualCount = 0, int DocumentationSectionCount = 0,
    int DocumentationLinkCount = 0, int UnresolvedDocumentationLinkCount = 0, int DocumentationWarningCount = 0)
{
    public bool IsStale => State != IndexState.Ready;
    public bool HasWarnings => WarningCount > 0 || ErrorCount > 0;
}
