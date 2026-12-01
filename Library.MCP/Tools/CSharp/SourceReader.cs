using Library.MCP.DataModels;

namespace Library.MCP.Tools;

public sealed record SourceResult(
    string Id,
    string FilePath,
    int StartLine,
    int EndLine,
    bool Truncated,
    int? TotalLines,
    IReadOnlyList<string>? OtherFiles,
    string Source);

/// <summary>Reads the declaration source of a symbol for get_source.</summary>
public static class SourceReader
{
    public const int MaxLines = 400;

    /// <summary>Returns a <see cref="SourceResult"/> or an <see cref="ErrorResult"/>.</summary>
    public static object Read(LibrarySymbol symbol)
    {
        if (symbol.FilePath is null || symbol.StartLine is null || symbol.EndLine is null)
            return new ErrorResult($"No source location for {symbol.Id}.");

        string[] lines;
        try
        {
            lines = File.ReadAllLines(symbol.FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ErrorResult($"Cannot read {symbol.FilePath}: {ex.Message}");
        }

        var start = symbol.StartLine.Value;
        var end = Math.Min(symbol.EndLine.Value, lines.Length);
        if (start < 1 || start > end)
            return new ErrorResult($"The source location of {symbol.Id} is outside {symbol.FilePath}.");

        var totalLines = end - start + 1;
        var truncated = totalLines > MaxLines;
        var shown = lines.Skip(start - 1).Take(truncated ? MaxLines : totalLines);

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
