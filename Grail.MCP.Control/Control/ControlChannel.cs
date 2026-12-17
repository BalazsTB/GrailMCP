using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace Grail.MCP.Control;

/// <summary>
/// Exchanges a fixed-size command and a JSON status reply on the local account's pipe.
/// </summary>
public sealed class ControlChannel(string name = ControlChannel.Name)
{
    public const string Name = "Grail.MCP.Control.v1";

    /// <summary>
    /// A zero instance queries status. A nonzero instance requests shutdown of precisely that server lifetime.
    /// </summary>
    public async Task<ServerStatus?> RequestAsync(Guid instance, CancellationToken token)
    {
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        try { await pipe.ConnectAsync(250, token); }
        catch (TimeoutException) { return null; }
        using var exchange = CancellationTokenSource.CreateLinkedTokenSource(token);
        exchange.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await pipe.WriteAsync(instance.ToByteArray(), exchange.Token);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            var reply = await reader.ReadLineAsync(exchange.Token) ?? throw new EndOfStreamException();
            var status = JsonSerializer.Deserialize<ServerStatus>(reply)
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
