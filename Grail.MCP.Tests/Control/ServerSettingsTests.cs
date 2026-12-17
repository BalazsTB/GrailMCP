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
    private string Project => Path.Combine(_dir.FullName, "Merlin.csproj");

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
        Directory.CreateDirectory(Path.Combine(_dir.FullName, "Merlin notes"));
        ServerSettings.Load(Settings).Save(Project, "Merlin notes");
        var updated = ServerSettings.Load(Settings);
        Assert.Equal(Project, updated.SolutionPath);
        Assert.Equal(Path.Combine(_dir.FullName, "Merlin notes"), updated.NotesPath);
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
        Select(console, 2);
        Select(console, 1);
        console.Input.PushKey(ConsoleKey.Enter);
        Select(console, 3); // Cancel in the stopped menu.
        var result = await SettingsEditor.EditAsync(ServerSettings.Load(Settings), false, console, CancellationToken.None);
        Assert.Equal(SettingsEditor.Result.Cancelled, result);
        Assert.Contains("Notes folder does not exist", console.Output);
        Assert.Equal(_dir.FullName, ServerSettings.Load(Settings).NotesPath);
    }

    /// <summary>
    /// Queues the arrow and enter keys for one selection prompt.
    /// </summary>
    private static void Select(TestConsole console, int down)
    {
        for (var index = 0; index < down; index++) console.Input.PushKey(ConsoleKey.DownArrow);
        console.Input.PushKey(ConsoleKey.Enter);
    }

    /// <inheritdoc/>
    public void Dispose() => _dir.Delete(recursive: true);
}
