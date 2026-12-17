namespace Grail.MCP.Control;

/// <summary>
/// Identifies one server lifetime and carries its cumulative request measurements.
/// </summary>
public sealed record ServerStatus(Guid Instance, int Pid, bool Stopping, long Completed, int Active,
    double MeanMilliseconds, double MaxMilliseconds, IndexStatus? Index = null);
