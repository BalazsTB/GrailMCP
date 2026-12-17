using Grail.MCP.Indexing.Models;

namespace Grail.MCP.Tools.CSharp;

/// <summary>
/// An excerpt with its original path and inclusive line range.
/// </summary>
public sealed record SourceResult(
    string Id,
    string FilePath,
    int StartLine,
    int EndLine,
    bool Truncated,
    int? TotalLines,
    IReadOnlyList<string>? OtherFiles,
    string Source);

/// <summary>
/// Reads the declaration source of a symbol for get_source.
/// </summary>
public static class SourceReader
{
    public const int MaxLines = 400;

    /// <summary>
    /// Returns a <see cref="SourceResult"/> or an <see cref="ErrorResult"/>.
    /// </summary>
    public static object Read(LibrarySymbol symbol)
    {
        if (symbol.FilePath is null || symbol.StartLine is null || symbol.EndLine is null)
            return new ErrorResult($"No source location for {symbol.Id}.");

        if (symbol.Source is null)
            return new ErrorResult($"Cannot read indexed source for {symbol.Id}.");
        var lines = symbol.Source.Lines;

        var start = symbol.StartLine.Value;
        var end = symbol.EndLine.Value;
        if (start < 1 || start > end || end > lines.Count)
            return new ErrorResult($"The source location of {symbol.Id} is outside {symbol.FilePath}.");

        var totalLines = end - start + 1;
        var truncated = totalLines > MaxLines;
        var shown = Enumerable.Range(start - 1, Math.Min(totalLines, MaxLines)).Select(i => lines[i].ToString());

        return new SourceResult(
            symbol.Id,
            symbol.FilePath,
            start,
            end,
            truncated,
            truncated ? totalLines : null,
            symbol.OtherFilePaths.Count > 0 ? symbol.OtherFilePaths : null,
            string.Join("\n", shown));
    }
}
