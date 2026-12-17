using Grail.MCP.Control;
using Grail.MCP.Indexing.Monitoring;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Grail.MCP.Indexing.Refresh;

/// <summary>
/// Runs one shared build at a time after HTTP startup. Client cancellation never owns this loop.
/// </summary>
public sealed class IndexRefreshCoordinator(IndexProvider provider, IndexSnapshotBuilder builder,
    IndexChangeMonitor monitor, IndexOptions options, TimeProvider clock, IHostApplicationLifetime lifetime,
    ILogger<IndexRefreshCoordinator> logger) : BackgroundService
{
    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lifetime.ApplicationStopping);
        var token = stop.Token;
        using var registration = token.Register(provider.Stop);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var ready = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(token);
        monitor.Watch(new InputManifest(options.SolutionPath));
        var reconciliation = ReconcileAsync(token);
        var failures = 0;
        long failedGeneration = -1;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var retry = options.RetryDelays[Math.Clamp(failures - 1, 0, options.RetryDelays.Count - 1)];
                var batch = await provider.BeginAsync(retry, token);
                if (batch.Generation != failedGeneration) failures = 0;
                try
                {
                    logger.LogInformation("Indexing generation {Generation}, {Count} pending inputs.",
                        batch.Generation, batch.Paths.Length);
                    if (!await builder.BuildAsync(batch.Generation, batch.Full, batch.Paths, token))
                    {
                        logger.LogInformation("Discarded superseded generation {Generation}.", batch.Generation);
                        continue;
                    }
                    if (failures > 0) logger.LogInformation("Index recovered after {Count} failures.", failures);
                    failures = 0;
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    failedGeneration = batch.Generation;
                    failures++;
                    provider.Fail(batch.Generation, ex);
                    logger.LogError(ex, "Index attempt failed. Automatic recovery scheduled.");
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            await stop.CancelAsync();
            await reconciliation;
            monitor.Dispose();
        }
    }

    /// <summary>
    /// Detects missed events without scheduling overlapping builds.
    /// </summary>
    private async Task ReconcileAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(options.ReconcileInterval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                if (provider.Status.State != IndexState.Ready) continue;
                try { builder.Reconcile(token); }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Input reconciliation failed. Scheduling reload.");
                    provider.Invalidate(options.SolutionPath, true);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
