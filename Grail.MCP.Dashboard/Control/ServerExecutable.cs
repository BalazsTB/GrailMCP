using System.Diagnostics;

namespace Grail.MCP.Dashboard.Control;

/// <summary>
/// Locates and starts the published Grail executable under the dashboard user's account.
/// </summary>
internal static class ServerExecutable
{
    /// <summary>
    /// Uses the repository's publish folder in a checkout, or the sibling server folder in a standalone installation.
    /// </summary>
    public static ProcessStartInfo Locate(string dashboardDirectory)
    {
        var dashboard = new DirectoryInfo(dashboardDirectory);
        var repository = dashboard;
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Grail.MCP", "Grail.MCP.csproj")))
            repository = repository.Parent;

        var serverDirectory = repository is null
            ? Path.GetFullPath(Path.Combine(dashboard.FullName, "..", "Grail.MCP"))
            : Path.Combine(repository.FullName, "publish", "Grail.MCP");
        return new ProcessStartInfo(Path.Combine(serverDirectory, "Grail.MCP.exe"))
        {
            WorkingDirectory = repository?.FullName ?? serverDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
    }

    /// <summary>
    /// Checks the executable before a direct start or before stopping a server for a direct restart.
    /// </summary>
    public static void CheckAvailable(ProcessStartInfo executable)
    {
        if (!File.Exists(executable.FileName))
            throw new FileNotFoundException($"Published server missing at {executable.FileName}. Publish Grail.MCP there first.", executable.FileName);
    }

    /// <summary>
    /// Starts the server and returns a handle for observing startup failures.
    /// </summary>
    public static Process Start(ProcessStartInfo executable)
    {
        CheckAvailable(executable);
        return Process.Start(executable) ?? throw new InvalidOperationException($"Could not launch {executable.FileName}.");
    }
}
