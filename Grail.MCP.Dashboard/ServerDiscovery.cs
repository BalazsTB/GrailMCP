using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace Grail.MCP.Dashboard;

internal static class ServerDiscovery
{
    public static SortedSet<int> Find()
    {
        var ids = new SortedSet<int>();
        foreach (var name in new[] { "Grail.MCP", "Library.MCP" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process) ids.Add(process.Id);
            }
        }

        if (OperatingSystem.IsWindows())
            FindWindowsDllHosts(ids);
        else if (OperatingSystem.IsLinux())
        {
            foreach (var process in Process.GetProcessesByName("dotnet"))
            {
                using (process)
                {
                    try
                    {
                        var args = File.ReadAllText($"/proc/{process.Id}/cmdline").Split('\0');
                        var entry = args.ElementAtOrDefault(args.ElementAtOrDefault(1) == "exec" ? 2 : 1);
                        if (IsServerAssembly(entry))
                            ids.Add(process.Id);
                    }
                    catch (IOException) { } // The process may exit during discovery.
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
        return ids;
    }

    [SupportedOSPlatform("windows")]
    private static void FindWindowsDllHosts(SortedSet<int> ids)
    {
        try
        {
            using var search = new ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'dotnet.exe' " +
                "AND (CommandLine LIKE '%Grail.MCP.dll%' OR CommandLine LIKE '%Library.MCP.dll%')");
            using var results = search.Get();
            foreach (var item in results)
            {
                using (item)
                {
                    var command = (string?)item["CommandLine"] ?? "";
                    var entry = Regex.Match(command, """^\s*(?:"[^"]+"|\S+)\s+(?:exec\s+)?(?:"(?<dll>[^"]+)"|(?<dll>[^\s"]+))""",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    if (IsServerAssembly(entry.Groups["dll"].Value))
                        ids.Add(Convert.ToInt32(item["ProcessId"]));
                }
            }
        }
        catch (ManagementException) { } // Explicit --pid also works without WMI.
        catch (UnauthorizedAccessException) { }
        catch (COMException) { }
    }

    private static bool IsServerAssembly(string? path)
    {
        var file = Path.GetFileName(path);
        return string.Equals(file, "Grail.MCP.dll", StringComparison.OrdinalIgnoreCase)
            || string.Equals(file, "Library.MCP.dll", StringComparison.OrdinalIgnoreCase);
    }
}
