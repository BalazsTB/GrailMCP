using System.IO.Pipes;
using System.Net;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Grail.MCP.Control;
using Grail.MCP.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Client;
using ModelContextProtocol.Server;

namespace Grail.MCP.Tests.Control;

/// <summary>
/// Verifies the control pipe and shutdown against a real MCP request on an isolated HTTP listener.
/// </summary>
[Collection("HTTP server")]
public class ControlListenerTests
{
    /// <summary>
    /// A stale or disconnected dashboard cannot stop a replacement; the correct stop drains admitted work.
    /// </summary>
    [Fact]
    public async Task OwnerStopDrainsActiveToolAndRejectsNewRequests()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;
        var pipeName = "Grail.MCP.Tests." + Guid.NewGuid().ToString("N");
        var channel = new ControlChannel(pipeName);
        var fixture = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../Fixtures/SampleLibrary/SampleLibrary.csproj"));
        await using var app = LocalServer.Create(fixture, 0, pipeName);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tool = McpServerTool.Create(async (CancellationToken requestToken) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(requestToken);
            return "finished";
        }, new McpServerToolCreateOptions { Name = "pending_work" });
        app.Services.GetRequiredService<IOptions<HttpServerTransportOptions>>().Value.ConfigureSessionOptions =
            (_, options, _) => { options.ToolCollection!.Add(tool); return Task.CompletedTask; };
        await app.StartAsync(token);
        try
        {
            using (var abandoned = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await abandoned.ConnectAsync(token);
                if (OperatingSystem.IsWindows()) AssertLocalOwner(abandoned);
            }
            var status = await channel.RequestAsync(Guid.NewGuid(), token);
            Assert.NotNull(status);
            Assert.False(status.Stopping);
            Assert.NotNull(status.Index);
            var uri = new Uri(new Uri(app.Urls.Single()), "/mcp");
            await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
            { Endpoint = uri, TransportMode = HttpTransportMode.StreamableHttp }), cancellationToken: token);
            var pending = client.CallToolAsync("pending_work", cancellationToken: token).AsTask();
            await entered.Task.WaitAsync(token);
            var ack = await channel.RequestAsync(status.Instance, token);
            Assert.True(ack!.Stopping);
            Assert.True(ack.Active > 0);
            Assert.True((await channel.RequestAsync(Guid.Empty, token))!.Stopping);
            Assert.False(app.Lifetime.ApplicationStopping.IsCancellationRequested);
            using var http = new HttpClient();
            using var refused = await http.GetAsync(uri, token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            release.SetResult();
            Assert.NotEqual(true, (await pending).IsError);
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = app.Lifetime.ApplicationStopping.Register(() => stopped.TrySetResult());
            await stopped.Task.WaitAsync(token);
        }
        finally
        {
            release.TrySetResult();
            await app.StopAsync();
        }
        Assert.Null(await channel.RequestAsync(Guid.Empty, token));
    }

    /// <summary>
    /// Inspects the effective ACL of a connected pipe.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void AssertLocalOwner(NamedPipeClientStream pipe)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var acl = pipe.GetAccessControl();
        Assert.Equal(identity.User, acl.GetOwner(typeof(SecurityIdentifier)));
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToArray();
        Assert.All(rules.Where(r => r.AccessControlType == AccessControlType.Allow),
            r => Assert.Equal(identity.User, r.IdentityReference));
        Assert.Contains(rules, r => r.AccessControlType == AccessControlType.Deny &&
            r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.NetworkSid, null)));
    }
}
