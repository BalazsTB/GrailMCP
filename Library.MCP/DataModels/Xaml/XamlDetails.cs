namespace Library.MCP.DataModels;

/// <summary>The physical file can be linked into the assembly under a different resource path.</summary>
public sealed record XamlFile(string FilePath, string LogicalPath, bool UsageOnly = false);

public sealed record XamlDetails(
    string LogicalPath, string ElementType, string? ClassName, string? Key, string? TargetType, string? DataType,
    string? DictionaryId, string? MergeUri, XamlDocument Document, int StartOffset, int EndOffset) : EntryDetails
{
    internal string Signature { get; } = $"{ElementType} {TargetType} {DataType}";
    internal string SearchText { get; } = $"{LogicalPath} {ClassName} {Key}".ToLowerInvariant();
}

/// <summary>One immutable snapshot shared by all entries from a XAML file.</summary>
public sealed class XamlDocument
{
    public string Text { get; }
    internal Microsoft.CodeAnalysis.Text.SourceText Source { get; }
    private readonly List<int> _lineStarts = [0];

    public XamlDocument(string text)
    {
        Text = text;
        Source = Microsoft.CodeAnalysis.Text.SourceText.From(text);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\r' or '\n'))
                continue;
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                i++;
            _lineStarts.Add(i + 1);
        }
    }

    public int LineStart(int line) => _lineStarts[line - 1];

    public int LineAt(int offset)
    {
        var index = _lineStarts.BinarySearch(offset);
        return index >= 0 ? index + 1 : ~index;
    }
}
