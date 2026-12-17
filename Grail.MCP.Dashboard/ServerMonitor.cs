using System.Diagnostics;
using System.Diagnostics.Tracing;
using Grail.MCP.Dashboard.Rendering;
using Grail.MCP.Diagnostics;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Spectre.Console;

namespace Grail.MCP.Dashboard;

/// <summary>
/// Attaches the dashboard to a running server's diagnostics stream.
/// </summary>
internal static class ServerMonitor
{
    /// <summary>
    /// Displays one reading or animates live readings until the server exits or monitoring is cancelled.
    /// </summary>
    public static async Task RunAsync(Process server, bool once, CancellationToken cancellationToken)
    {
        var clientId = Guid.NewGuid().ToString();
        var provider = new EventPipeProvider(RequestReadings.Provider, EventLevel.Informational, keywords: 0x2,
            arguments: new Dictionary<string, string>
            {
                ["SessionId"] = "SHARED",
                ["ClientId"] = clientId,
                ["Metrics"] = $"{RequestInstruments.Meter};{RequestReadings.SdkMeter}\\mcp.server.operation.duration",
                ["RefreshInterval"] = "1",
                ["MaxHistograms"] = "128",
            });

        var client = new DiagnosticsClient(server.Id);
        using var attach = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attach.CancelAfter(TimeSpan.FromSeconds(10));
        using var session = await client.StartEventPipeSessionAsync(
            new[] { provider, new EventPipeProvider(RequestInstruments.IndexProvider, EventLevel.Informational) }, requestRundown: false, circularBufferMB: 4, attach.Token);
        using var events = new EventPipeEventSource(session.EventStream);
        var readings = new RequestReadings(clientId);
        events.Dynamic.All += readings.Receive;
        var display = new ServerDisplay(server);
        var pump = Task.Run(events.Process);
        try
        {
            var first = await Task.WhenAny(readings.Ready, pump).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            if (first == pump)
            {
                await pump;
                throw new InvalidOperationException("The server closed the diagnostics connection before its first sample.");
            }

            var metrics = display.SampleMetrics(readings.Latest);
            if (once)
            {
                AnsiConsole.Write(display.Render(metrics));
                return;
            }

            var animation = Stopwatch.StartNew();
            var lastSample = TimeSpan.Zero;
            await AnsiConsole.Live(display.Render(metrics, TimeSpan.Zero)).StartAsync(async context =>
            {
                while (true)
                {
                    await Task.Delay(SpinningGrail.FrameInterval, cancellationToken);
                    if (pump.IsCompleted || server.HasExited) break;
                    var elapsed = animation.Elapsed;
                    if (elapsed - lastSample >= TimeSpan.FromSeconds(1))
                    {
                        metrics = display.SampleMetrics(readings.Latest);
                        lastSample = elapsed;
                    }
                    context.UpdateTarget(display.Render(metrics, elapsed));
                }
            });
        }
        finally
        {
            if (!server.HasExited)
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { await session.StopAsync(stop.Token); }
                catch (Exception e) when (e is DiagnosticsClientException or IOException or OperationCanceledException)
                {
                    session.Dispose(); // Release the event stream if the process disappeared during detach.
                }
            }
            await pump.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
