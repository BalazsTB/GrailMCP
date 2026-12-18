using System.Diagnostics;
using Grail.MCP.Control;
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
        if (requests.Index is { } index) AddIndex(table, index);

        Group(table, "Requests", requests.Active is int active ? $"{active:N0} in progress" : "");
        var period = requests.SinceStartup ? "since startup" : "since attach";
        table.AddRow($"Completed requests [grey]({period})[/]", $"[bold]{requests.Completed:N0}[/]");
        table.AddRow("Average request duration", requests.Completed == 0 ? "-" : $"{requests.MeanMs:N2} ms");
        if (requests.MaxMs is double max)
            table.AddRow("Longest request", requests.Completed == 0 ? "-" : $"{max:N2} ms");

        Group(table, "Server", $@"Uptime {(int)uptime.TotalDays}d {uptime:hh\:mm\:ss}");
        table.AddRow("CPU [grey](100% = one core)[/]", $"{cpuPercent:N1}%");
        table.AddRow("Working set", $"{server.WorkingSet64 / (1024.0 * 1024):N1} MiB");
        table.AddRow("Threads", $"{server.Threads.Count:N0}");
        return table;
    }

    /// <summary>
    /// Separates refresh health from code coverage and Markdown coverage.
    /// </summary>
    private static void AddIndex(Table table, IndexStatus index)
    {
        Group(table, "Index", index.Revision is { } revision ? $"Revision {revision.Split(':')[^1]}" : "");
        var color = index.State switch
        {
            IndexState.Ready => "green",
            IndexState.Failed => "red",
            _ => "yellow"
        };
        table.AddRow("Index state", $"[{color}]{index.State}[/]");
        if (index.Revision is not null)
            table.AddRow($"Last refresh [grey]({index.AgeSeconds:N0} s ago)[/]", $"{index.RefreshType} · {index.LastRefreshDurationMs:N0} ms");
        table.AddRow("Pending changes", $"{index.PendingChanges:N0}");
        table.AddRow("Warnings / errors", $"{Count(index.WarningCount, "yellow")} / {Count(index.ErrorCount, "red")}");
        if (index.LastError is { } error)
            table.AddRow("Last failure", Markup.Escape(error.Length > 100 ? error[..100] + "..." : error));
        if (index.Revision is null) return;

        Group(table, "C# library", $"Extraction {index.ExtractionMs:N0} ms");
        table.AddRow("Projects / source documents", $"{index.ProjectCount:N0} / {index.DocumentCount:N0}");
        table.AddRow("Public / internal / private symbols",
            $"{index.SymbolCount:N0} / {index.InternalSymbolCount:N0} / {index.PrivateSymbolCount:N0}");
        table.AddRow("References / search records", $"{index.RelationshipCount:N0} / {index.SearchDocumentCount:N0}");

        Group(table, "Documentation", $"{index.DocumentationWarningCount:N0} warnings");
        table.AddRow("General / hardware / sections",
            $"{index.GeneralDocumentationCount:N0} / {index.HardwareManualCount:N0} / {index.DocumentationSectionCount:N0}");
        table.AddRow("Resolved / unresolved links",
            $"{index.DocumentationLinkCount:N0} / {Count(index.UnresolvedDocumentationLinkCount, "yellow")}");
    }

    /// <summary>
    /// Groups related readings with a short status on the right.
    /// </summary>
    private static void Group(Table table, string title, string summary)
    {
        var rule = new Rule($"[bold cyan]{title.ToUpperInvariant()}[/]").LeftJustified().RuleStyle(new Style(Color.Grey));
        // Keep the divider within the label column so it leaves room for the animated grail.
        table.AddRow(Align.Left(rule).Width(34), new Text(summary, new Style(Color.Cyan1)));
    }

    /// <summary>
    /// Reserves warning and error colours for actionable counts.
    /// </summary>
    private static string Count(int count, string color) => count == 0 ? "0" : $"[bold {color}]{count:N0}[/]";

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
        var width = Math.Max(1, AnsiConsole.Profile.Width - 4);
        var height = AnsiConsole.Profile.Height - 3 - footerLines;
        var options = RenderOptions.Create(AnsiConsole.Console);
        IRenderable table = metrics;
        var tableWidth = table.Measure(options, width).Max;
        var beside = SpinningGrail.Sizes.FirstOrDefault(grail =>
            tableWidth + columnGap + grail.Width <= width && grail.Height <= height);
        if (beside is not null)
        {
            var offset = (beside.Height - metrics.Rows.Count) / 2;
            var readings = new Padder(table, new Padding(0, Math.Max(0, offset), 0, 0));
            var artwork = new Padder(beside.FrameAt(elapsed), new Padding(0, Math.Max(0, -offset), 0, 0));
            return new Grid()
                .AddColumn(new GridColumn { Width = tableWidth, Padding = new Padding(0, 0, columnGap, 0) })
                .AddColumn(new GridColumn { Width = beside.Width, Padding = new Padding(0) })
                .AddRow(readings, artwork);
        }

        var tableHeight = Segment.SplitLines(table.Render(options, width)).Count;
        var below = SpinningGrail.Sizes.FirstOrDefault(grail =>
            grail.Width <= width && tableHeight + 1 + grail.Height <= height);
        if (below is null) return table;
        return new Rows(table, new Padder(Align.Center(below.FrameAt(elapsed)), new Padding(0, 1, 0, 0)));
    }
}
