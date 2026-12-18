using System.Runtime.InteropServices;
using Grail.MCP.Configuration;
using Grail.MCP.Dashboard.Rendering;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Grail.MCP.Dashboard.Control;

/// <summary>
/// Keeps path edits in a local draft until the operator explicitly saves them.
/// </summary>
internal sealed class SettingsEditor
{
    internal enum Result { Cancelled, Saved, Restart }
    private enum Item { Solution, Notes, Save, Restart, Cancel }

    private readonly Item[] _items;
    private readonly bool _running;
    private int _index;
    private Item Selected => _items[_index];
    private string _solution;
    private string _notes;
    private string? _error;
    private PathInput? _input;

    /// <summary>
    /// Only offer a restart when the control panel is attached to a running server.
    /// </summary>
    private SettingsEditor(ServerSettings saved, bool running)
    {
        _solution = saved.SolutionPath;
        _notes = saved.NotesPath;
        _running = running;
        _items = running ? [Item.Solution, Item.Notes, Item.Save, Item.Restart, Item.Cancel]
                         : [Item.Solution, Item.Notes, Item.Save, Item.Cancel];
    }

    /// <summary>
    /// Presents the settings immediately and reads commands until save or cancel.
    /// </summary>
    public static Task<Result> EditAsync(ServerSettings saved, bool running, IAnsiConsole console, CancellationToken token,
        Func<bool, string?, Task<string?>>? browse = null)
    {
        var editor = new SettingsEditor(saved, running);
        if (OperatingSystem.IsWindows()) browse ??= WindowsPathPicker.BrowseAsync;
        return console.Live(editor.Render(browse is not null)).AutoClear(true).StartAsync(async live =>
        {
            live.Refresh();
            while (true)
            {
                var key = await console.Input.ReadKeyAsync(true, token);
                if (key is null) return Result.Cancelled;
                var result = await editor.HandleAsync(key.Value, saved, browse);
                if (result is not null) return result.Value;
                live.UpdateTarget(editor.Render(browse is not null));
            }
        });
    }

    /// <summary>
    /// Routes all keys to the active text field while typing so path characters cannot trigger actions.
    /// </summary>
    private async Task<Result?> HandleAsync(ConsoleKeyInfo key, ServerSettings saved, Func<bool, string?, Task<string?>>? browse)
    {
        if (_input is not null)
        {
            if (key.Key == ConsoleKey.Escape) _input = null;
            else if (key.Key == ConsoleKey.Enter)
            {
                if (Selected == Item.Solution) _solution = _input.Value.Trim().Trim('"');
                else _notes = string.Join(';', Folders(_input.Value));
                _input = null;
            }
            else _input.Handle(key);
            return null;
        }

        switch (key.Key)
        {
            case ConsoleKey.Escape or ConsoleKey.Q:
            case ConsoleKey.Enter when Selected == Item.Cancel:
                return Result.Cancelled;
            case ConsoleKey.UpArrow:
                _index = (_index + _items.Length - 1) % _items.Length;
                break;
            case ConsoleKey.DownArrow:
                _index = (_index + 1) % _items.Length;
                break;
            case ConsoleKey.Enter when Selected is Item.Solution or Item.Notes:
                _error = null;
                _input = new PathInput(Selected == Item.Solution ? _solution : _notes);
                break;
            case ConsoleKey.Delete when Selected == Item.Notes:
                _notes = "";
                _error = null;
                break;
            case ConsoleKey.B when browse is not null && Selected is Item.Solution or Item.Notes:
                await BrowseAsync(browse);
                break;
            case ConsoleKey.S:
            case ConsoleKey.Enter:
                try { saved.Save(_solution, _notes); }
                catch (ArgumentException ex)
                {
                    _error = ex.Message;
                    break;
                }
                return key.Key == ConsoleKey.Enter && Selected == Item.Restart ? Result.Restart : Result.Saved;
        }
        return null;
    }

    /// <summary>
    /// Opens at the project or the last notes folder. Cancelling preserves the draft.
    /// </summary>
    private async Task BrowseAsync(Func<bool, string?, Task<string?>> browse)
    {
        var notes = Selected == Item.Notes;
        try
        {
            var directory = File.Exists(_solution) ? Path.GetDirectoryName(Path.GetFullPath(_solution)) : null;
            var folders = Folders(_notes).ToList();
            // Resolve relative paths from the draft project, just as ServerSettings.Save does.
            string Resolve(string path) => Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(path, directory ?? Environment.CurrentDirectory));
            var start = notes ? folders.Select(Resolve).LastOrDefault(Directory.Exists) ?? directory : directory;
            var selection = await browse(notes, start);
            if (selection is null) return;
            if (!notes) _solution = selection;
            else if (selection.Contains(';')) throw new ArgumentException("Folder names cannot contain the notes separator (;).");
            else if (!folders.Select(Resolve).Contains(Resolve(selection), StringComparer.OrdinalIgnoreCase))
                _notes = string.Join(';', folders.Append(selection));
            _error = null;
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            _error = $"{ex.Message} Press Enter to type the path.";
        }
    }

    /// <summary>
    /// Accepts paths copied from Explorer with or without surrounding quotes.
    /// </summary>
    private static IEnumerable<string> Folders(string value) =>
        value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(path => path.Trim('"')).Where(path => path.Length != 0);

    /// <summary>
    /// Uses the same selection colour, divider and key labels as the warning viewer.
    /// </summary>
    private IRenderable Render(bool canBrowse)
    {
        var rows = new List<IRenderable>
        {
            new Rule("[bold cyan]Grail.MCP settings[/]").LeftJustified().RuleStyle(new Style(Color.Grey))
        };
        foreach (var item in _items)
        {
            var label = item switch
            {
                Item.Solution => "Project or solution",
                Item.Notes => "Notes folders",
                Item.Save => _running ? "Save for next start" : "Save",
                Item.Restart => "Save and restart now",
                _ => "Cancel"
            };
            var selected = item == Selected;
            var style = selected ? new Style(Color.Black, Color.Cyan1) : Style.Plain;
            if (item == Item.Save) rows.Add(new Rule().RuleStyle(new Style(Color.Grey)));
            rows.Add(new Text((selected ? "> " : "  ") + label + " ", style));
            if (item is not (Item.Solution or Item.Notes)) continue;
            var value = item == Item.Solution ? _solution : _notes;
            var content = selected && _input is not null ? _input.Render() :
                new Text(value.Length == 0 ? "(none)" : value, new Style(selected ? Color.Cyan1 : Color.Grey));
            rows.Add(new Padder(content, new Padding(4, 0, 0, 0)));
        }
        if (_error is not null) rows.Add(new Text(_error, new Style(Color.Yellow)));
        var keys = new KeyHints();
        if (_input is not null)
        {
            rows.Add(new Text(Selected == Item.Notes ? "Separate folders with semicolons." : "Choose a .csproj, .sln or .slnx file."));
            keys.Add("Enter", "Apply").Add("Left/Right", "Move").Add("Esc", "Undo edit");
        }
        else
        {
            keys.Add("Up/Down", "Move");
            if (Selected is Item.Solution or Item.Notes)
            {
                keys.Add("Enter", "Type");
                if (canBrowse)
                {
                    if (Selected == Item.Notes)
                        rows.Add(new Text("Browse adds a folder. Typing replaces the list.", new Style(Color.Silver)));
                    keys.Add("B", "Browse");
                }
                if (Selected == Item.Notes && _notes.Length > 0) keys.Add("Del", "Clear");
                keys.Add("S", "Save");
            }
            else keys.Add("Enter", "Choose");
            keys.Add("Esc", "Back");
        }
        rows.Add(keys.Render());
        return new Rows(rows);
    }
}
