using Grail.MCP.Dashboard.Control;
using Spectre.Console.Testing;

namespace Grail.MCP.Tests.Control;

/// <summary>
/// Checks the published executable layout and launch choices presented by the dashboard.
/// </summary>
public class ServerExecutableTests
{
    /// <summary>
    /// Resolves the runnable server independently of the directory from which the viewer was opened.
    /// </summary>
    [Fact]
    public void ResolvesCheckoutAndStandaloneInstallations()
    {
        var root = Directory.CreateTempSubdirectory("grail launch ");
        try
        {
            var published = Path.Combine(root.FullName, "publish");
            var server = Path.Combine(published, "Grail.MCP");
            var dashboard = Path.Combine(published, "Grail.MCP.Dashboard");
            var standalone = ServerExecutable.Locate(dashboard);
            Assert.Equal(Path.Combine(server, "Grail.MCP.exe"), standalone.FileName);
            Assert.Equal(server, standalone.WorkingDirectory);
            Assert.False(standalone.UseShellExecute);

            var project = root.CreateSubdirectory("Grail.MCP");
            File.WriteAllText(Path.Combine(project.FullName, "Grail.MCP.csproj"), "<Project />");
            var development = Path.Combine(root.FullName, "Grail.MCP.Dashboard", "bin", "Release", "net10.0");
            foreach (var directory in new[] { dashboard, development })
            {
                var inRepository = ServerExecutable.Locate(directory);
                Assert.Equal(standalone.FileName, inRepository.FileName);
                Assert.Equal(root.FullName, inRepository.WorkingDirectory);
            }
        }
        finally { root.Delete(recursive: true); }
    }

    /// <summary>
    /// An attached viewer can choose a direct or scheduled restart, or cancel before any shutdown.
    /// </summary>
    [Fact]
    public async Task RestartMenuOffersBothMethodsAndCancel()
    {
        if (!OperatingSystem.IsWindows()) return;
        ServerStartMethod?[] choices = [ServerStartMethod.Executable, ServerStartMethod.ScheduledTask, null];
        for (var index = 0; index < choices.Length; index++)
        {
            using var console = new TestConsole().Interactive();
            for (var down = 0; down < index; down++) console.Input.PushKey(ConsoleKey.DownArrow);
            console.Input.PushKey(ConsoleKey.Enter);
            Assert.Equal(choices[index], await ControlPanel.ChooseRestartMethodAsync(console, CancellationToken.None));
        }
    }
}
