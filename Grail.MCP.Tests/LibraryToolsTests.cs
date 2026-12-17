using System.Text.Json;
using Grail.MCP.Indexing.Models;
using Grail.MCP.Indexing.CSharp;
using Grail.MCP.Indexing.Refresh;
using Grail.MCP.Indexing.Snapshots;
using Grail.MCP.Control;
using Microsoft.CodeAnalysis.Text;
using ModelContextProtocol.Protocol;
using Grail.MCP.Tools.CSharp;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grail.MCP.Tests;

public sealed class LibraryToolsTests : IDisposable
{
    private const string PrintingCode = """
        namespace Lib.Printing
        {
            /// <summary>Sends documents to a printer.</summary>
            public class Printer
            {
                /// <summary>Prints a document.</summary>
                public void Print(string document) { }

                [System.Obsolete("Use Print.")]
                public void PrintOld() { }
            }

            public class LaserPrinter : Printer
            {
                public void Calibrate() { }
            }

            public static class PrinterExtensions
            {
                /// <summary>Prints the document twice.</summary>
                public static void PrintTwice(this Printer printer, string document) { }
            }

            public class Job { }
        }

        namespace Lib.Other
        {
            public class Job { }
        }
        """;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "LibraryMcpTests", Guid.NewGuid().ToString("N"));
    private readonly string _sourcePath;
    private readonly LibraryTools _tools;

    public LibraryToolsTests()
    {
        Directory.CreateDirectory(_directory);
        _sourcePath = Path.Combine(_directory, "Printing.cs");
        File.WriteAllText(_sourcePath, PrintingCode);
        var index = new LibraryIndex(TestCompilation.Extract((_sourcePath, PrintingCode)));
        _tools = CreateTools(Task.FromResult(index), TimeSpan.FromSeconds(5));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task SearchLibrary_ReturnsBriefResultsWithoutEmptyFields()
    {
        var root = Parse(await _tools.SearchLibrary("print"));

        Assert.True(root.GetProperty("totalMatches").GetInt32() >= 5);
        var printer = Result(root, "Printer");
        Assert.Equal("T:Lib.Printing.Printer", printer.GetProperty("id").GetString());
        Assert.Equal("Class", printer.GetProperty("kind").GetString());
        Assert.Equal("Lib.Printing", printer.GetProperty("namespace").GetString());
        Assert.Equal("Sends documents to a printer.", printer.GetProperty("summary").GetString());
        Assert.False(printer.TryGetProperty("searchText", out _));
        Assert.False(Result(root, "Calibrate").TryGetProperty("summary", out _));
        Assert.Equal("Use Print.", Result(root, "PrintOld").GetProperty("obsolete").GetString());
    }

    [Fact]
    public async Task SearchLibrary_FiltersByKindAndLimits()
    {
        var root = Parse(await _tools.SearchLibrary("print", kind: "Method", limit: 1));

        Assert.Equal(4, root.GetProperty("totalMatches").GetInt32());
        Assert.Equal("Print", Assert.Single(root.GetProperty("results").EnumerateArray()).GetProperty("name").GetString());
    }

    [Fact]
    public async Task GetSymbol_ReturnsFullDetails()
    {
        var root = Parse(await _tools.GetSymbol("Print"));

        Assert.Equal(1, root.GetProperty("totalMatches").GetInt32());
        var print = Assert.Single(root.GetProperty("results").EnumerateArray());
        Assert.Equal("Lib.Printing.Printer.Print", print.GetProperty("fullName").GetString());
        Assert.Contains("<summary>Prints a document.</summary>", print.GetProperty("documentation").GetString());
        Assert.Equal(_sourcePath, print.GetProperty("filePath").GetString());
        Assert.Equal("T:Lib.Printing.Printer", print.GetProperty("containingTypeId").GetString());
        Assert.False(print.TryGetProperty("searchText", out _));
        Assert.False(print.TryGetProperty("baseTypes", out _));
    }

    [Fact]
    public async Task GetSymbol_ReturnsAHintWhenNothingMatches()
    {
        var root = Parse(await _tools.GetSymbol("Scanner"));

        Assert.Equal(0, root.GetProperty("totalMatches").GetInt32());
        Assert.Contains("search_library", root.GetProperty("hint").GetString());
    }

    [Fact]
    public async Task Tools_KeepAngleBracketsAndQuotesReadable()
    {
        var symbol = Text(await _tools.GetSymbol("Print"));
        var source = Text(await _tools.GetSource("PrintOld"));

        Assert.Contains("<summary>Prints a document.</summary>", symbol);
        Assert.Contains("[System.Obsolete(\\\"Use Print.\\\")]", source);
    }

    [Fact]
    public async Task ListNamespaces_ReturnsNamespacesWithTypeCounts()
    {
        var namespaces = Parse(await _tools.ListNamespaces()).GetProperty("namespaces").EnumerateArray()
            .Select(n => n.GetProperty("namespace").GetString() + "=" + n.GetProperty("typeCount").GetInt32());

        Assert.Equal(["Lib.Other=1", "Lib.Printing=4"], namespaces);
    }

    [Fact]
    public async Task GetNamespace_PagesTypesOrderedByName()
    {
        var root = Parse(await _tools.GetNamespace("lib.printing", offset: 1, limit: 2));

        Assert.Equal(4, root.GetProperty("total").GetInt32());
        Assert.Equal(1, root.GetProperty("offset").GetInt32());
        Assert.Equal(["LaserPrinter", "Printer"], Names(root.GetProperty("results")));
    }

    [Fact]
    public async Task GetNamespace_ReturnsAHintForAnUnknownNamespace()
    {
        var root = Parse(await _tools.GetNamespace("Lib.Missing"));

        Assert.Equal(0, root.GetProperty("total").GetInt32());
        Assert.Contains("list_namespaces", root.GetProperty("hint").GetString());
    }

    [Fact]
    public async Task FindExtensionMethods_IncludesExtensionsOfBaseTypes()
    {
        var root = Parse(await _tools.FindExtensionMethods("LaserPrinter"));

        Assert.Equal("Lib.Printing.LaserPrinter", root.GetProperty("type").GetString());
        var match = Assert.Single(root.GetProperty("matches").EnumerateArray());
        Assert.Equal("Lib.Printing.Printer", match.GetProperty("matchedOn").GetString());
        Assert.Equal("PrintTwice", match.GetProperty("method").GetProperty("name").GetString());
        Assert.Empty(root.GetProperty("genericReceiver").EnumerateArray());
        Assert.False(root.TryGetProperty("hint", out _));
        Assert.False(root.TryGetProperty("receiverTypes", out _));
    }

    [Fact]
    public async Task FindExtensionMethods_ReturnsCandidatesForAnAmbiguousName()
    {
        var root = Parse(await _tools.FindExtensionMethods("Job"));

        Assert.True(root.GetProperty("ambiguous").GetBoolean());
        Assert.Equal(2, root.GetProperty("candidates").GetArrayLength());
        Assert.Contains("id of one candidate", root.GetProperty("hint").GetString());
    }

    [Fact]
    public async Task FindExtensionMethods_ListsReceiverTypesForATypeOutsideTheLibrary()
    {
        var root = Parse(await _tools.FindExtensionMethods("string"));

        Assert.Equal("System.String", root.GetProperty("type").GetString());
        Assert.Empty(root.GetProperty("matches").EnumerateArray());
        Assert.Equal(["Lib.Printing.Printer"], root.GetProperty("receiverTypes").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("not an indexed library type", root.GetProperty("hint").GetString());
    }

    [Fact]
    public async Task GetTypeMembers_ReturnsDeclaredAndInheritedMembers()
    {
        var root = Parse(await _tools.GetTypeMembers("LaserPrinter"));

        Assert.Equal("Lib.Printing.LaserPrinter", root.GetProperty("type").GetProperty("fullName").GetString());
        Assert.Equal(["Calibrate"], Names(root.GetProperty("declared")));
        var inherited = Assert.Single(root.GetProperty("inherited").EnumerateArray());
        Assert.Equal("Lib.Printing.Printer", inherited.GetProperty("declaringType").GetString());
        Assert.Equal(["Print", "PrintOld"], Names(inherited.GetProperty("members")));
        Assert.False(inherited.GetProperty("members")[0].GetProperty("isStatic").GetBoolean());
        Assert.Equal(["System.Object"], root.GetProperty("externalBaseTypes").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task GetTypeMembers_OmitsInheritedMembersWhenNotRequested()
    {
        var root = Parse(await _tools.GetTypeMembers("LaserPrinter", includeInherited: false));

        Assert.False(root.TryGetProperty("inherited", out _));
    }

    [Fact]
    public async Task GetTypeMembers_ReturnsSuggestionsOrCandidates()
    {
        var notFound = Parse(await _tools.GetTypeMembers("Print"));
        Assert.False(notFound.GetProperty("found").GetBoolean());
        Assert.Contains("Printer", Names(notFound.GetProperty("suggestions")));

        var ambiguous = Parse(await _tools.GetTypeMembers("Job"));
        Assert.True(ambiguous.GetProperty("ambiguous").GetBoolean());
        Assert.Contains("id of one candidate", ambiguous.GetProperty("hint").GetString());

        var byId = Parse(await _tools.GetTypeMembers("T:Lib.Other.Job"));
        Assert.Equal("Lib.Other.Job", byId.GetProperty("type").GetProperty("fullName").GetString());
    }

    [Fact]
    public async Task GetSource_ReturnsTheDeclarationWithItsDocComment()
    {
        var root = Parse(await _tools.GetSource("Print"));

        Assert.Equal(_sourcePath, root.GetProperty("filePath").GetString());
        Assert.Equal(TestCompilation.LineOf(PrintingCode, "<summary>Prints a document."), root.GetProperty("startLine").GetInt32());
        Assert.False(root.GetProperty("truncated").GetBoolean());
        Assert.Equal(
            "        /// <summary>Prints a document.</summary>\n        public void Print(string document) { }",
            root.GetProperty("source").GetString());
    }

    [Fact]
    public async Task GetSource_ReturnsCandidatesForAnAmbiguousName()
    {
        var root = Parse(await _tools.GetSource("Job"));

        Assert.True(root.GetProperty("ambiguous").GetBoolean());
        Assert.Equal(2, root.GetProperty("totalMatches").GetInt32());
        Assert.Equal(2, root.GetProperty("candidates").GetArrayLength());
        Assert.Contains("id of one candidate", root.GetProperty("hint").GetString());
    }

    /// <summary>
    /// Renaming or deleting the current file cannot change the bytes returned for a pinned symbol.
    /// </summary>
    [Fact]
    public async Task SourceIsBoundToThePublishedRevision()
    {
        File.WriteAllText(_sourcePath, PrintingCode.Replace("Print(", "Wrong("));
        var source = Parse(await _tools.GetSource("Print", "test:1"));
        Assert.Contains("Print(", source.GetProperty("source").GetString());
        Assert.Equal("test:1", source.GetProperty("index").GetProperty("revision").GetString());
        File.Delete(_sourcePath);
        Assert.Equal(source.GetRawText(), Parse(await _tools.GetSource("Print")).GetRawText());
        var mismatch = await _tools.GetSource("Print", "test:2");
        Assert.True(mismatch.IsError);
        Assert.Equal("revision_mismatch", Parse(mismatch).GetProperty("code").GetString());
    }

    [Fact]
    public void SourceReader_TruncatesLongDeclarations()
    {
        var path = Path.Combine(_directory, "Big.cs");
        File.WriteAllLines(path, Enumerable.Range(1, 450).Select(i => $"// line {i}"));
        var symbol = TestSymbols.Type("Lib.Big") with { FilePath = path, StartLine = 1, EndLine = 450, Source = SourceText.From(File.ReadAllText(path)) };

        var result = Assert.IsType<SourceResult>(SourceReader.Read(symbol));

        Assert.True(result.Truncated);
        Assert.Equal(450, result.TotalLines);
        Assert.Equal(400, result.Source.Split('\n').Length);
    }

    [Fact]
    public void SourceReader_ReturnsErrorsForMissingLocationsAndFiles()
    {
        var symbol = TestSymbols.Type("Lib.Big");

        Assert.Equal("No source location for T:Lib.Big.", Assert.IsType<ErrorResult>(SourceReader.Read(symbol)).Error);

        var missing = symbol with { FilePath = Path.Combine(_directory, "Missing.cs"), StartLine = 1, EndLine = 2 };
        Assert.StartsWith("Cannot read", Assert.IsType<ErrorResult>(SourceReader.Read(missing)).Error);
    }

    [Fact]
    public async Task Tools_ReportAnIndexThatIsStillBuilding()
    {
        var tools = CreateTools(new TaskCompletionSource<LibraryIndex>().Task, TimeSpan.FromMilliseconds(50));

        var root = Parse(await tools.SearchLibrary("print"));

        Assert.Equal("Index is still building. Retry shortly.", root.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Tools_ReportAnIndexThatFailed()
    {
        var tools = CreateTools(Task.FromException<LibraryIndex>(new InvalidOperationException("boom")), TimeSpan.FromSeconds(5));

        var root = Parse(await tools.ListNamespaces());

        Assert.Equal("Index unavailable: boom", root.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Tools_ReportAnIndexThatFailedWithATimeout()
    {
        var tools = CreateTools(Task.FromException<LibraryIndex>(new TimeoutException("MSBuild timed out")), TimeSpan.FromSeconds(5));

        var root = Parse(await tools.ListNamespaces());

        Assert.Equal("Index unavailable: MSBuild timed out", root.GetProperty("error").GetString());
    }

    private static LibraryTools CreateTools(Task<LibraryIndex> index, TimeSpan waitTimeout) =>
        new(new FakeIndexSource(index), new IndexOptions("Library.slnx", waitTimeout), NullLogger<LibraryTools>.Instance);

    /// <summary>
    /// Returns the text representation exposed to older hosts.
    /// </summary>
    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    /// <summary>
    /// Verifies agreement between both representations on each call.
    /// </summary>
    private static JsonElement Parse(CallToolResult result)
    {
        Assert.Equal(Text(result), result.StructuredContent!.Value.GetRawText());
        return result.StructuredContent.Value;
    }

    private static JsonElement Result(JsonElement root, string name) =>
        root.GetProperty("results").EnumerateArray().Single(r => r.GetProperty("name").GetString() == name);

    private static string[] Names(JsonElement array) =>
        array.EnumerateArray().Select(e => e.GetProperty("name").GetString()!).ToArray();

    /// <summary>
    /// Supplies a controlled compilation or failure to each tool.
    /// </summary>
    private sealed class FakeIndexSource(Task<LibraryIndex> index) : IIndexSource
    {
        public IndexStatus Status => new(IndexState.Ready, "test:1");

        /// <inheritdoc/>
        public async Task<IndexSnapshot> GetSnapshotAsync(CancellationToken cancellationToken) =>
            new("test:1", DateTimeOffset.UnixEpoch, await index.WaitAsync(cancellationToken), 1, 1, 0, 0, TimeSpan.Zero);
    }
}
