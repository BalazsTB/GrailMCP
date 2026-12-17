using Grail.MCP.Configuration;
using Spectre.Console;

namespace Grail.MCP.Dashboard.Control;

/// <summary>
/// Edits a draft of the server settings outside the live display.
/// </summary>
internal static class SettingsEditor
{
    internal enum Result { Cancelled, Saved, Restart }
    private enum Item { Solution, Notes, Save, Restart, Cancel }

    /// <summary>
    /// Lets the user revise invalid paths or cancel without writing the draft to disk.
    /// </summary>
    public static async Task<Result> EditAsync(ServerSettings saved, bool running, IAnsiConsole console, CancellationToken token)
    {
        var solution = saved.SolutionPath;
        var notes = saved.NotesPath;
        while (true)
        {
            var prompt = new SelectionPrompt<Item>().Title("[bold cyan]Grail.MCP settings[/]").UseConverter(item => item switch
            {
                Item.Solution => $"Merlin project or solution  {Markup.Escape(solution)}",
                Item.Notes => $"Notes folders  {Markup.Escape(notes.Length == 0 ? "(none)" : notes)}",
                Item.Save => running ? "Save for next start" : "Save",
                Item.Restart => "Save and restart now",
                _ => "Cancel",
            }).AddChoices(Item.Solution, Item.Notes, Item.Save);
            if (running) prompt.AddChoice(Item.Restart);
            prompt.AddChoice(Item.Cancel);
            var choice = await console.PromptAsync(prompt, token);
            switch (choice)
            {
                case Item.Solution:
                    var path = new TextPrompt<string>("Merlin project or solution path");
                    if (solution.Length != 0) path.DefaultValue(solution).EditableDefaultValue(true);
                    solution = (await console.PromptAsync(path, token)).Trim().Trim('"');
                    break;
                case Item.Notes:
                    notes = (await console.PromptAsync(new TextPrompt<string>(
                        "Notes folders (separate with semicolons, leave empty to clear)").AllowEmpty(), token)).Trim();
                    break;
                case Item.Cancel:
                    return Result.Cancelled;
                default:
                    try { saved.Save(solution, notes); }
                    catch (ArgumentException ex)
                    {
                        console.MarkupLine($"[yellow]{Markup.Escape(ex.Message)}[/]");
                        break;
                    }
                    return choice == Item.Restart ? Result.Restart : Result.Saved;
            }
        }
    }
}
