using Library.MCP.DataModels;
using Microsoft.CodeAnalysis.Text;

namespace Library.MCP.Tools;

public sealed record SourceRange(int StartLine, int EndLine);

internal static class SourcePages
{
    internal const int MaxBytes = 8192;

    internal static object Read(LibraryEntry? entry, SourceDeclaration? declaration, string mode,
        int? part, SourceRange? range, int cursor)
    {
        if (mode is not ("auto" or "text" or "outline") || cursor < 0)
            return new ErrorResult("Use mode auto, outline or text and a nonnegative cursor.");
        if (range is not null && (range.StartLine < 1 || range.EndLine < range.StartLine))
            return new ErrorResult("Use an inclusive one-based range with endLine >= startLine.");

        var type = entry?.Details as LibrarySymbol;
        var id = declaration?.Id ?? entry!.Id;
        IReadOnlyList<DeclarationPart> parts;
        if (declaration is not null) parts = declaration.Parts;
        else if (entry?.Details is XamlDetails xaml)
            parts = [new(entry.SourceSpan!.FilePath, xaml.Document.Source, xaml.StartOffset, xaml.EndOffset)];
        else if (type is { FilePath: { } file, StartLine: >= 1, EndLine: { } endLine })
        {
            try
            {
                var snapshot = SourceText.From(File.ReadAllText(file));
                if (type.StartLine > snapshot.Lines.Count || endLine < type.StartLine)
                    return new ErrorResult($"The source location of {id} is outside {file}.");
                parts = [new(file, snapshot, snapshot.Lines[type.StartLine.Value - 1].Start,
                    snapshot.Lines[Math.Min(endLine, snapshot.Lines.Count) - 1].End)];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new ErrorResult($"Cannot read {file}: {ex.Message}");
            }
        }
        else return new ErrorResult($"No source location for {id}.");
        if (parts.Count == 0 || part is < 1 || part > parts.Count)
            return new ErrorResult($"Choose a part from 1 to {parts.Count}.");

        if (mode == "outline" || parts.Count > 1 && part is null)
            return Outline(id, parts, type?.SourceMembers ?? [], part, cursor);
        var selected = parts[(part ?? 1) - 1];
        if (range is not null && (range.StartLine < selected.StartLine || range.EndLine > selected.EndLine))
            return new ErrorResult($"The requested range must be within lines {selected.StartLine} through {selected.EndLine} of this part.");
        var lines = selected.Text.Lines;
        var start = range is null ? selected.Start : Math.Max(selected.Start, lines[range.StartLine - 1].Start);
        var end = range is null ? selected.End : Math.Min(selected.End, lines[range.EndLine - 1].End);
        if (cursor > end - start) return new ErrorResult("The source cursor is outside the requested range.");
        var from = start + cursor;
        if (from < end && char.IsLowSurrogate(selected.Text[from])) return new ErrorResult("The cursor splits a character.");
        var firstLine = lines.GetLineFromPosition(from).LineNumber + 1;
        var lastLine = range?.EndLine ?? selected.EndLine;
        var maxEnd = lastLine - firstLine < SourceResult.MaxLines ? end : lines[firstLine + SourceResult.MaxLines - 2].End;
        var project = declaration?.Project ?? entry!.Project;
        object Page(int stop)
        {
            var truncated = stop < end;
            var source = selected.Text.ToString(TextSpan.FromBounds(from, stop));
            if (declaration is not null && mode == "auto" && !truncated && cursor == 0)
                source = source.ReplaceLineEndings("\n");
            return new { id, project, filePath = selected.FilePath, part = part ?? 1, startLine = firstLine,
                endLine = lastLine, pageEndLine = lines.GetLineFromPosition(Math.Max(from, stop - 1)).LineNumber + 1, truncated,
                totalLines = truncated ? (int?)(lastLine - (range?.StartLine ?? selected.StartLine) + 1) : null,
                source,
                next = truncated ? new { name = id, mode = "text", part = part ?? 1, range, cursor = stop - start } : null };
        }
        var initialEnd = from + Math.Min(maxEnd - from, MaxBytes);
        if (initialEnd < end && char.IsLowSurrogate(selected.Text[initialEnd])) initialEnd--;
        var initial = Page(initialEnd);
        if (initialEnd == end && LibraryTools.ByteSize(initial) <= MaxBytes) return initial;
        if (mode == "auto" && type?.IsType == true && range is null && cursor == 0)
            return Outline(id, parts, type.SourceMembers, part, 0);
        if (LibraryTools.ByteSize(initial) <= MaxBytes) return initial;
        var low = from;
        var high = initialEnd;
        while (low < high)
        {
            var mid = low + (high - low + 1) / 2;
            if (LibraryTools.ByteSize(Page(mid)) <= MaxBytes) low = mid;
            else high = mid - 1;
        }
        if (low < end && char.IsLowSurrogate(selected.Text[low])) low--;
        return low > from ? Page(low) : new ErrorResult("The source location exceeds the response budget.");
    }

    internal static object Candidates<T>(IReadOnlyList<T> values, Func<T, object> describe, string hint)
    {
        var candidates = new List<object>();
        var result = new { ambiguous = true, totalMatches = values.Count, candidates, hint };
        foreach (var item in values.Take(20))
        {
            candidates.Add(describe(item));
            if (LibraryTools.ByteSize(result) <= MaxBytes) continue;
            candidates.RemoveAt(candidates.Count - 1);
            break;
        }
        return result;
    }

    private static object Outline(string id, IReadOnlyList<DeclarationPart> parts,
        IReadOnlyList<SourceDeclaration> members, int? selectedPart, int cursor)
    {
        var rows = new List<object>();
        for (var i = 0; i < parts.Count; i++)
        {
            if (selectedPart is not null && selectedPart != i + 1) continue;
            var part = parts[i];
            rows.Add(new { part = i + 1, part.FilePath, part.StartLine, part.EndLine });
            foreach (var item in members.SelectMany(m => m.Parts.Where(p => p.FilePath == part.FilePath &&
                         p.Start >= part.Start && p.End <= part.End).Select(p => (Member: m, Part: p))).OrderBy(x => x.Part.Start))
                rows.Add(new { part = i + 1, item.Member.Id, item.Member.Name, item.Member.Accessibility, item.Member.DeclaringType,
                    item.Member.Signature, item.Part.StartLine, item.Part.EndLine });
        }
        if (cursor > rows.Count) return new ErrorResult("The outline cursor is outside this declaration.");
        object Page(int count) => new { id, mode = "outline", total = rows.Count, outline = rows.Skip(cursor).Take(count),
            next = cursor + count < rows.Count ? new { name = id, mode = "outline", part = selectedPart, cursor = cursor + count } : null };
        var low = 0;
        var high = Math.Min(rows.Count - cursor, SourceResult.MaxLines);
        while (low < high)
        {
            var mid = low + (high - low + 1) / 2;
            if (LibraryTools.ByteSize(Page(mid)) <= MaxBytes) low = mid;
            else high = mid - 1;
        }
        if (low == 0 && cursor < rows.Count) return new { id, mode = "outline", total = rows.Count,
            outline = new[] { new { omitted = "Declaration signature exceeds page budget.", row = cursor } },
            next = cursor + 1 < rows.Count ? new { name = id, mode = "outline", part = selectedPart, cursor = cursor + 1 } : null };
        return Page(low);
    }
}
