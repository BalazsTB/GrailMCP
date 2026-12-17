using System.Globalization;
using Grail.MCP.Control;
using System.Text.Json;
using Grail.MCP.Diagnostics;
using Microsoft.Diagnostics.Tracing;

namespace Grail.MCP.Dashboard;

internal sealed record RequestReading(bool SinceStartup, long Completed, double MeanMs, int? Active, double? MaxMs, IndexStatus? Index = null);

// EventPipe calls Receive on one thread. Publish a complete, immutable reading to the display thread.
internal sealed class RequestReadings(string clientId)
{
    internal const string Provider = "System.Diagnostics.Metrics";
    internal const string SdkMeter = "Experimental.ModelContextProtocol";
    private const string OperationDuration = "mcp.server.operation.duration";
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private RequestReading? _latest;
    private IndexStatus? _index;
    private long? _lifetimeCompleted;
    private double _lifetimeMeanMs;
    private int _active;
    private double _maxMs;
    private bool _hasSdkMeter;
    private bool _histogramsLimited;
    private long _observed;
    private double _observedSeconds;

    public Task Ready => _ready.Task;
    public RequestReading Latest => Volatile.Read(ref _latest)!;

    public void Receive(TraceEvent data)
    {
        if (data.ProviderName == RequestInstruments.IndexProvider && (int)data.ID == 1)
        {
            _index = JsonSerializer.Deserialize<IndexStatus>((string)data.PayloadValue(0));
            return;
        }
        if (data.ProviderName != Provider) return;
        if ((data.EventName == "MultipleSessionsNotSupportedError" && (string?)data.PayloadByName("runningSessionId") != "SHARED") ||
            (data.EventName == "MultipleSessionsConfiguredIncorrectlyError" && (string?)data.PayloadByName("clientId") == clientId))
            throw new InvalidOperationException("Another metrics collector has incompatible settings for this server.");
        if ((string?)data.PayloadByName("sessionId") != "SHARED") return;

        switch (data.EventName)
        {
            case "Error":
                throw new InvalidOperationException((string?)data.PayloadByName("errorMessage"));
            case "TimeSeriesLimitReached":
            case "HistogramLimitReached":
                _histogramsLimited = true;
                break;
            case "BeginInstrumentReporting":
                if (IsSdkDuration(data)) _hasSdkMeter = true;
                break;
            case "CounterRateValuePublished" when IsServerMeter(data):
                if ((string?)data.PayloadByName("instrumentName") == RequestInstruments.Completed &&
                    long.TryParse((string?)data.PayloadByName("value"), CultureInfo.InvariantCulture, out var completed))
                    _lifetimeCompleted = completed;
                break;
            case "GaugeValuePublished" when IsServerMeter(data):
                if (!double.TryParse((string?)data.PayloadByName("lastValue"), CultureInfo.InvariantCulture, out var value)) break;
                switch ((string?)data.PayloadByName("instrumentName"))
                {
                    case RequestInstruments.MeanDuration: _lifetimeMeanMs = value; break;
                    case RequestInstruments.Active: _active = (int)value; break;
                    case RequestInstruments.MaxDuration: _maxMs = value; break;
                }
                break;
            case "HistogramValuePublished" when IsSdkDuration(data):
                _hasSdkMeter = true;
                if (!_lifetimeCompleted.HasValue && IsRequestSeries((string)data.PayloadByName("tags")))
                {
                    _observed += (int)data.PayloadByName("count");
                    _observedSeconds += (double)data.PayloadByName("sum");
                }
                break;
            case "Collection/Stop":
                if (_lifetimeCompleted is long count)
                    Publish(new(true, count, _lifetimeMeanMs, _active, _maxMs, _index));
                else if (_histogramsLimited)
                    throw new InvalidOperationException("The runtime reached its metrics series limit. The observed request total is incomplete.");
                else if (_hasSdkMeter)
                    Publish(new(false, _observed, _observed == 0 ? 0 : 1000 * _observedSeconds / _observed, null, null));
                break;
        }
    }

    private void Publish(RequestReading reading)
    {
        Volatile.Write(ref _latest, reading);
        _ready.TrySetResult();
    }

    private static bool IsServerMeter(TraceEvent data) => (string?)data.PayloadByName("meterName") == RequestInstruments.Meter;

    private static bool IsSdkDuration(TraceEvent data) =>
        (string?)data.PayloadByName("meterName") == SdkMeter && (string?)data.PayloadByName("instrumentName") == OperationDuration;

    private static bool IsRequestSeries(string tags)
    {
        const string prefix = "mcp.method.name=";
        foreach (var tag in tags.Split(','))
        {
            if (!tag.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var method = tag.AsSpan(prefix.Length);
            // The SDK emits unknownMethod for responses and errors, which have no method of their own.
            return !method.IsEmpty && !method.SequenceEqual("unknownMethod") && !method.StartsWith("notifications/", StringComparison.Ordinal);
        }
        return false;
    }
}
