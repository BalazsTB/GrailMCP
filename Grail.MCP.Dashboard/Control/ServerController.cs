using System.Diagnostics;
using Grail.MCP.Control;

namespace Grail.MCP.Dashboard.Control;

/// <summary>
/// Selects how to start the local server.
/// </summary>
internal enum ServerStartMethod { ScheduledTask, Executable }

/// <summary>
/// Coordinates direct or scheduled starts and graceful stops against a specific server lifetime.
/// </summary>
internal sealed class ServerController(ControlChannel channel, Func<bool> startTaskIfIdle, Action checkTask,
    ProcessStartInfo executable)
{
    private (Guid Instance, ServerStartMethod Method)? _lastStart;

    /// <summary>
    /// Returns the start method used by this dashboard for the specified server lifetime.
    /// </summary>
    public ServerStartMethod? GetStartMethod(ServerStatus target) =>
        _lastStart is { } start && start.Instance == target.Instance ? start.Method : null;

    /// <summary>
    /// Reuses an existing server or issues one launch and waits for the control channel to report readiness.
    /// </summary>
    public async Task StartAsync(ServerStartMethod method, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var taskLaunched = false;
        Process? child = null;
        try
        {
            while (true)
            {
                var status = await channel.RequestAsync(Guid.Empty, timeout.Token);
                if (status is { Stopping: false })
                {
                    if (taskLaunched || child?.Id == status.Pid) _lastStart = (status.Instance, method);
                    return;
                }
                if (status is null && method == ServerStartMethod.Executable)
                {
                    child ??= ServerExecutable.Start(executable);
                    if (child.HasExited && child.ExitCode != 0)
                        throw new InvalidOperationException($"Grail.MCP.exe exited with code {child.ExitCode} during startup. Check the saved project or solution path.");
                }
                else if (status is null && !taskLaunched)
                {
                    taskLaunched = startTaskIfIdle();
                }
                await Task.Delay(300, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            var hint = method == ServerStartMethod.Executable
                ? $"Check the saved library path and the executable at {executable.FileName}."
                : "Check the saved library path and the Grail.MCP task's last result.";
            throw new TimeoutException($"Grail did not become available. {hint}");
        }
        finally { child?.Dispose(); }
    }

    /// <summary>
    /// Waits for the acknowledged process to exit and for its singleton guard to be released.
    /// </summary>
    public async Task StopAsync(ServerStatus target, CancellationToken token)
    {
        using var process = Process.GetProcessById(target.Pid);
        _ = process.SafeHandle; // Pin this process before addressing its unique instance on the pipe.
        var reply = await channel.RequestAsync(target.Instance, token);
        if (reply?.Instance != target.Instance || !reply.Stopping)
            throw new InvalidOperationException("The server changed before the stop request. Check its current state.");
        await process.WaitForExitAsync(token);
    }

    /// <summary>
    /// Checks the selected launch method before taking the current server offline, then waits for its replacement.
    /// </summary>
    public async Task RestartAsync(ServerStatus target, ServerStartMethod method, CancellationToken token)
    {
        if (method == ServerStartMethod.Executable) ServerExecutable.CheckAvailable(executable);
        else checkTask();
        await StopAsync(target, token);
        await StartAsync(method, token);
    }
}
