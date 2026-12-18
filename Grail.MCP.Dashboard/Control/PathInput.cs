using Spectre.Console;
using Spectre.Console.Rendering;

namespace Grail.MCP.Dashboard.Control;

/// <summary>
/// Edits a single path or folder list inside the live settings display. Typing replaces the initial selection.
/// </summary>
internal sealed class PathInput(string initial)
{
    private int _cursor = initial.Length;
    private bool _selected = initial.Length != 0;
    public string Value { get; private set; } = initial;

    /// <summary>
    /// Moves the caret, deletes characters or inserts literal text, including pasted paths.
    /// </summary>
    public void Handle(ConsoleKeyInfo key)
    {
        // Pasted characters can arrive with a synthetic key code. Preserve the actual printable character.
        if (!char.IsControl(key.KeyChar))
        {
            if (_selected) Clear();
            Value = Value.Insert(_cursor++, key.KeyChar.ToString());
            return;
        }
        switch (key.Key)
        {
            case ConsoleKey.A when key.Modifiers.HasFlag(ConsoleModifiers.Control):
                _selected = true;
                return;
            case ConsoleKey.Home:
                _cursor = 0;
                break;
            case ConsoleKey.End:
                _cursor = Value.Length;
                break;
            case ConsoleKey.LeftArrow:
                _cursor = _selected ? 0 : Math.Max(0, _cursor - 1);
                break;
            case ConsoleKey.RightArrow:
                _cursor = _selected ? Value.Length : Math.Min(Value.Length, _cursor + 1);
                break;
            case ConsoleKey.Backspace or ConsoleKey.Delete:
                if (_selected) Clear();
                else if (key.Key == ConsoleKey.Backspace && _cursor > 0) Value = Value.Remove(--_cursor, 1);
                else if (key.Key == ConsoleKey.Delete && _cursor < Value.Length) Value = Value.Remove(_cursor, 1);
                break;
            default:
                return;
        }
        _selected = false;
    }

    /// <summary>
    /// Removes the selected value before replacement or deletion.
    /// </summary>
    private void Clear()
    {
        _selected = false;
        _cursor = 0;
        Value = "";
    }

    /// <summary>
    /// Shows a highlighted selection or block caret without embedding user paths in markup.
    /// </summary>
    public IRenderable Render()
    {
        var highlight = new Style(Color.Black, Color.White);
        if (_selected && Value.Length > 0) return new Text(Value, highlight);
        var line = new Paragraph();
        if (_cursor > 0) line.Append(Value[.._cursor]);
        line.Append(_cursor < Value.Length ? Value[_cursor].ToString() : " ", highlight);
        if (_cursor + 1 < Value.Length) line.Append(Value[(_cursor + 1)..]);
        return line;
    }
}
