using System.Diagnostics;
using System.Runtime.InteropServices;
using Grail.MCP.Control;
using Grail.MCP.Dashboard.Control;

namespace Grail.MCP.Tests.Control;

/// <summary>
/// Exercises the dashboard lifecycle commands with separate server processes and a private test pipe.
/// </summary>
public class ServerControllerTests
{
    /// <summary>
    /// Restarts a manually launched process, reuses a running instance and can start again after a full stop.
    /// </summary>
    [Fact]
    public async Task DashboardControlsManualAndTaskLaunchedProcesses()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;
        var name = "Grail.MCP.Tests." + Guid.NewGuid().ToString("N");
        var channel = new ControlChannel(name);
        var fixture = FixtureExecutable(name);
        var children = new List<Process>();
        bool Launch()
        {
            children.Add(Process.Start(fixture)!);
            return true;
        }
        var controller = new ServerController(channel, Launch, () => { }, fixture);
        try
        {
            Launch(); // Manual launch; wait for its channel before opening the dashboard.
            ServerStatus? initial;
            while ((initial = await channel.RequestAsync(Guid.Empty, token)) is null) await Task.Delay(50, token);
            await controller.StartAsync(ServerStartMethod.ScheduledTask, token);
            await controller.StartAsync(ServerStartMethod.Executable, token);
            Assert.Single(children);
            Assert.Null(controller.GetStartMethod(initial));
            var missingTask = new ServerController(channel, Launch, () => throw new InvalidOperationException("Missing task"), fixture);
            await Assert.ThrowsAsync<InvalidOperationException>(() => missingTask.RestartAsync(initial, ServerStartMethod.ScheduledTask, token));
            Assert.False(children[0].HasExited);
            await controller.RestartAsync(initial, ServerStartMethod.ScheduledTask, token);
            Assert.True(children[0].HasExited);
            Assert.Equal(0, children[0].ExitCode);
            var replacement = await channel.RequestAsync(Guid.Empty, token);
            Assert.NotNull(replacement);
            Assert.Equal(ServerStartMethod.ScheduledTask, controller.GetStartMethod(replacement));
            Assert.NotEqual(initial.Instance, replacement.Instance);
            Assert.Equal(children[1].Id, replacement.Pid);
            await controller.StopAsync(replacement, token);
            Assert.True(children[1].HasExited);
            Assert.Null(await channel.RequestAsync(Guid.Empty, token));
            await controller.StartAsync(ServerStartMethod.ScheduledTask, token);
            var last = await channel.RequestAsync(Guid.Empty, token);
            Assert.Equal(children[2].Id, last!.Pid);
            await controller.StopAsync(last, token);
            Assert.Equal(0, children[2].ExitCode);
        }
        finally
        {
            foreach (var child in children)
            {
                if (!child.HasExited) child.Kill(entireProcessTree: true);
                child.Dispose();
            }
        }
    }

    /// <summary>
    /// Starts and restarts an isolated server directly with no task, preserving a live process when the executable is missing.
    /// </summary>
    [Fact]
    public async Task DirectStartAndRestartWorkWithoutATask()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;
        var name = "Grail.MCP.Tests." + Guid.NewGuid().ToString("N");
        var channel = new ControlChannel(name);
        var fixture = FixtureExecutable(name);
        ServerController DirectController(ProcessStartInfo executable) => new(channel,
            () => throw new InvalidOperationException("Unexpected scheduled launch"),
            () => throw new InvalidOperationException("Unexpected scheduled restart"), executable);
        var controller = DirectController(fixture);
        try
        {
            await controller.StartAsync(ServerStartMethod.Executable, token);
            var first = Assert.IsType<ServerStatus>(await channel.RequestAsync(Guid.Empty, token));
            Assert.Equal(ServerStartMethod.Executable, controller.GetStartMethod(first));
            using var original = Process.GetProcessById(first.Pid);

            var missing = DirectController(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, name, "Grail.MCP.exe")));
            await Assert.ThrowsAsync<FileNotFoundException>(() => missing.RestartAsync(first, ServerStartMethod.Executable, token));
            Assert.False(original.HasExited);

            await controller.RestartAsync(first, ServerStartMethod.Executable, token);
            var replacement = Assert.IsType<ServerStatus>(await channel.RequestAsync(Guid.Empty, token));
            Assert.True(original.HasExited);
            Assert.NotEqual(first.Instance, replacement.Instance);
            Assert.Null(controller.GetStartMethod(first));
            Assert.Equal(ServerStartMethod.Executable, controller.GetStartMethod(replacement));
            await controller.StopAsync(replacement, token);

            fixture.ArgumentList.Clear();
            fixture.ArgumentList.Add(typeof(ControlTestHost).Assembly.Location); // Missing fixture arguments returns 2.
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartAsync(ServerStartMethod.Executable, token));
            Assert.Contains("exited with code 2", error.Message);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (await channel.RequestAsync(Guid.Empty, cleanup.Token) is { } remaining)
                await controller.StopAsync(remaining, cleanup.Token);
        }
    }

    /// <summary>
    /// Launches only the test host, with its own library, pipe and ephemeral HTTP port.
    /// </summary>
    private static ProcessStartInfo FixtureExecutable(string pipe)
    {
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? Path.GetFullPath(Path.Combine(
            RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        var project = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../Fixtures/SampleLibrary/SampleLibrary.csproj"));
        return new ProcessStartInfo(host)
        {
            WorkingDirectory = Path.GetDirectoryName(project)!,
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { typeof(ControlTestHost).Assembly.Location, "--control-fixture", pipe, project },
            Environment = { ["Logging__LogLevel__Default"] = "Warning" },
        };
    }
}
