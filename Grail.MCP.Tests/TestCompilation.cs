using Grail.MCP.Indexing.Models;
using Grail.MCP.Indexing.CSharp;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Grail.MCP.Tests;

/// <summary>Builds in-memory compilations for extractor tests.</summary>
internal static class TestCompilation
{
    private static readonly MetadataReference[] References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path =>
            {
                var name = Path.GetFileNameWithoutExtension(path);
                return name.StartsWith("System", StringComparison.Ordinal) || name is "mscorlib" or "netstandard";
            })
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();

    /// <param name="files">Pairs of file path and source code.</param>
    public static Compilation Create(params (string Path, string Code)[] files)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest, DocumentationMode.Parse);
        var trees = files.Select(f => CSharpSyntaxTree.ParseText(f.Code, parseOptions, f.Path));
        return CSharpCompilation.Create(
            "TestLibrary",
            trees,
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    public static IReadOnlyList<LibrarySymbol> Extract(params (string Path, string Code)[] files) =>
        SymbolExtractor.Extract(Create(files));

    /// <summary>1-based number of the first line that contains <paramref name="text"/>.</summary>
    public static int LineOf(string code, string text)
    {
        var lines = code.Replace("\r\n", "\n").Split('\n');
        var index = Array.FindIndex(lines, line => line.Contains(text, StringComparison.Ordinal));
        if (index < 0)
            throw new ArgumentException($"Text not found: {text}");
        return index + 1;
    }
}
