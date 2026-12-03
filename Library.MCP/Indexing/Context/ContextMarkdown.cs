using System.Text;
using Library.MCP.DataModels;
using Markdig;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Library.MCP.Indexing;

internal sealed record ParsedContext(ContextRead Read, string[] Links);

internal static class ContextMarkdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePreciseSourceLocation().Build();

    internal static ParsedContext? Parse(string text, string id, string path, DateTimeOffset modified, bool insideSolution)
    {
        var (header, rawMarkdown) = NoteFrontMatter.Split(text);
        if (!(header.Grail ?? insideSolution)) return null;

        var document = Markdown.Parse(rawMarkdown, Pipeline);
        var markdown = Clean(document, rawMarkdown);
        if (!ReferenceEquals(markdown, rawMarkdown)) document = Markdown.Parse(markdown, Pipeline);
        var titleBlock = document.OfType<HeadingBlock>().FirstOrDefault(h => h.Level == 1);
        var title = titleBlock is null ? Path.GetFileNameWithoutExtension(path) : Plain(titleBlock);
        var description = header.Description;
        if (string.IsNullOrWhiteSpace(description))
        {
            var intro = document.OfType<ParagraphBlock>().FirstOrDefault(p => p.Span.Start > (titleBlock?.Span.End ?? -1));
            description = intro is null ? "" : string.Concat(Plain(intro).EnumerateRunes().Take(200));
        }

        var starts = new List<(int Offset, string Id, string Heading)> { (0, "preamble", title) };
        var used = new HashSet<string>(StringComparer.Ordinal) { "preamble" };
        var content = new List<StringBuilder> { new() };
        foreach (var block in document)
        {
            if (block is HeadingBlock { Level: 2 or 3 } heading)
            {
                var textHeading = Plain(heading);
                var slug = Slug(textHeading);
                var unique = slug;
                for (var suffix = 2; !used.Add(unique); suffix++) unique = $"{slug}-{suffix}";
                starts.Add((heading.Span.Start, unique, textHeading));
                content.Add(new());
            }
            else if (block != titleBlock)
                content[^1].AppendLine(Plain(block));
        }

        if (starts.Count > 1 && markdown.AsSpan(0, starts[1].Offset).IsWhiteSpace())
        {
            starts.RemoveAt(0);
            content.RemoveAt(0);
        }
        var sections = starts.Select((start, i) => new ContextSection(start.Id, start.Heading,
            content[i].ToString().Trim())).ToArray();
        var readSections = starts.Select((start, i) => new ContextReadSection(start.Id, start.Heading,
            markdown[start.Offset..(i + 1 < starts.Count ? starts[i + 1].Offset : markdown.Length)])).ToArray();
        var note = new ContextNote(id, path, title, description, header.Aliases, header.Projects, header.Symbols,
            sections, modified);
        var links = ((MarkdownObject)document).Descendants<LinkInline>().Select(l => l.Url).OfType<string>().ToArray();
        return new(new(note, markdown, readSections, []), links);
    }

    private static string Plain(Block block)
    {
        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer)
        {
            EnableHtmlForBlock = false, EnableHtmlForInline = false, EnableHtmlEscape = false
        };
        renderer.Render(block);
        return writer.ToString().Trim();
    }

    private static string Slug(string heading)
    {
        var slug = new StringBuilder();
        var separator = false;
        foreach (var rune in heading.EnumerateRunes())
        {
            if (!Rune.IsLetterOrDigit(rune)) { separator = slug.Length > 0; continue; }
            if (slug.Length >= 96) break;
            if (separator) slug.Append('-');
            slug.Append(Rune.ToLowerInvariant(rune));
            separator = false;
        }
        return slug.Length == 0 ? "section" : slug.ToString();
    }

    private static string Clean(MarkdownDocument document, string markdown)
    {
        var spans = new List<Markdig.Syntax.SourceSpan>();
        foreach (var node in ((MarkdownObject)document).Descendants())
        {
            if (node is LinkInline { IsImage: true } || node is HtmlInline html && html.Tag.StartsWith("<!--", StringComparison.Ordinal))
                spans.Add(new(node.Span.Start, node.Span.End));
            else if (node is HtmlBlock block)
            {
                var end = block.Span.End + 1;
                for (var i = block.Span.Start; i < end;)
                {
                    var open = markdown.IndexOf("<!--", i, end - i, StringComparison.Ordinal);
                    if (open < 0) break;
                    var close = markdown.IndexOf("-->", open + 4, end - open - 4, StringComparison.Ordinal);
                    i = close < 0 ? end : close + 3;
                    spans.Add(new(open, i - 1));
                }
            }
        }
        if (spans.Count == 0) return markdown;
        var cleaned = new StringBuilder(markdown.Length);
        var offset = 0;
        foreach (var span in spans.OrderBy(s => s.Start))
        {
            if (span.Start >= offset) cleaned.Append(markdown.AsSpan(offset, span.Start - offset));
            offset = Math.Max(offset, span.End + 1);
        }
        return cleaned.Append(markdown.AsSpan(offset)).ToString();
    }
}
