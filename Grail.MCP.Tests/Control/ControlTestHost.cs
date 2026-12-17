using Grail.MCP.Hosting;
using Microsoft.Extensions.Hosting;

namespace Grail.MCP.Tests.Control;

/// <summary>
/// Runs the real HTTP and pipe listeners in an isolated child process for dashboard lifecycle tests.
/// </summary>
internal static class ControlTestHost
{
    /// <summary>
    /// Uses a test-specific pipe and an ephemeral loopback port independently of the installed server.
    /// </summary>
    public static async Task<int> Main(string[] args)
    {
        if (args is not ["--control-fixture", var pipe, var project]) return 2;
        await using var app = LocalServer.Create(project, 0, pipe);
        await app.StartAsync();
        await app.WaitForShutdownAsync();
        return 0;
    }
}
