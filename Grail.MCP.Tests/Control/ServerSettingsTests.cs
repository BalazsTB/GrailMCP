using System.Text.Json.Nodes;
using Grail.MCP.Configuration;
using Grail.MCP.Dashboard.Control;
using Spectre.Console.Testing;

namespace Grail.MCP.Tests.Control;

/// <summary>
/// Exercises the per-account settings format and safe updates from multiple editors.
/// </summary>
public sealed class ServerSettingsTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("grail-settings-");
    private string Settings => Path.Combine(_dir.FullName, "settings.json");
    private string Project => Path.Combine(_dir.FullName, "SampleLibrary.csproj");

    /// <summary>
    /// Creates a real project path for validation.
    /// </summary>
    public ServerSettingsTests() => File.WriteAllText(Project, "<Project />");

    /// <summary>
    /// Preserves unknown keys and accepts existing config casing, relative notes folders, and clearing notes.
    /// </summary>
    [Fact]
    public void SavePreservesUnknownSettingsAndNormalizesNotes()
    {
        File.WriteAllText(Settings, """{ "base_library_solution":"old", "keep":{ "value":2 } }""");
        Directory.CreateDirectory(Path.Combine(_dir.FullName, "Project notes"));
        ServerSettings.Load(Settings).Save(Project, "Project notes");
        var updated = ServerSettings.Load(Settings);
        Assert.Equal(Project, updated.SolutionPath);
        Assert.Equal(Path.Combine(_dir.FullName, "Project notes"), updated.NotesPath);
        updated.Save(Project, "");
        Assert.Equal("", ServerSettings.Load(Settings).NotesPath);
        Assert.Equal(2, (int)JsonNode.Parse(File.ReadAllText(Settings))!["keep"]!["value"]!);
    }

    /// <summary>
    /// Invalid drafts never create settings, and an old editor cannot overwrite another editor's save.
    /// </summary>
    [Fact]
    public void InvalidOrStaleDraftDoesNotReplaceSettings()
    {
        var draft = ServerSettings.Load(Settings);
        var stale = ServerSettings.Load(Settings);
        Assert.Throws<ArgumentException>(() => draft.Save(Project + ".missing", ""));
        Assert.Throws<ArgumentException>(() => draft.Save(Project, "missing notes"));
        Assert.False(File.Exists(Settings));
        draft.Save(Project, "");
        var original = File.ReadAllBytes(Settings);
        Assert.Throws<IOException>(() => stale.Save(Project, _dir.FullName));
        Assert.Equal(original, File.ReadAllBytes(Settings));
    }

    /// <summary>
    /// Uses the actual keyboard menu to select save, save for next start, or save and restart.
    /// </summary>
    [Theory]
    [InlineData(false, 2, false)]
    [InlineData(true, 2, false)]
    [InlineData(true, 3, true)]
    public async Task EditorOffersSaveActionsForTheServerState(bool running, int down, bool restart)
    {
        ServerSettings.Load(Settings).Save(Project, "");
        using var console = new TestConsole().Interactive();
        Select(console, down);
        var result = await SettingsEditor.EditAsync(ServerSettings.Load(Settings), running, console, CancellationToken.None);
        Assert.Equal(restart ? SettingsEditor.Result.Restart : SettingsEditor.Result.Saved, result);
    }

    /// <summary>
    /// Invalid edits are shown in the panel; cancelling a corrected draft preserves the saved settings.
    /// </summary>
    [Fact]
    public async Task EditorCanCancelAfterInvalidNotes()
    {
        ServerSettings.Load(Settings).Save(Project, _dir.FullName);
        using var console = new TestConsole().Interactive();
        Select(console, 1);
        console.Input.PushTextWithEnter("missing-notes");
        console.Input.PushKey(ConsoleKey.S);
        console.Input.PushKey(ConsoleKey.Delete);
        console.Input.PushKey(ConsoleKey.Escape);
        var result = await SettingsEditor.EditAsync(ServerSettings.Load(Settings), false, console, CancellationToken.None);
        Assert.Equal(SettingsEditor.Result.Cancelled, result);
        Assert.Contains("Notes folder does not exist", console.Output);
        Assert.Equal(_dir.FullName, ServerSettings.Load(Settings).NotesPath);
    }

    /// <summary>
    /// Browsing for a project replaces the path. Folder selections append without repeating an existing path.
    /// </summary>
    [Fact]
    public async Task BrowserUsesDraftPathsAndKeepsDistinctFolders()
    {
        var other = Path.Combine(_dir.FullName, "Other.slnx");
        File.WriteAllText(other, "");
        var notes = _dir.CreateSubdirectory("[Notes]").FullName;
        var more = _dir.CreateSubdirectory("More notes").FullName;
        ServerSettings.Load(Settings).Save(Project, notes);
        using var console = new TestConsole().Interactive().SupportsAnsi(true).Width(110);
        var requests = new List<(bool Folder, string? Start)>();
        var choices = new Queue<string?>([other, null, notes, more]);
        console.Input.PushKey(ConsoleKey.B);
        console.Input.PushKey(ConsoleKey.DownArrow);
        console.Input.PushKey(ConsoleKey.B);
        console.Input.PushKey(ConsoleKey.B);
        console.Input.PushKey(ConsoleKey.B);
        console.Input.PushKey(ConsoleKey.S);
        var result = await SettingsEditor.EditAsync(ServerSettings.Load(Settings), true, console, CancellationToken.None,
            (folder, start) =>
            {
                requests.Add((folder, start));
                return Task.FromResult(choices.Dequeue());
            });

        Assert.Equal(SettingsEditor.Result.Saved, result);
        Assert.Equal([(false, _dir.FullName), (true, notes), (true, notes), (true, notes)], requests);
        var saved = ServerSettings.Load(Settings);
        Assert.Equal(other, saved.SolutionPath);
        Assert.Equal($"{notes};{more}", saved.NotesPath);
        Assert.Contains("Up/Down", console.Output);
        Assert.Contains("Browse", console.Output);
        Assert.Contains("Browse adds a folder", console.Output);
        Assert.Contains("[Notes]", console.Output);
    }

    /// <summary>
    /// Quoted paths, relative folders and shortcut letters are ordinary input while editing.
    /// </summary>
    [Fact]
    public async Task TypingPathsAndClearingNotesPreservesTheProject()
    {
        ServerSettings.Load(Settings).Save(Project, "");
        var solution = Path.Combine(_dir.FullName, "Build [test].sln");
        File.WriteAllText(solution, "");
        var notes = _dir.CreateSubdirectory("Quick start").FullName;
        using var console = new TestConsole().Interactive();
        console.Input.PushKey(ConsoleKey.Enter);
        console.Input.PushTextWithEnter($"\"{solution}\"");
        Select(console, 1);
        console.Input.PushTextWithEnter("\"Quick start\"");
        console.Input.PushKey(ConsoleKey.S);
        var result = await SettingsEditor.EditAsync(ServerSettings.Load(Settings), false, console, CancellationToken.None);
        Assert.Equal(SettingsEditor.Result.Saved, result);
        Assert.Equal(solution, ServerSettings.Load(Settings).SolutionPath);
        Assert.Equal(notes, ServerSettings.Load(Settings).NotesPath);

        console.Input.PushKey(ConsoleKey.Enter);
        console.Input.PushText("discard");
        console.Input.PushKey(ConsoleKey.Escape);
        console.Input.PushKey(ConsoleKey.DownArrow);
        console.Input.PushKey(ConsoleKey.Delete);
        console.Input.PushKey(ConsoleKey.S);
        await SettingsEditor.EditAsync(ServerSettings.Load(Settings), false, console, CancellationToken.None);
        Assert.Equal(solution, ServerSettings.Load(Settings).SolutionPath);
        Assert.Empty(ServerSettings.Load(Settings).NotesPath);
    }

    /// <summary>
    /// Closing either picker or abandoning settings never changes the saved values.
    /// </summary>
    [Fact]
    public async Task CancelPreservesSettingsAfterBrowsing()
    {
        ServerSettings.Load(Settings).Save(Project, "");
        var original = File.ReadAllBytes(Settings);
        using var console = new TestConsole().Interactive();
        console.Input.PushKey(ConsoleKey.B);
        console.Input.PushKey(ConsoleKey.DownArrow);
        console.Input.PushKey(ConsoleKey.B);
        console.Input.PushKey(ConsoleKey.Escape);
        var result = await SettingsEditor.EditAsync(ServerSettings.Load(Settings), true, console, CancellationToken.None,
            (folder, _) => Task.FromResult(folder ? _dir.FullName : null));
        Assert.Equal(SettingsEditor.Result.Cancelled, result);
        Assert.Equal(original, File.ReadAllBytes(Settings));
    }

    /// <summary>
    /// Queues the arrow and enter keys for one selection.
    /// </summary>
    private static void Select(TestConsole console, int down)
    {
        for (var index = 0; index < down; index++) console.Input.PushKey(ConsoleKey.DownArrow);
        console.Input.PushKey(ConsoleKey.Enter);
    }

    /// <inheritdoc/>
    public void Dispose() => _dir.Delete(recursive: true);
}
