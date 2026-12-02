namespace Library.MCP.Indexing;

/// <summary>Reads the arguments of one markup extension, respecting nested extensions and quoted commas.</summary>
internal sealed record MarkupExtension(string Name, IReadOnlyList<(string? Name, string Value)> Arguments)
{
    internal string? Get(string? name) => Arguments.FirstOrDefault(a => a.Name == name).Value;

    internal static MarkupExtension? Parse(string? value)
    {
        var text = value?.Trim();
        if (text is not { Length: >= 3 } || text[0] != '{' || text[^1] != '}' || text[1] == '}')
            return null;
        var end = text.Length - 1;
        var pos = 1;
        while (pos < end && !char.IsWhiteSpace(text[pos]) && text[pos] != ',')
            pos++;
        var name = text[1..pos];
        var arguments = new List<(string?, string)>();
        int start = pos, equals = -1, depth = 0;
        char quote = '\0';
        for (; pos <= end; pos++)
        {
            var ch = text[pos];
            if (ch == '\\' && pos < end) { pos++; continue; }
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
                continue;
            }
            if (ch is '\'' or '"') { quote = ch; continue; }
            if (ch == '{') depth++;
            if (ch == '}' && pos < end) depth--;
            if (depth != 0) continue;
            if (ch == '=' && equals < 0) equals = pos;
            if (ch != ',' && pos != end) continue;
            var argument = text[(equals < 0 ? start : equals + 1)..pos].Trim();
            if (argument.Length != 0)
            {
                if (argument.Length >= 2 && argument[0] is '\'' or '"' && argument[^1] == argument[0])
                    argument = argument[1..^1];
                arguments.Add((equals < 0 ? null : text[start..equals].Trim(), argument));
            }
            start = pos + 1;
            equals = -1;
        }
        return depth == 0 && quote == '\0' ? new(name, arguments) : null;
    }
}
