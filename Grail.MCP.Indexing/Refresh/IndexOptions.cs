using Grail.MCP.Documentation.Configuration;

namespace Grail.MCP.Indexing.Refresh;

/// <summary>
/// Timing policy for a single configured library.
/// </summary>
public sealed record IndexOptions(string SolutionPath, TimeSpan WaitTimeout)
{
    public DocumentationOptions Documentation { get; init; } = DocumentationOptions.Empty;
    public TimeSpan Debounce { get; init; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan MaxBatchDelay { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan ReconcileInterval { get; init; } = TimeSpan.FromSeconds(60);
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60)];
}
