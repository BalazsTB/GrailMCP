using System.Text.RegularExpressions;
using Grail.MCP.Documentation.Models;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Grail.MCP.Documentation.Parsing;

/// <summary>
/// Extracts a single leading YAML block without interpreting YAML-like content in the body.
/// </summary>
internal static partial class FrontMatterParser
{
    /// <summary>
    /// Returns no metadata for ordinary Markdown and reports invalid opted-in notes separately.
    /// </summary>
    internal static GeneralMetadata? Parse(string text, out int body)
    {
        body = 0;
        if (!text.StartsWith("---\n", StringComparison.Ordinal) &&
            !text.StartsWith("---\r\n", StringComparison.Ordinal)) return null;
        var first = text.IndexOf('\n') + 1;
        var end = ClosingFence().Match(text, first);
        var header = text[first..(end.Success ? end.Index : text.Length)];
        if (!end.Success)
        {
            if (OptIn().IsMatch(header)) throw new InvalidDataException("Missing closing YAML delimiter.");
            return null;
        }

        var yaml = new YamlStream();
        try { yaml.Load(new StringReader(header)); }
        catch (YamlException ex)
        {
            if (!OptIn().IsMatch(header)) return null;
            throw new InvalidDataException($"Invalid YAML at line {ex.Start.Line + 1}.", ex);
        }
        if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode map ||
            !map.Children.TryGetValue(new YamlScalarNode("grail"), out var flag) ||
            flag is not YamlScalarNode { Value: { } value, Style: ScalarStyle.Plain } ||
            !value.Equals("true", StringComparison.OrdinalIgnoreCase)) return null;
        body = end.Index + end.Length;
        return MetadataValidator.Validate(map);
    }

    /// <summary>
    /// Matches a complete delimiter line including the original line ending.
    /// </summary>
    [GeneratedRegex(@"(?m)^---[ \t]*\r?(?:\n|\z)")]
    private static partial Regex ClosingFence();

    /// <summary>
    /// Identifies malformed opt-ins for diagnostics only. Admission always uses parsed YAML.
    /// </summary>
    [GeneratedRegex(@"(?im)^grail[ \t]*:[ \t]*true\b")]
    private static partial Regex OptIn();
}
