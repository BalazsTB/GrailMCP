using System.Buffers.Binary;
using System.IO.Pipes;
using Grail.MCP.Control;
using Grail.MCP.Indexing.Refresh;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Grail.MCP.Diagnostics;

namespace Grail.MCP.Hosting;

/// <summary>
/// Serves local status and graceful shutdown for this process, including manual launches.
/// </summary>
internal sealed class ControlListener(string name, RequestMetrics metrics, RequestDrain drain, IndexProvider index,
    IHostApplicationLifetime lifetime, ILogger<ControlListener> logger) : BackgroundService
{
    private readonly Guid _instance = Guid.NewGuid();

    /// <summary>
    /// Keeps one pipe instance open and serves short, bounded exchanges after HTTP startup.
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(stoppingToken);
        using var pipe = CreatePipe(name);
        while (!stoppingToken.IsCancellationRequested)
        {
            await pipe.WaitForConnectionAsync(stoppingToken);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                await ReplyAsync(pipe, timeout.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                logger.LogDebug(ex, "Local control client disconnected.");
            }
            finally { pipe.Disconnect(); }
        }
    }

    /// <summary>
    /// Acknowledges the targeted lifetime before stopping, including if the requesting client disconnects.
    /// </summary>
    private async Task ReplyAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        var command = new byte[16];
        await pipe.ReadExactlyAsync(command, token);
        var operation = new Guid(command);
        var stop = operation == _instance;
        try
        {
            string reply;
            if (operation == ControlChannel.WarningsCommand)
            {
                await pipe.ReadExactlyAsync(command.AsMemory(0, sizeof(int)), token);
                reply = JsonSerializer.Serialize(index.GetWarnings(BinaryPrimitives.ReadInt32LittleEndian(command)));
            }
            else reply = JsonSerializer.Serialize(metrics.Snapshot(_instance, stop || drain.Stopping));
            using var writer = new StreamWriter(pipe, leaveOpen: true);
            await writer.WriteLineAsync(reply.AsMemory(), token);
            await writer.FlushAsync(token);
            // DisconnectNamedPipe discards unread bytes. Wait for the client to consume this reply.
            await pipe.ReadExactlyAsync(command.AsMemory(0, 1), token);
        }
        finally { if (stop) drain.RequestStop(); }
    }

    /// <summary>
    /// Restricts access to the owning user and denies Windows network logons, including the owner's.
    /// </summary>
    private static NamedPipeServerStream CreatePipe(string name)
    {
        if (!OperatingSystem.IsWindows())
            return new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User!;
        var security = new PipeSecurity();
        security.SetOwner(owner);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);
    }
}
