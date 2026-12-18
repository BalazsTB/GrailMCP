using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace Grail.MCP.Control;

/// <summary>
/// Exchanges status, stop and diagnostic requests on the local account's pipe.
/// </summary>
public sealed class ControlChannel(string name = ControlChannel.Name)
{
    public const string Name = "Grail.MCP.Control.v1";
    // A reserved non-v4 identifier cannot be a randomly generated server instance.
    public static readonly Guid WarningsCommand = new("00000000-0000-0000-0000-000000000001");

    /// <summary>
    /// Requests one diagnostic page over the same owner-only channel used for status.
    /// </summary>
    public async Task<WarningPage?> ReadWarningsAsync(int offset, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        var command = new byte[20];
        WarningsCommand.TryWriteBytes(command);
        BinaryPrimitives.WriteInt32LittleEndian(command.AsSpan(16), offset);
        var page = await ExchangeAsync<WarningPage>(command, token);
        if (page is { Items: null }) throw new InvalidDataException("This server does not support the warning viewer.");
        return page;
    }

    /// <summary>
    /// A zero instance queries status. A nonzero instance requests shutdown of precisely that server lifetime.
    /// </summary>
    public Task<ServerStatus?> RequestAsync(Guid instance, CancellationToken token) =>
        ExchangeAsync<ServerStatus>(instance.ToByteArray(), token);

    /// <summary>
    /// Acknowledges a complete reply before the listener disconnects the local pipe.
    /// </summary>
    private async Task<T?> ExchangeAsync<T>(byte[] command, CancellationToken token) where T : class
    {
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        try { await pipe.ConnectAsync(250, token); }
        catch (TimeoutException) { return null; }
        using var exchange = CancellationTokenSource.CreateLinkedTokenSource(token);
        exchange.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await pipe.WriteAsync(command, exchange.Token);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            var reply = await reader.ReadLineAsync(exchange.Token) ?? throw new EndOfStreamException();
            var status = JsonSerializer.Deserialize<T>(reply)
                ?? throw new InvalidDataException("Grail returned an empty control reply.");
            await pipe.WriteAsync(new byte[] { 1 }, exchange.Token);
            return status;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Grail did not reply to the control request.");
        }
    }
}
