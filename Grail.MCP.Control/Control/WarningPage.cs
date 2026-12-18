namespace Grail.MCP.Control;

/// <summary>
/// One publication diagnostic, with an optional one-based source location and corrective action.
/// </summary>
public sealed record IndexIssue(string Source, string Message, string? File = null, int? Line = null,
    int? Column = null, string? Code = null, string? Suggestion = null, bool IsError = false);

/// <summary>
/// A bounded view of the latest published warnings and errors for the local operator.
/// </summary>
public sealed record WarningPage(string? Revision, IndexState State, int Offset, int Total,
    IndexIssue[] Items, string? LastError)
{
    public const int Size = 8;
}
