using System.ComponentModel;
using System.Diagnostics;
using Grail.MCP.Dashboard;
using Grail.MCP.Dashboard.Control;
using Microsoft.Diagnostics.NETCore.Client;

const string usage = "Usage: Grail.MCP.Dashboard [--pid <server-pid>] [--once] | --warnings";
var warnings = false;
int? pid = null;
var once = Console.IsOutputRedirected || Console.IsInputRedirected;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--help" or "-h":
            Console.WriteLine(usage);
            Console.WriteLine("Opens the Windows control panel. --pid monitors a specific process. --once prints one reading. --warnings lists current index diagnostics.");
            return 0;
        case "--warnings":
            warnings = true;
            break;
        case "--once":
            once = true;
            break;
        case "--pid" when pid is null && i + 1 < args.Length && int.TryParse(args[i + 1], out var value) && value > 0:
            pid = value;
            i++;
            break;
        default:
            Console.Error.WriteLine(usage);
            return 2;
    }
}

using var stopping = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopping.Cancel(); };
try
{
    if (warnings)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine(usage);
            return 2;
        }
        await WarningViewer.PrintAsync(new Grail.MCP.Control.ControlChannel(), Spectre.Console.AnsiConsole.Console, stopping.Token);
        return 0;
    }
    if (OperatingSystem.IsWindows() && pid is null && !once)
    {
        using var panel = new ControlPanel();
        await panel.RunAsync(stopping.Token);
        return 0;
    }
    if (pid is null)
    {
        var candidates = ServerDiscovery.Find();
        if (once && candidates.Count == 0)
        {
            Console.WriteLine("Grail.MCP  Stopped");
            return 0;
        }
        if (candidates.Count != 1)
        {
            Console.Error.WriteLine(candidates.Count == 0
                ? "No Grail.MCP server found. Start the Grail.MCP scheduled task or launch the server executable."
                : $"Several Grail.MCP servers are running. Use --pid with one of: {string.Join(", ", candidates)}.");
            return 1;
        }
        pid = candidates.Min;
    }

    using var server = Process.GetProcessById(pid.Value);
    await ServerMonitor.RunAsync(server, once, stopping.Token);
    return 0;
}
catch (OperationCanceledException) when (stopping.IsCancellationRequested) { return 0; }
catch (Exception e) when (e is TimeoutException or OperationCanceledException)
{
    Console.Error.WriteLine(warnings ? "No response from the warning viewer control channel." : $"No MCP metrics received from PID {pid}. Check the server PID and that .NET diagnostics are enabled.");
    return 1;
}
catch (Exception e) when (e is ArgumentException or InvalidOperationException or DiagnosticsClientException or IOException or UnauthorizedAccessException or Win32Exception)
{
    Console.Error.WriteLine(warnings ? $"Cannot read warnings: {e.Message}" : $"Could not monitor PID {pid}: {e.Message}");
    return 1;
}
