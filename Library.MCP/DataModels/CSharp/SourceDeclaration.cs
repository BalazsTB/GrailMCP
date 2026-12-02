using Microsoft.CodeAnalysis.Text;

namespace Library.MCP.DataModels;

internal sealed record DeclarationPart(string FilePath, SourceText Text, int Start, int End)
{
    internal int StartLine => Text.Lines.GetLineFromPosition(Start).LineNumber + 1;
    internal int EndLine => Text.Lines.GetLineFromPosition(Math.Max(Start, End - 1)).LineNumber + 1;
}

internal sealed record SourceDeclaration(string Id, string Name, string Accessibility, string DeclaringType,
    string Signature, string Project, IReadOnlyList<DeclarationPart> Parts);
