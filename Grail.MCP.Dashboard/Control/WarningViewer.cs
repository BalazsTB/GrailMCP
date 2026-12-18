using Grail.MCP.Control;
using Grail.MCP.Dashboard.Rendering;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Grail.MCP.Dashboard.Control;

/// <summary>
/// Fetches diagnostics only while inspecting them. Display text always comes from one published revision.
/// </summary>
internal static class WarningViewer
{
    /// <summary>
    /// Opens a keyboard-driven list with details for the selected entry.
    /// </summary>
    internal static async Task ShowAsync(ControlChannel channel, IAnsiConsole console, CancellationToken token)
    {
        var page = await FetchAsync(channel, 0, token);
        var selected = 0;
        await console.Live(Render(page, selected, console.Profile.Width)).AutoClear(true).StartAsync(async live =>
        {
            // Paint the initial selection before waiting for the first navigation key.
            live.Refresh();
            while (true)
            {
                var key = await console.Input.ReadKeyAsync(true, token);
                if (key is null || key.Value.Key is ConsoleKey.Escape or ConsoleKey.Q or ConsoleKey.W) return;
                var target = Destination(page, selected, key.Value.Key);
                var refresh = key.Value.Key == ConsoleKey.R;
                if (refresh || target < page.Offset || target >= page.Offset + page.Items.Length)
                {
                    var updated = await FetchAsync(channel, target / WarningPage.Size * WarningPage.Size, token);
                    if (updated.Revision != page.Revision && updated.Offset != 0)
                        updated = await FetchAsync(channel, 0, token);
                    if (updated.Revision != page.Revision) target = 0;
                    page = updated;
                }
                selected = Math.Clamp(target - page.Offset, 0, Math.Max(0, page.Items.Length - 1));
                live.UpdateTarget(Render(page, selected, console.Profile.Width));
            }
        });
    }

    /// <summary>
    /// Resolves keyboard navigation to a zero-based position across pages.
    /// </summary>
    internal static int Destination(WarningPage page, int selected, ConsoleKey key)
    {
        var current = page.Offset + selected;
        var next = key switch
        {
            ConsoleKey.UpArrow => current - 1,
            ConsoleKey.DownArrow => current + 1,
            ConsoleKey.LeftArrow or ConsoleKey.PageUp => current - WarningPage.Size,
            ConsoleKey.RightArrow or ConsoleKey.PageDown => current + WarningPage.Size,
            ConsoleKey.Home => 0,
            ConsoleKey.End => page.Total - 1,
            _ => current
        };
        return Math.Clamp(next, 0, Math.Max(0, page.Total - 1));
    }

    /// <summary>
    /// Prints all pages for a redirected console without combining different revisions.
    /// </summary>
    internal static async Task PrintAsync(ControlChannel channel, IAnsiConsole console, CancellationToken token)
    {
        var page = await FetchAsync(channel, 0, token);
        console.WriteLine(Heading(page));
        if (page.LastError is { } error) console.WriteLine($"Last failure: {Clean(error)}");
        if (page.Total == 0) console.WriteLine(EmptyMessage(page));
        while (true)
        {
            for (var i = 0; i < page.Items.Length; i++)
            {
                console.WriteLine();
                console.Write(Details(page.Items[i], page.Offset + i + 1));
            }
            var next = page.Offset + page.Items.Length;
            if (next >= page.Total) return;
            var updated = await FetchAsync(channel, next, token);
            if (updated.Revision != page.Revision || updated.Offset != next)
                throw new IOException("The index changed. Run --warnings again for the current revision.");
            page = updated;
        }
    }

    /// <summary>
    /// Returns the requested page or a readable message if the server stopped during inspection.
    /// </summary>
    private static async Task<WarningPage> FetchAsync(ControlChannel channel, int offset, CancellationToken token) =>
        await channel.ReadWarningsAsync(offset, token) ?? throw new IOException("The Grail server is not responding.");

    /// <summary>
    /// Shows short labels in the list and keeps the complete path and message in the detail panel.
    /// </summary>
    internal static IRenderable Render(WarningPage page, int selected, int width)
    {
        var rows = new List<IRenderable>
        {
            new Rule($"[bold cyan]{Markup.Escape(Heading(page))}[/]").LeftJustified().RuleStyle(new Style(Color.Grey))
        };
        if (page.LastError is { } error) rows.Add(new Text($"Last failure: {Clean(error)}", new Style(Color.Red)));
        if (page.Items.Length == 0) rows.Add(new Text(EmptyMessage(page)));
        else
        {
            for (var i = 0; i < page.Items.Length; i++)
            {
                var issue = page.Items[i];
                var file = Path.GetFileName(issue.File);
                var label = string.IsNullOrEmpty(file) ? issue.Message : $"{file}  {issue.Message}";
                var prefix = $"{(i == selected ? ">" : " ")} {page.Offset + i + 1,3}  {issue.Code ?? issue.Source,-14} ";
                var available = Math.Max(8, width - prefix.Length - 6);
                label = Clean(label);
                if (label.Length > available) label = label[..(available - 3)] + "...";
                var style = i == selected ? new Style(Color.Black, Color.Cyan1) :
                    new Style(issue.IsError ? Color.Red : Color.White);
                rows.Add(new Text(prefix + label, style));
            }
            rows.Add(new Panel(Details(page.Items[selected], page.Offset + selected + 1))
                .Header($"[bold]Details[/]  {page.Offset + selected + 1} of {page.Total}").RoundedBorder().Expand());
        }
        var shortcuts = new KeyHints();
        if (page.Total > 1)
        {
            shortcuts.Add("Up/Down", "Select");
            if (page.Total > WarningPage.Size) shortcuts.Add("PgUp/PgDn", "Page");
            shortcuts.Add("Home/End", "Jump");
        }
        rows.Add(shortcuts.Add("R", "Refresh").Add("Esc", "Back").Render());
        return new Rows(rows);
    }

    /// <summary>
    /// Identifies the displayed publication even during a failed or pending refresh.
    /// </summary>
    private static string Heading(WarningPage page) => $"Warnings and errors ({page.Total})  ·  {page.State}" +
        (page.Revision is { } revision ? $"  ·  Revision {revision.Split(':')[^1]}" : "");

    /// <summary>
    /// Distinguishes a clean index from one that has never been published.
    /// </summary>
    private static string EmptyMessage(WarningPage page) => page.Revision is null
        ? "No index has been published yet." : "No warnings or errors in this revision.";

    /// <summary>
    /// Uses plain text for file paths and diagnostic messages, including literal square brackets.
    /// </summary>
    private static IRenderable Details(IndexIssue issue, int number)
    {
        var location = issue.Line is null ? "" : $" ({issue.Line},{issue.Column})";
        var code = issue.Code is null ? "" : $" {issue.Code}";
        var rows = new List<IRenderable>
        {
            new Text($"{number}. {issue.Source} · {(issue.IsError ? "Error" : "Warning")}{code}",
                new Style(issue.IsError ? Color.Red : Color.Yellow, decoration: Decoration.Bold))
        };
        if (issue.File is { } path) rows.Add(new Text($"File: {Clean(path)}{location}"));
        rows.Add(new Text($"Reason: {Clean(issue.Message)}"));
        if (issue.Suggestion is { } fix) rows.Add(new Text($"Fix: {Clean(fix)}", new Style(Color.Green)));
        return new Rows(rows);
    }

    /// <summary>
    /// Prevents control characters from changing terminal layout.
    /// </summary>
    private static string Clean(string text) => string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c));
}
