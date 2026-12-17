using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Grail.MCP.Dashboard.Control;

/// <summary>
/// Runs the existing sign-in task under its registered principal and working directory.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsServerTask(string name)
{
    /// <summary>
    /// Requests one launch when the task is ready. A queued or running task may still be starting or exiting.
    /// </summary>
    public bool StartIfIdle() => Access(start: true);

    /// <summary>
    /// Checks the registered task before taking a manually launched server offline for a restart.
    /// </summary>
    public void CheckAvailable() => Access(start: false);

    /// <summary>
    /// Opens the task and optionally runs it when ready.
    /// </summary>
    private bool Access(bool start)
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        object? folder = null, task = null, running = null;
        try
        {
            scheduler.Connect();
            folder = scheduler.GetFolder(@"\");
            task = ((dynamic)folder).GetTask(name);
            int state = (int)((dynamic)task).State;
            if (state is 2 or 4) return false; // TASK_STATE_QUEUED or TASK_STATE_RUNNING
            if (state != 3) throw new InvalidOperationException("The Grail.MCP task is disabled or unavailable.");
            if (!start) return false;
            running = ((dynamic)task).Run(null);
            return true;
        }
        catch (Exception ex) when (ex is COMException or FileNotFoundException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Cannot start the Grail.MCP scheduled task. Check Task Scheduler or run scripts/Install-GrailServer.ps1. {ex.Message}", ex);
        }
        finally
        {
            if (running is not null) Marshal.FinalReleaseComObject(running);
            if (task is not null) Marshal.FinalReleaseComObject(task);
            if (folder is not null) Marshal.FinalReleaseComObject(folder);
            Marshal.FinalReleaseComObject((object)scheduler);
        }
    }
}
