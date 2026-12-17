using System.Diagnostics;
using Grail.MCP.Dashboard.Rendering;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Grail.MCP.Dashboard;

/// <summary>
/// Samples the monitored process and lays out its readings in the dashboard.
/// </summary>
internal sealed class ServerDisplay(Process server)
{
    private TimeSpan _cpu = server.TotalProcessorTime;
    private long _timestamp = Stopwatch.GetTimestamp();

    /// <summary>
    /// Takes one process sample and builds the table reused between metric updates.
    /// </summary>
    public Table SampleMetrics(RequestReading requests)
    {
        server.Refresh();
        var now = Stopwatch.GetTimestamp();
        var cpu = server.TotalProcessorTime;
        var interval = Stopwatch.GetElapsedTime(_timestamp, now);
        var cpuPercent = interval > TimeSpan.Zero ? 100 * (cpu - _cpu) / interval : 0;
        _timestamp = now;
        _cpu = cpu;
        var uptime = DateTime.UtcNow - server.StartTime.ToUniversalTime();

        var table = new Table().NoBorder().HideHeaders()
            .AddColumn("Metric").AddColumn(new TableColumn("Value").RightAligned());
        table.AddRow("Uptime", $@"{(int)uptime.TotalDays}d {uptime:hh\:mm\:ss}");
        if (requests.Index is { } index)
        {
            table.AddRow("Index state", index.State.ToString());
            if (index.Revision is { } revision)
            {
                table.AddRow("Index revision", Markup.Escape(revision.Split(':')[^1]));
                table.AddRow("Last refreshed", $"{index.AgeSeconds:N0} s ago");
                table.AddRow("Projects / documents / symbols",
                    $"{index.ProjectCount:N0} / {index.DocumentCount:N0} / {index.SymbolCount:N0}");
                table.AddRow("Internal / private symbols", $"{index.InternalSymbolCount:N0} / {index.PrivateSymbolCount:N0}");
                table.AddRow("References / search documents", $"{index.RelationshipCount:N0} / {index.SearchDocumentCount:N0}");
                table.AddRow("General / hardware / sections",
                    $"{index.GeneralDocumentationCount:N0} / {index.HardwareManualCount:N0} / {index.DocumentationSectionCount:N0}");
                table.AddRow("Doc links / unresolved / warnings",
                    $"{index.DocumentationLinkCount:N0} / {index.UnresolvedDocumentationLinkCount:N0} / {index.DocumentationWarningCount:N0}");
                table.AddRow("Extraction", $"{index.ExtractionMs:N0} ms");
                table.AddRow("Refresh", $"{index.RefreshType} ({index.LastRefreshDurationMs:N0} ms)");
            }
            table.AddRow("Pending changes", $"{index.PendingChanges:N0}");
            table.AddRow("Warnings / errors", $"{index.WarningCount:N0} / {index.ErrorCount:N0}");
            if (index.LastError is { } error)
                table.AddRow("Last index failure", Markup.Escape(error.Length > 100 ? error[..100] + "…" : error));
        }
        var period = requests.SinceStartup ? "since startup" : "since attach";
        table.AddRow($"Completed requests [grey]({period})[/]", $"[bold]{requests.Completed:N0}[/]");
        table.AddRow("Average request duration", requests.Completed == 0 ? "—" : $"{requests.MeanMs:N2} ms");
        if (requests.MaxMs is double max)
            table.AddRow("Longest request", requests.Completed == 0 ? "—" : $"{max:N2} ms");
        if (requests.Active is int active)
            table.AddRow("Requests in progress", $"{active:N0}");
        table.AddRow("CPU [grey](100% = one core)[/]", $"{cpuPercent:N1}%");
        table.AddRow("Working set", $"{server.WorkingSet64 / (1024.0 * 1024):N1} MiB");
        table.AddRow("Threads", $"{server.Threads.Count:N0}");
        return table;
    }

    /// <summary>
    /// Draws a snapshot or adds the current grail frame to a live reading.
    /// </summary>
    public Panel Render(Table metrics, TimeSpan? animationTime = null, int footerLines = 0)
    {
        var body = animationTime is TimeSpan elapsed ? ArrangeLiveFrame(metrics, elapsed, footerLines) : metrics;
        return new Panel(body).Header($"[bold cyan]Grail.MCP[/]  PID {server.Id}").RoundedBorder();
    }

    /// <summary>
    /// Places the largest fitting grail beside the readings, or beneath them in a narrow terminal.
    /// </summary>
    private static IRenderable ArrangeLiveFrame(Table metrics, TimeSpan elapsed, int footerLines)
    {
        const int columnGap = 2;
        var width = Math.Max(1, AnsiConsole.Profile.Width - 4); // Panel borders and horizontal padding.
        var height = AnsiConsole.Profile.Height - 3 - footerLines;
        var options = RenderOptions.Create(AnsiConsole.Console);
        IRenderable table = metrics;
        var tableWidth = table.Measure(options, width).Max;
        var beside = SpinningGrail.Sizes.FirstOrDefault(grail =>
            tableWidth + columnGap + grail.Width <= width && grail.Height <= height);
        if (beside is not null)
        {
            var top = Math.Max(0, (beside.Height - metrics.Rows.Count) / 2);
            return new Grid()
                .AddColumn(new GridColumn { Width = tableWidth, Padding = new Padding(0, 0, columnGap, 0) })
                .AddColumn(new GridColumn { Width = beside.Width, Padding = new Padding(0) })
                .AddRow(new Padder(table, new Padding(0, top, 0, 0)), beside.FrameAt(elapsed));
        }

        var tableHeight = Segment.SplitLines(table.Render(options, width)).Count;
        var below = SpinningGrail.Sizes.FirstOrDefault(grail =>
            grail.Width <= width && tableHeight + 1 + grail.Height <= height);
        if (below is null) return table;
        return new Rows(table, new Padder(Align.Center(below.FrameAt(elapsed)), new Padding(0, 1, 0, 0)));
    }
}
