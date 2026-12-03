using System.Security.Cryptography;
using System.Text;
using Library.MCP.DataModels;
using Library.MCP.Indexing;

namespace Library.MCP.Tools;

internal static class ContextPages
{
    private sealed record Section(string Id, string Heading);

    internal static object Read(ContextRead note, IReadOnlyList<string> symbols, string? section, string? sectionText,
        bool unknownSection, int part, string? expectedVersion, CancellationToken token)
    {
        var id = note.Note.Id;
        var text = unknownSection ? "" : sectionText ?? note.Markdown;
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(note.Markdown)));
        var version = $"{note.Note.LastModified.UtcTicks:X}-{digest[..16]}";
        if (expectedVersion is not null && version != expectedVersion)
            return new ErrorResult("The note changed between pages. Read part 1 again.");

        // The page sequence contains section descriptors, symbol IDs, related note IDs, then Markdown.
        // One long list of links can therefore continue on a later page just like the body.
        var outline = section is null || unknownSection;
        var sections = outline ? note.Sections.Select(s => new Section(s.Id, Short(s.Heading, 200))).ToArray() : [];
        var symbolIds = section is null ? symbols : [];
        var related = section is null ? note.RelatedIds : [];
        int symbolStart = sections.Length, relatedStart = symbolStart + symbolIds.Count;
        int bodyStart = relatedStart + related.Count, end = bodyStart + text.Length;
        for (int page = 1, start = 0; ; page++)
        {
            token.ThrowIfCancellationRequested();
            object Render(int stop)
            {
                int CountUntil(int boundary) => Math.Max(0, Math.Min(stop, boundary) - start);
                int Length(int offset, int boundary) => Math.Max(0, Math.Min(stop, boundary) - Math.Max(start, offset));
                bool truncated = stop < end;
                return new
                {
                    id, section, part = page, truncated,
                    error = unknownSection ? "Unknown section. Choose an ID from sections." : null,
                    title = outline && page == 1 ? Short(note.Note.Title, 256) : null,
                    description = outline && page == 1 ? Short(note.Note.Description, 512) : null,
                    sections = outline ? sections.Skip(start).Take(CountUntil(symbolStart)) : null,
                    symbols = section is null ? symbolIds.Skip(Math.Max(0, start - symbolStart)).Take(Length(symbolStart, relatedStart)) : null,
                    relatedNotes = section is null ? related.Skip(Math.Max(0, start - relatedStart)).Take(Length(relatedStart, bodyStart)) : null,
                    body = unknownSection ? null : text.Substring(Math.Max(0, start - bodyStart), Length(bodyStart, end)),
                    next = truncated ? new { id, section, part = page + 1, version } : null,
                };
            }
            int high = start + Math.Min(end - start, PageBudget.MaxBytes);
            // Finishing a note drops the continuation object. Test that smaller envelope first.
            if (high == end && PageBudget.Fits(Render(end)))
                return page == part ? Render(end) : new ErrorResult($"Choose a part from 1 to {page}.");
            int low = PageBudget.FindEnd(start, high, Render);
            if (low >= bodyStart && low < end && char.IsLowSurrogate(text[low - bodyStart])) low--;
            if (low <= start) return new ErrorResult("A note identifier exceeds the page budget. Select a section.");
            if (page == part) return Render(low);
            start = low;
        }
    }

    private static string Short(string text, int limit)
    {
        if (text.Length <= limit) return text;
        if (char.IsLowSurrogate(text[limit])) limit--;
        return text[..limit] + "…";
    }
}
