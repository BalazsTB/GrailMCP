using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using System.Text.Json;
using Grail.MCP.Configuration;
using Grail.MCP.Control;
using Grail.MCP.Dashboard.Rendering;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Grail.MCP.Dashboard.Control;

/// <summary>
/// Keeps the interactive Windows dashboard open across server stops and process replacements.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ControlPanel : IDisposable
{
    private readonly ControlChannel _channel = new();
    private readonly ServerController _controller;
    private readonly Stopwatch _animation = Stopwatch.StartNew();
    private ServerStatus? _status;
    private Process? _process;
    private ServerDisplay? _display;
    private Table? _metrics;
    private bool _canStart;
    private string _state = "Connecting";
    private string? _notice;

    /// <summary>
    /// Locates the published server and the Windows sign-in task for the two start actions.
    /// </summary>
    public ControlPanel()
    {
        var task = new WindowsServerTask("Grail.MCP");
        _controller = new ServerController(_channel, task.StartIfIdle, task.CheckAvailable,
            ServerExecutable.Locate(AppContext.BaseDirectory));
    }

    /// <summary>
    /// Serializes operator actions and resumes live readings after each action or settings prompt.
    /// </summary>
    public async Task RunAsync(CancellationToken token)
    {
        while (true)
        {
            var key = await ReadActionAsync(token);
            if (key is ConsoleKey.Q or ConsoleKey.Escape) return;
            _notice = null;
            try
            {
                switch (key)
                {
                    case ConsoleKey.S:
                    case ConsoleKey.X:
                        var method = key == ConsoleKey.X ? ServerStartMethod.Executable : ServerStartMethod.ScheduledTask;
                        var message = key == ConsoleKey.X ? "Starting Grail.MCP.exe…" : "Starting the Grail.MCP task…";
                        await AnsiConsole.Status().StartAsync(message, _ => _controller.StartAsync(method, token));
                        break;
                    case ConsoleKey.T:
                        await AnsiConsole.Status().StartAsync("Stopping Grail.MCP · waiting for active requests…",
                            _ => _controller.StopAsync(_status!, token));
                        break;
                    case ConsoleKey.R:
                        await RestartAsync(token);
                        break;
                    case ConsoleKey.W:
                        await WarningViewer.ShowAsync(_channel, AnsiConsole.Console, token);
                        break;
                    case ConsoleKey.E:
                        var choice = await SettingsEditor.EditAsync(ServerSettings.Load(), _status is { Stopping: false },
                            AnsiConsole.Console, token);
                        if (choice != SettingsEditor.Result.Cancelled) _notice = "Settings saved for the next start.";
                        if (choice == SettingsEditor.Result.Restart && await RestartAsync(token))
                            _notice = "Server restarted with the saved settings.";
                        break;
                }
            }
            catch (Exception ex) when (IsControlError(ex))
            {
                _notice = _notice is null ? ex.Message : $"{_notice} {ex.Message}";
            }
        }
    }

    /// <summary>
    /// Reuses the launch method for this instance or lets the user choose before stopping an attached server.
    /// </summary>
    private async Task<bool> RestartAsync(CancellationToken token)
    {
        var target = _status!;
        var method = _controller.GetStartMethod(target) ?? await ChooseRestartMethodAsync(AnsiConsole.Console, token);
        if (method is null) return false;
        await AnsiConsole.Status().StartAsync("Restarting Grail.MCP · waiting for the old process to exit…",
            _ => _controller.RestartAsync(target, method.Value, token));
        return true;
    }

    /// <summary>
    /// Offers the two restart methods and a way to keep the current process running.
    /// </summary>
    internal static async Task<ServerStartMethod?> ChooseRestartMethodAsync(IAnsiConsole console, CancellationToken token)
    {
        const string direct = "Run Grail.MCP.exe directly";
        const string scheduled = "Run the Windows scheduled task";
        var choice = await console.PromptAsync(new SelectionPrompt<string>().Title("How should Grail restart?")
            .AddChoices(direct, scheduled, "Cancel"), token);
        return choice switch
        {
            direct => ServerStartMethod.Executable,
            scheduled => ServerStartMethod.ScheduledTask,
            _ => null,
        };
    }

    /// <summary>
    /// Samples once per second and animates between samples until an available shortcut is pressed.
    /// </summary>
    private async Task<ConsoleKey> ReadActionAsync(CancellationToken token)
    {
        await RefreshAsync(token);
        return await AnsiConsole.Live(Frame()).AutoClear(true).StartAsync(async live =>
        {
            live.Refresh();
            var lastSample = Stopwatch.GetTimestamp();
            while (true)
            {
                if (Console.KeyAvailable)
                {
                    var key = Console.ReadKey(intercept: true).Key;
                    if (key is ConsoleKey.Q or ConsoleKey.Escape or ConsoleKey.E ||
                        (key is ConsoleKey.S or ConsoleKey.X && _canStart) ||
                        (key is ConsoleKey.T or ConsoleKey.R or ConsoleKey.W && _status is { Stopping: false })) return key;
                }
                await Task.Delay(SpinningGrail.FrameInterval, token);
                var sample = Stopwatch.GetElapsedTime(lastSample) >= TimeSpan.FromSeconds(1);
                if (sample)
                {
                    await RefreshAsync(token);
                    lastSample = Stopwatch.GetTimestamp();
                }
                if (sample || _status is not null) live.UpdateTarget(Frame());
            }
        });
    }

    /// <summary>
    /// Uses the pipe's authenticated instance identity for commands and reopens process metrics on replacement.
    /// </summary>
    private async Task RefreshAsync(CancellationToken token)
    {
        _canStart = false;
        try
        {
            var current = await _channel.RequestAsync(Guid.Empty, token);
            if (current is null)
            {
                Detach();
                var occupied = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(ep =>
                    ep.Port == ServerSettings.McpPort && (ep.Address.Equals(IPAddress.Loopback) || ep.Address.Equals(IPAddress.Any)));
                _canStart = !occupied;
                _state = occupied ? "Endpoint in use · local control unavailable" : "Stopped";
                return;
            }
            if (_status?.Instance != current.Instance)
            {
                Detach();
                _process = Process.GetProcessById(current.Pid);
                _display = new ServerDisplay(_process);
                _animation.Restart();
            }
            _status = current;
            _state = current.Stopping ? "Stopping · waiting for active requests" : "Running";
            _metrics = _display!.SampleMetrics(new(true, current.Completed, current.MeanMilliseconds,
                current.Active, current.MaxMilliseconds, current.Index));
        }
        catch (Exception ex) when (IsControlError(ex))
        {
            Detach();
            _state = $"Control unavailable · {ex.Message}";
        }
    }

    /// <summary>
    /// Renders actions according to the selected server state and keeps live metrics visible while draining.
    /// </summary>
    private IRenderable Frame()
    {
        var shortcuts = new KeyHints();
        if (_canStart) shortcuts.Add("S", "Start task").Add("X", "Start EXE");
        else if (_status is { Stopping: false })
            shortcuts.Add("W", "Warnings").Add("T", "Stop").Add("R", "Restart");
        var body = _display is not null && _metrics is not null
            ? _display.Render(_metrics, _animation.Elapsed, _notice is null ? 2 : 3)
            : new Panel(new Text(_state)).Header("[bold cyan]Grail.MCP[/]").RoundedBorder();
        var rows = new List<IRenderable> { body };
        if (_status is not null) rows.Add(new Text(_state));
        rows.Add(shortcuts.Add("E", "Settings").Add("Q", "Quit").Render());
        if (_notice is not null) rows.Add(new Text(_notice));
        return new Rows(rows);
    }

    /// <summary>
    /// Identifies operation failures that can be shown without closing the dashboard.
    /// </summary>
    private static bool IsControlError(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or InvalidOperationException or ArgumentException or TimeoutException or
        Win32Exception or JsonException or NetworkInformationException;

    /// <summary>
    /// Releases the viewer's local process handle without sending a shutdown command.
    /// </summary>
    private void Detach()
    {
        _process?.Dispose();
        _process = null;
        _status = null;
        _display = null;
        _metrics = null;
    }

    /// <inheritdoc/>
    public void Dispose() => Detach();
}
