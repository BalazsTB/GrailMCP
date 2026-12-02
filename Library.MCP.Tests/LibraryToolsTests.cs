using System.Text.Json;
using Library.MCP.DataModels;
using Library.MCP.Indexing;
using Library.MCP.Tools;
using Microsoft.Extensions.Logging.Abstractions;

namespace Library.MCP.Tests;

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
        var root = Parse(await _tools.GetSymbol("Print", detail: "full"));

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
        var symbol = await _tools.GetSymbol("Print", detail: "full");
        var source = await _tools.GetSource("PrintOld");

        Assert.Contains("<summary>Prints a document.</summary>", symbol);
        Assert.Contains("[System.Obsolete(\\\"Use Print.\\\")]", source);
    }

    [Fact]
    public async Task ListNamespaces_ReturnsNamespacesWithTypeCounts()
    {
        var namespaces = Parse(await _tools.ListNamespaces()).EnumerateArray()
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
        var root = Parse(await _tools.GetTypeMembers("LaserPrinter", compact: false));

        Assert.Equal("Lib.Printing.LaserPrinter", root.GetProperty("type").GetProperty("fullName").GetString());
        Assert.Equal(["Calibrate"], Names(root.GetProperty("declared")));
        var inherited = Assert.Single(root.GetProperty("inherited").EnumerateArray());
        Assert.Equal("Lib.Printing.Printer", inherited.GetProperty("declaringType").GetString());
        Assert.Equal(["Print", "PrintOld"], Names(inherited.GetProperty("members")));
        Assert.False(inherited.GetProperty("members")[0].GetProperty("isStatic").GetBoolean());
        Assert.Equal(["System.Object"], root.GetProperty("externalBaseTypes").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task GetTypeMembers_PagesAcrossInheritedGroupsAndKeepsCompactRowsSmall()
    {
        var first = Parse(await _tools.GetTypeMembers("LaserPrinter", kind: "method", limit: 2));
        Assert.Equal(3, first.GetProperty("total").GetInt32());
        Assert.Equal(2, first.GetProperty("nextOffset").GetInt32());
        var declared = Assert.Single(first.GetProperty("declared").EnumerateArray());
        Assert.Equal(["signature", "summary"], declared.EnumerateObject().Select(p => p.Name));
        Assert.Contains("Calibrate", declared.GetProperty("signature").GetString());
        var next = Parse(await _tools.GetTypeMembers("LaserPrinter", kind: "Method", offset: 2));
        Assert.Empty(next.GetProperty("declared").EnumerateArray());
        Assert.Contains("PrintOld", next.GetProperty("inherited")[0].GetProperty("members")[0].GetProperty("signature").GetString());
        Assert.False(next.TryGetProperty("nextOffset", out _));
        var filtered = Parse(await _tools.GetTypeMembers("LaserPrinter", nameContains: "PrInT"));
        Assert.Equal(2, filtered.GetProperty("total").GetInt32());
        var own = Parse(await _tools.GetTypeMembers("LaserPrinter", declaredOnly: true, nameContains: "print"));
        Assert.Equal(0, own.GetProperty("total").GetInt32());
        Assert.False(own.TryGetProperty("inherited", out _));
    }

    [Fact]
    public async Task FindUsages_HandlesAmbiguousUnknownAndInvalidRequests()
    {
        var ambiguous = Parse(await _tools.FindUsages("Job"));
        Assert.True(ambiguous.GetProperty("ambiguous").GetBoolean());
        Assert.Equal(2, ambiguous.GetProperty("candidates").GetArrayLength());
        Assert.True(Parse(await _tools.FindUsages("Missing")).TryGetProperty("hint", out _));
        Assert.True(Parse(await _tools.FindUsages("Printer", "js")).TryGetProperty("error", out _));
        var empty = Parse(await _tools.FindUsages("Printer"));
        Assert.Empty(empty.GetProperty("results").EnumerateArray());
    }

    [Fact]
    public async Task FindUsages_BindsCSharpNamesAndSkipsDeclarationsGeneratedFilesAndText()
    {
        const string code = """
            namespace A { public class Sensor { public int Level { get; set; } } }
            namespace B { public class Level { } public class Sensor { public int Level { get; set; } } }
            namespace App
            {
                using First = A.Sensor;
                class Uses
                {
                    void Sample(First first, B.Sensor second)
                    {
                        first.Level = 7;
                        second.Level = 5;
                        _ = "first.Level";
                        // first.Level = 3;
                    }
                }
            }
            """;
        var compilation = TestCompilation.Create(("Readings.cs", code),
            ("Window.g.cs", "class Generated { int Read(A.Sensor sensor) => sensor.Level; }"));
        var provider = new IndexProvider(new("Test", TimeSpan.FromSeconds(10)),
            (_, _) => Task.FromResult<IReadOnlyList<LoadedProject>>([new("TestLibrary", compilation, [])]),
            NullLogger<IndexProvider>.Instance);
        await provider.StartAsync(default);
        var tools = CreateTools(provider.GetIndexAsync(default), TimeSpan.FromSeconds(10));
        var usages = Parse(await tools.FindUsages("A.Sensor.Level"));
        var hit = Assert.Single(usages.GetProperty("results").EnumerateArray());
        Assert.Equal("Readings.cs", hit.GetProperty("filePath").GetString());
        Assert.Equal(TestCompilation.LineOf(code, "first.Level = 7"), hit.GetProperty("line").GetInt32());
        var ambiguous = Parse(await tools.FindUsages("Level"));
        Assert.Equal(3, ambiguous.GetProperty("candidates").GetArrayLength());
    }

    [Fact]
    public async Task GetTypeMembers_OmitsInheritedMembersWhenNotRequested()
    {
        var root = Parse(await _tools.GetTypeMembers("LaserPrinter", includeInherited: false));

        Assert.False(root.TryGetProperty("inherited", out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TypeSearch_SharesMethodEvidenceAcrossOverloadsAndUsesTheEffectiveOverride(bool sqlite)
    {
        const string code = """
            public class Reader
            {
                /// <summary>Examines a legacy watermark.</summary>
                public virtual void Inspect() { }
            }
            public class Scanner : Reader
            {
                /// <remarks>Recovers the archival watermark.</remarks>
                public override void Inspect() { }
            }
            public class Archive
            {
                /// <summary>Recovers the archival contents.</summary>
                public void Read(int index) { }
                /// <summary>Recovers the archival contents.</summary>
                public void Read(string key) { }
                /// <summary>Recovers the archival contents.</summary>
                public void Read(byte[] key) { }
            }
            """;
        var compilation = TestCompilation.Create(("Scanner.cs", code));
        var provider = new IndexProvider(new("fixture", TimeSpan.FromSeconds(10), sqlite),
            (_, _) => Task.FromResult<IReadOnlyList<LoadedProject>>([new("TestLibrary", compilation, [])]),
            NullLogger<IndexProvider>.Instance);
        await provider.StartAsync(default);
        try
        {
            var tools = CreateTools(provider.GetIndexAsync(default), TimeSpan.FromSeconds(10));
            var top = Parse(await tools.SearchLibrary("archival watermark", "Type", 1)).GetProperty("results")[0];
            Assert.Equal("Scanner", top.GetProperty("name").GetString());
            Assert.Equal("M:Scanner.Inspect", top.GetProperty("matchedMember").GetProperty("id").GetString());
            var legacy = Parse(await tools.SearchLibrary("legacy", "Type")).GetProperty("results");
            Assert.Equal("Reader", Assert.Single(legacy.EnumerateArray()).GetProperty("name").GetString());
            var method = Parse(await tools.SearchLibrary("M:Scanner.Inspect")).GetProperty("results")[0];
            Assert.Equal("Method", method.GetProperty("kind").GetString());
        }
        finally { await provider.StopAsync(default); }
    }

    [Fact]
    public async Task MethodUsages_CountOnlyCallsBoundToTheRequestedDeclaration()
    {
        const string code = """
            using System;
            public interface ISink { void Emit(string message); }
            public interface IQueue : ISink { }
            public class Sink : ISink { public void Emit(string message) { } }
            class Job
            {
                void Run(IQueue queue, Sink sink, dynamic unknown)
                {
                    queue?.Emit("interface call");
                    sink.Emit("implementation call");
                    unknown.Emit("dynamic receiver");
                    sink.Emit(1);
                    Action<string> reference = sink.Emit;
                    _ = nameof(Sink.Emit);
                }
            }
            """;
        var compilation = TestCompilation.Create(("Job.cs", code), ("Generated.g.cs",
            "class Generated { void Run(Sink sink) => sink.Emit(string.Empty); }"));
        var provider = new IndexProvider(new("fixture", TimeSpan.FromSeconds(10)),
            (_, _) => Task.FromResult<IReadOnlyList<LoadedProject>>([new("TestLibrary", compilation, [])]),
            NullLogger<IndexProvider>.Instance);
        await provider.StartAsync(default);
        try
        {
            var tools = CreateTools(provider.GetIndexAsync(default), TimeSpan.FromSeconds(10));
            foreach (var (symbol, expression) in new[] { ("IQueue.Emit", "interface call"), ("Sink.Emit", "implementation call") })
            {
                var hit = Assert.Single(Parse(await tools.FindUsages(symbol)).GetProperty("results").EnumerateArray());
                Assert.Equal("Job.cs", hit.GetProperty("filePath").GetString());
                Assert.Equal(TestCompilation.LineOf(code, expression), hit.GetProperty("line").GetInt32());
            }
        }
        finally { await provider.StopAsync(default); }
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

    [Fact]
    public void SourceReader_TruncatesLongDeclarations()
    {
        var path = Path.Combine(_directory, "Big.cs");
        File.WriteAllLines(path, Enumerable.Range(1, 450).Select(i => $"// line {i}"));
        var symbol = TestSymbols.Type("Lib.Big") with { FilePath = path, StartLine = 1, EndLine = 450 };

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

    [Fact]
    public async Task SharedTools_DisambiguateKeysAndReturnOnlyTheSelectedSnapshot()
    {
        const string namespaces = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
        const string darkStyle = "<Style x:Key='AccentButton' TargetType='Button'><Setter Property='Padding' Value='12,6'/></Style>";
        var entries = new List<LibraryEntry>();
        foreach (var theme in new[] { "Dark", "Light" })
        {
            var markup = $"<ResourceDictionary {namespaces}>{darkStyle.Replace("12,6", theme == "Dark" ? "12,6" : "6,3")}</ResourceDictionary>";
            entries.AddRange(XamlExtractor.Extract("ThemeKit", new(Path.Combine(_directory, theme + ".xaml"), $"Themes/{theme}.xaml"), markup));
        }
        var tools = CreateTools(Task.FromResult(new LibraryIndex([], entries)), TimeSpan.FromSeconds(5));
        var search = Parse(await tools.SearchLibrary("AccentButton", "style", 1));
        Assert.Equal(2, search.GetProperty("totalMatches").GetInt32());
        var hit = Assert.Single(search.GetProperty("results").EnumerateArray());
        var id = hit.GetProperty("id").GetString()!;
        Assert.Equal("xaml:ThemeKit/Themes/Dark.xaml#key=AccentButton", id);
        Assert.Equal("Themes/Dark.xaml", hit.GetProperty("logicalPath").GetString());
        Assert.Equal("Button", hit.GetProperty("targetType").GetString());
        var candidates = Parse(await tools.GetSource("AccentButton")).GetProperty("candidates");
        Assert.Equal(["Themes/Dark.xaml", "Themes/Light.xaml"], candidates.EnumerateArray().Select(c => c.GetProperty("logicalPath").GetString()));
        var full = Result(Parse(await tools.GetSymbol(id)), "AccentButton");
        Assert.Equal("/ThemeKit;component/Themes/Dark.xaml", full.GetProperty("mergeUri").GetString());
        Assert.Equal(darkStyle, Parse(await tools.GetSource(id)).GetProperty("source").GetString());
        Assert.Equal(2, Parse(await tools.GetSymbol("AccentButton")).GetProperty("totalMatches").GetInt32());
        Assert.Equal(0, Parse(await tools.GetSymbol("accentButton")).GetProperty("totalMatches").GetInt32());
    }

    [Fact]
    public async Task XamlSource_CapsTheSnapshotAt400LinesAndKeepsTheFullEndLine()
    {
        var markup = "<Page xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>\r\n"
            + string.Concat(Enumerable.Repeat("  <Grid/>\r\n", 410)) + "</Page>";
        var entries = XamlExtractor.Extract("ThemeKit", new("Example.xaml", "Example.xaml"), markup);
        var tools = CreateTools(Task.FromResult(new LibraryIndex([], entries)), TimeSpan.FromSeconds(5));
        var result = Parse(await tools.GetSource(entries.Single().Id));
        Assert.True(result.GetProperty("truncated").GetBoolean());
        Assert.Equal(412, result.GetProperty("totalLines").GetInt32());
        Assert.Equal(412, result.GetProperty("endLine").GetInt32());
        Assert.Equal(string.Join("\r\n", markup.Split("\r\n").Take(400)), result.GetProperty("source").GetString());
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public async Task Search_GroupsConstructorDocumentationAndFlagsTheAssociatedObsoleteView()
    {
        const string code = """
            namespace Widgets;
            [System.Obsolete("Use NewPicker")]
            public class OldPicker
            {
                /// <summary>Construct from a calibration certificate.</summary>
                public OldPicker(string certificate) { }
                public OldPicker() { }
            }
            """;
        const string xaml = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Class="Widgets.OldPicker" />
            """;
        var entries = XamlExtractor.Extract("TestLibrary", new("OldPicker.xaml", "OldPicker.xaml"), xaml);
        var index = new LibraryIndex(TestCompilation.Extract(("OldPicker.cs", code)), entries);
        var tools = CreateTools(Task.FromResult(index), TimeSpan.FromSeconds(5));
        var byFunction = Parse(await tools.SearchLibrary("calibration certificate"));
        Assert.Equal("T:Widgets.OldPicker", Assert.Single(byFunction.GetProperty("results").EnumerateArray()).GetProperty("id").GetString());
        var hits = Parse(await tools.SearchLibrary("OldPicker")).GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(2, hits.Length);
        Assert.All(hits, h => Assert.Equal("Use NewPicker", h.GetProperty("obsolete").GetString()));
        var overloads = Parse(await tools.SearchLibrary("OldPicker", kind: "Constructor"));
        Assert.Equal(2, overloads.GetProperty("totalMatches").GetInt32());
    }

    [Fact]
    public async Task ExtensionLookup_BindsNestedNullableAndArrayReceiversExactly()
    {
        const string code = """
            namespace Charts;
            using System.Collections.Generic;
            public class Sample { }
            public static class Extensions
            {
                public static int Nested(this List<List<int>> value) => 1;
                public static int Scalar(this Sample value) => 2;
                public static int ArrayOnly(this Sample[] value) => 3;
                public static int NullableOnly(this int? value) => 4;
            }
            """;
        var compilation = TestCompilation.Create(("Extensions.cs", code));
        var provider = new IndexProvider(new("fixture", TimeSpan.FromSeconds(10)),
            (_, _) => Task.FromResult<IReadOnlyList<LoadedProject>>([new("TestLibrary", compilation, [])]),
            NullLogger<IndexProvider>.Instance);
        await provider.StartAsync(default);
        try
        {
            var tools = CreateTools(provider.GetIndexAsync(default), TimeSpan.FromSeconds(10));
            async Task<string[]> Matches(string receiver) =>
                Parse(await tools.FindExtensionMethods(receiver)).GetProperty("matches").EnumerateArray()
                    .Select(r => r.GetProperty("method").GetProperty("name").GetString()!).ToArray();
            Assert.Equal(["Nested"], await Matches("List<List<int>>"));
            Assert.Empty(await Matches("List<List<string>>"));
            Assert.Equal(["ArrayOnly"], await Matches("Charts.Sample[]"));
            Assert.Equal(["Scalar"], await Matches("Charts.Sample"));
            Assert.Equal(["NullableOnly"], await Matches("int?"));
        }
        finally
        {
            await provider.StopAsync(default);
        }
    }

    [Fact]
    public async Task SourcePages_KeepPrivatePartialDeclarationsAndUnicodeInTheIndexedSnapshot()
    {
        var content = string.Concat(Enumerable.Repeat("🚀\\\"", 2400));
        var literal = "\"\"\"start" + content + "end\"\"\"";
        var code = "namespace Charts;\npublic partial class Plot\n{\n    private string Describe() => " + literal + ";\n}";
        var file = Path.Combine(_directory, "Plot.cs");
        var extra = Path.Combine(_directory, "Plot.Other.cs");
        var symbols = TestCompilation.Extract((file, code), (extra, "namespace Charts; public partial class Plot { protected int Count => 7; }"));
        var tools = CreateTools(Task.FromResult(new LibraryIndex(symbols)), TimeSpan.FromSeconds(5));
        File.WriteAllText(file, "changed after indexing");
        var outline = Parse(await tools.GetSource("Plot"));
        Assert.Equal("outline", outline.GetProperty("mode").GetString());
        Assert.Contains(outline.GetProperty("outline").EnumerateArray(), r =>
            r.TryGetProperty("accessibility", out var a) && a.GetString() == "Private" && r.GetProperty("name").GetString() == "Describe");
        var source = new System.Text.StringBuilder();
        string id = "Plot";
        string? member = "Describe";
        int cursor = 0;
        do
        {
            var response = await tools.GetSource(id, member: member, mode: "text", cursor: cursor);
            Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(response), 1, 8192);
            var page = Parse(response);
            source.Append(page.GetProperty("source").GetString());
            if (!page.TryGetProperty("next", out var next)) break;
            var offset = next.GetProperty("cursor").GetInt32();
            Assert.True(offset > cursor);
            cursor = offset;
            id = next.GetProperty("name").GetString()!;
            member = null;
        } while (true);
        Assert.Equal("    private string Describe() => " + literal + ";", source.ToString());
        var selected = Parse(await tools.GetSource("Plot.Describe", range: new SourceRange(4, 4)));
        Assert.Equal(4, selected.GetProperty("startLine").GetInt32());
    }

    [Fact]
    public async Task XamlExample_UsesBoundInstancesAcrossFilesAndReportsMissingAttributes()
    {
        const string code = "namespace Widgets; public class Meter { public int Reading { get; set; } public int Counter { get; set; } }";
        var compilation = TestCompilation.Create(("Meter.cs", code));
        var paths = new[] { "One.xaml", "Two.xaml" }.Select(n => new XamlFile(Path.Combine(_directory, n), n, true)).ToArray();
        var prefix = "<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:ui='clr-namespace:Widgets'>";
        File.WriteAllText(paths[0].FilePath, prefix + "<ui:Meter Reading='{Binding Flow}' Counter='2'/></Grid>");
        File.WriteAllText(paths[1].FilePath, prefix + "<ui:Meter Reading='{Binding Rate}'/></Grid>");
        var provider = new IndexProvider(new("fixture", TimeSpan.FromSeconds(10)),
            (_, _) => Task.FromResult<IReadOnlyList<LoadedProject>>([new("TestLibrary", compilation, paths, _directory)]),
            NullLogger<IndexProvider>.Instance);
        await provider.StartAsync(default);
        try
        {
            var tools = CreateTools(provider.GetIndexAsync(default), TimeSpan.FromSeconds(10));
            var result = Parse(await tools.GetXamlExample("Meter", ["Counter", "Units"]));
            Assert.Equal("Reading", result.GetProperty("primaryBindingProperty").GetProperty("name").GetString());
            Assert.Equal(2, result.GetProperty("primaryBindingProperty").GetProperty("files").GetInt32());
            Assert.Equal("One.xaml", result.GetProperty("example").GetProperty("filePath").GetString());
            Assert.Equal("Units", Assert.Single(result.GetProperty("missingProperties").EnumerateArray()).GetString());
            Assert.Equal("<ui:Meter Reading='{Binding Flow}' Counter='2'/>", result.GetProperty("example").GetProperty("snippet").GetString());
            var miss = Parse(await tools.GetSymbol("Meter.Value"));
            Assert.Equal("Reading", miss.GetProperty("suggestions")[0].GetProperty("name").GetString());
        }
        finally
        {
            await provider.StopAsync(default);
        }
    }

    private static JsonElement Result(JsonElement root, string name) =>
        root.GetProperty("results").EnumerateArray().Single(r => r.GetProperty("name").GetString() == name);

    private static string[] Names(JsonElement array) =>
        array.EnumerateArray().Select(e => e.GetProperty("name").GetString()!).ToArray();

    private sealed class FakeIndexSource(Task<LibraryIndex> index) : IIndexSource
    {
        public Task<LibraryIndex> GetIndexAsync(CancellationToken cancellationToken) => index.WaitAsync(cancellationToken);
    }
}
