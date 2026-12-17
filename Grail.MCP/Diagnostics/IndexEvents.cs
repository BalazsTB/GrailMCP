using System.Diagnostics.Tracing;

namespace Grail.MCP.Diagnostics;

/// <summary>
/// Emits one consistent index reading per diagnostics sample without high-cardinality meter tags.
/// </summary>
[EventSource(Name = RequestInstruments.IndexProvider)]
internal sealed class IndexEvents : EventSource
{
    public static readonly IndexEvents Log = new();

    /// <summary>
    /// Publishes the same index status as the local control pipe.
    /// </summary>
    [Event(1, Level = EventLevel.Informational)]
    public void Snapshot(string json) => WriteEvent(1, json);
}
