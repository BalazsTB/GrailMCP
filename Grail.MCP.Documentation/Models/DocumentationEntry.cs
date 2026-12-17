using System.Collections.Immutable;
using System.Text;

namespace Grail.MCP.Documentation.Models;

/// <summary>
/// An opted-in note with the exact Markdown captured during indexing, excluding front matter.
/// </summary>
public sealed record DocumentationEntry(string Id, GeneralMetadata Metadata, string Content,
    ImmutableArray<DocumentationSection> Sections)
{
    /// <summary>
    /// Pages one section or the complete body, preserving newlines and Unicode scalar boundaries.
    /// </summary>
    public (string Content, bool HasMore) Read(string? section, int part)
    {
        if (part < 1) throw new ArgumentException("Part must start at 1.");
        var start = 0;
        var end = Content.Length;
        if (section is not null)
        {
            var selected = Sections.FirstOrDefault(s => s.Id == section)
                ?? throw new ArgumentException("Unknown section. Use a section ID returned by search_library.");
            start = selected.Start;
            end = start + selected.Length;
        }

        for (var number = 1; ; number++)
        {
            var next = start;
            var remaining = 8192;
            var lastLine = start;
            foreach (var rune in Content.AsSpan(start, end - start).EnumerateRunes())
            {
                remaining -= rune.Utf8SequenceLength;
                if (remaining < 0) break;
                next += rune.Utf16SequenceLength;
                if (rune.Value == '\n') lastLine = next;
            }
            if (next < end && lastLine > start) next = lastLine;
            if (part == number) return (Content[start..next], next < end);
            if (next == end) throw new ArgumentException("Part is past the end of the document.");
            start = next;
        }
    }
}
