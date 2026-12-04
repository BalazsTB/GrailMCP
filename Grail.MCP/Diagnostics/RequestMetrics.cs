using System.Diagnostics;
using System.Diagnostics.Metrics;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Grail.MCP.Diagnostics;

internal sealed class RequestMetrics : IDisposable
{
    private readonly Meter _meter = new(RequestInstruments.Meter);
    private readonly Lock _gate = new();
    private long _completed;
    private int _active;
    private double _totalMs;
    private double _maxMs;

    public RequestMetrics()
    {
        _meter.CreateObservableCounter(RequestInstruments.Completed, () => { lock (_gate) return _completed; });
        _meter.CreateObservableGauge(RequestInstruments.Active, () => Volatile.Read(ref _active));
        _meter.CreateObservableGauge(RequestInstruments.MeanDuration, () =>
        {
            lock (_gate) return _completed == 0 ? 0 : _totalMs / _completed;
        }, "ms");
        _meter.CreateObservableGauge(RequestInstruments.MaxDuration, () => { lock (_gate) return _maxMs; }, "ms");
    }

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

    public void Dispose() => _meter.Dispose();
}
