using Library.MCP.DataModels;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Library.MCP.Indexing;

internal sealed record NoteFrontMatter(bool? Grail, string? Description, string[] Aliases,
    string[] Projects, ContextSymbolReference[] Symbols)
{
    private static readonly NoteFrontMatter Empty = new(null, null, [], [], []);

    internal static (NoteFrontMatter Header, string Markdown) Split(string text)
    {
        var firstBreak = text.IndexOf('\n');
        if (firstBreak < 0 || text[..firstBreak].TrimEnd() != "---") return (Empty, text);
        var start = firstBreak + 1;
        for (var line = start; line <= text.Length;)
        {
            var end = text.IndexOf('\n', line);
            if (end < 0) end = text.Length;
            if (text[line..end].TrimEnd() == "---")
                return (Parse(text[start..line]), text[Math.Min(end + 1, text.Length)..]);
            line = end + 1;
        }
        throw new FormatException("Unterminated YAML front matter.");
    }

    private static NoteFrontMatter Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Empty;
        var yaml = new YamlStream();
        yaml.Load(new StringReader(text));
        if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode fields)
            throw new FormatException("Expected a YAML mapping in front matter.");

        bool? grail = null;
        if (fields.Children.TryGetValue("grail", out var optIn))
        {
            if (optIn is not YamlScalarNode { Style: ScalarStyle.Plain } scalar ||
                !scalar.Tag.IsEmpty || !bool.TryParse(scalar.Value, out var value))
                throw new FormatException("grail must be an unquoted YAML boolean.");
            grail = value;
        }
        var description = fields.Children.TryGetValue("description", out var summary)
            ? Scalar(summary, "description") : null;
        return new(grail, description, Strings("aliases"), Strings("projects"),
            Sequence("symbols").Select(s => new ContextSymbolReference(Scalar(s, "symbols"), (int)s.Start.Line + 1)).ToArray());

        IEnumerable<YamlNode> Sequence(string name)
        {
            if (!fields.Children.TryGetValue(name, out var node)) return [];
            return node is YamlSequenceNode sequence ? sequence.Children :
                throw new FormatException($"{name} must be a YAML sequence.");
        }
        string[] Strings(string name) => Sequence(name).Select(node => Scalar(node, name)).ToArray();
    }

    private static string Scalar(YamlNode node, string field) => node is YamlScalarNode { Value: { } value } ?
        value.Trim() : throw new FormatException($"{field} requires text.");
}
