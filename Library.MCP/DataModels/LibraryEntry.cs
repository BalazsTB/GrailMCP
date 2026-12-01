namespace Library.MCP.DataModels;

public abstract record EntryDetails;

public sealed record SourceSpan(string FilePath, int StartLine, int EndLine);

/// <summary>The identity and source location shared by the three cross-language tools.</summary>
public sealed record LibraryEntry(
    string Id, string Language, string Kind, string Name, string Project, SourceSpan? SourceSpan, EntryDetails Details)
{
    public static LibraryEntry FromCSharp(LibrarySymbol symbol) =>
        new(symbol.Id, "CSharp", symbol.Kind, symbol.Name, symbol.Project,
            symbol is { FilePath: { } path, StartLine: { } start, EndLine: { } end } ? new(path, start, end) : null,
            symbol);
}
