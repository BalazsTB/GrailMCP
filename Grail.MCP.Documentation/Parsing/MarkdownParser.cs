using System.Text.RegularExpressions;
using Grail.MCP.Documentation.Models;
using Markdig;
using Markdig.Syntax;

namespace Grail.MCP.Documentation.Parsing;

/// <summary>
/// Uses Markdown syntax for headings and source offsets for lossless tables, examples and fenced code.
/// </summary>
public static partial class MarkdownParser
{
    /// <summary>
    /// Indexes top-level headings in order with stable, distinct slugs and parent breadcrumbs.
    /// </summary>
    public static DocumentationEntry? Parse(string id, string text)
    {
        var metadata = FrontMatterParser.Parse(text, out var body);
        if (metadata is null) return null;
        var content = text[body..];
        var headings = Markdown.Parse(content).OfType<HeadingBlock>().ToArray();
        var sections = new List<DocumentationSection>();
        var parents = new Stack<(int Level, string Title)>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var preamble = headings.FirstOrDefault()?.Span.Start ?? content.Length;
        if (headings.Length == 0 || !string.IsNullOrWhiteSpace(content[..preamble]))
        {
            ids.Add("overview");
            sections.Add(new("overview", metadata.Title, metadata.Title, 0, preamble));
        }
        for (var i = 0; i < headings.Length; i++)
        {
            var heading = headings[i];
            var start = heading.Span.Start;
            var end = i + 1 == headings.Length ? content.Length : headings[i + 1].Span.Start;
            var title = content[start..(heading.Span.End + 1)].Split('\n')[0].Trim().Trim('#').Trim();
            if (title.Length == 0) title = "Section";
            while (parents.TryPeek(out var parent) && parent.Level >= heading.Level) parents.Pop();
            parents.Push((heading.Level, title));
            var breadcrumb = string.Join(" / ", parents.Reverse().Select(p => p.Title));
            var slug = Separators().Replace(title.ToLowerInvariant(), "-").Trim('-');
            if (slug.Length == 0) slug = "section";
            var key = slug;
            for (var suffix = 2; !ids.Add(key); suffix++) key = $"{slug}-{suffix}";
            sections.Add(new(key, title, breadcrumb, start, end - start));
        }
        return new(id, metadata, content, [.. sections]);
    }

    /// <summary>
    /// Keeps Unicode letters and numbers in section identifiers.
    /// </summary>
    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")]
    private static partial Regex Separators();
}
