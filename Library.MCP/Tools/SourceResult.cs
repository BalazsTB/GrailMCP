namespace Library.MCP.Tools;

public sealed record SourceResult(
    string Id, string FilePath, int StartLine, int EndLine, bool Truncated, int? TotalLines,
    IReadOnlyList<string>? OtherFiles, string Source)
{
    public const int MaxLines = 400;
}

public sealed record ErrorResult(string Error);
