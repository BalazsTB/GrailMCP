using System.Diagnostics;
using System.Diagnostics.Metrics;
using Grail.MCP.Control;
using Grail.MCP.Indexing.Refresh;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Grail.MCP.Diagnostics;

/// <summary>
/// Samples request counters and the independent index lifecycle.
/// </summary>
internal sealed class RequestMetrics : IDisposable
{
    private readonly Meter _meter = new(RequestInstruments.Meter);
    private readonly Lock _gate = new();
    private long _completed;
    private int _active;
    private double _totalMs;
    private double _maxMs;

    private readonly IIndexSource _index;

    /// <summary>
    /// Registers lifetime request metrics and a dedicated index gauge.
    /// </summary>
    public RequestMetrics(IIndexSource index)
    {
        _index = index;
        _meter.CreateObservableGauge(RequestInstruments.IndexSymbols, () =>
        {
            var status = _index.Status;
            if (IndexEvents.Log.IsEnabled())
                IndexEvents.Log.Snapshot(JsonSerializer.Serialize(status));
            return status.SymbolCount;
        });
        _meter.CreateObservableCounter(RequestInstruments.Completed, () => { lock (_gate) return _completed; });
        _meter.CreateObservableGauge(RequestInstruments.Active, () => Volatile.Read(ref _active));
        _meter.CreateObservableGauge(RequestInstruments.MeanDuration, () =>
        {
            lock (_gate) return _completed == 0 ? 0 : _totalMs / _completed;
        }, "ms");
        _meter.CreateObservableGauge(RequestInstruments.MaxDuration, () => { lock (_gate) return _maxMs; }, "ms");
    }

    /// <summary>
    /// Times completed JSON-RPC requests independently of refresh work.
    /// </summary>
    public McpMessageHandler Measure(McpMessageHandler next) => async (context, cancellationToken) =>
    {
        if (context.JsonRpcMessage is not JsonRpcRequest)
        {
            await next(context, cancellationToken);
            return;
        }

        var start = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref _active);
        try
        {
            await next(context, cancellationToken);
        }
        finally
        {
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            lock (_gate)
            {
                _completed++;
                _totalMs += elapsedMs;
                _maxMs = Math.Max(_maxMs, elapsedMs);
            }
            Interlocked.Decrement(ref _active);
        }
    };

    /// <inheritdoc/>
    public void Dispose() => _meter.Dispose();

    /// <summary>
    /// Samples the same lifetime counters the diagnostics viewer reads through EventPipe.
    /// </summary>
    public ServerStatus Snapshot(Guid instance, bool stopping)
    {
        lock (_gate)
            return new(instance, Environment.ProcessId, stopping, _completed, Volatile.Read(ref _active),
                _completed == 0 ? 0 : _totalMs / _completed, _maxMs, _index.Status);
    }
}
