using Spectre.Console;

namespace Grail.MCP.Dashboard.Rendering;

/// <summary>
/// Builds consistent shortcut labels using key names that work in legacy Windows consoles.
/// </summary>
internal sealed class KeyHints
{
    private readonly List<string> _hints = [];

    /// <summary>
    /// Adds a highlighted key and its action in display order.
    /// </summary>
    public KeyHints Add(string key, string action)
    {
        _hints.Add($"[bold black on cyan] {Markup.Escape(key)} [/] {Markup.Escape(action)}");
        return this;
    }

    /// <summary>
    /// Renders the shortcuts as a single footer that can wrap on narrow terminals.
    /// </summary>
    public Markup Render() => new(string.Join("  ", _hints));
}
