using Library.MCP.DataModels;

namespace Library.MCP.Tools;

internal static class XamlViews
{
    internal static object Brief(LibraryEntry entry, string? obsolete = null)
    {
        var xaml = (XamlDetails)entry.Details;
        return new { entry.Id, entry.Language, entry.Kind, entry.Name, entry.Project, xaml.LogicalPath,
            xaml.Key, xaml.TargetType, xaml.DataType, xaml.MergeUri, obsolete };
    }

    internal static object Full(LibraryEntry entry, LibrarySymbol? viewType, string? relativePath = null)
    {
        var xaml = (XamlDetails)entry.Details;
        var span = entry.SourceSpan!;
        return new { entry.Id, entry.Language, entry.Kind, entry.Name, entry.Project, xaml.LogicalPath,
            xaml.ElementType, xClass = xaml.ClassName, xaml.Key, xaml.TargetType, xaml.DataType,
            xaml.DictionaryId, xaml.MergeUri, filePath = relativePath ?? span.FilePath, span.StartLine, span.EndLine,
            clrNamespace = viewType?.Namespace, assemblyName = viewType?.Project, xmlns = SymbolViews.Xmlns(viewType) };
    }

    internal static SourceResult Source(LibraryEntry entry)
    {
        var xaml = (XamlDetails)entry.Details;
        var location = entry.SourceSpan!;
        var total = location.EndLine - location.StartLine + 1;
        var truncated = total > SourceResult.MaxLines;
        var end = xaml.EndOffset;
        if (truncated)
        {
            end = xaml.Document.LineStart(location.StartLine + SourceResult.MaxLines);
            if (xaml.Document.Text[end - 1] == '\n')
                end--;
            if (end > xaml.StartOffset && xaml.Document.Text[end - 1] == '\r')
                end--;
        }
        return new(entry.Id, location.FilePath, location.StartLine, location.EndLine, truncated,
            truncated ? total : null, null, xaml.Document.Text[xaml.StartOffset..end]);
    }
}
