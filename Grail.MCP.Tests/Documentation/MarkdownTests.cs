using System.Text;
using Grail.MCP.Documentation.Configuration;
using Grail.MCP.Documentation.Indexing;
using Grail.MCP.Documentation.Models;
using Grail.MCP.Documentation.Parsing;
using Grail.MCP.Documentation.Search;

namespace Grail.MCP.Tests.Documentation;

/// <summary>
/// Covers opt-in, raw Markdown, device identifiers, input boundaries and revision-local resolution.
/// </summary>
public sealed class MarkdownTests
{
    internal const string Guide = """
        ---
        grail: true
        kind: General
        title: Receiving stock
        aliases: [Goods in]
        description: Validate deliveries
        tags: [inventory]
        projects: [Warehouse]
        symbols: [T:Devices.Scanner]
        ---
        # Receiving
        ## Exceptions
        Reject invalid shipments.
        ## Exceptions
        ~~~
        # This is code
        ~~~
        | code | reason |
        | --- | --- |
        | 01 | Invalid |
        """;

    internal const string Manual = """
        ---
        grail: true
        kind: Hardware
        title: Scanner guide
        manufacturer: Example Automation
        models: [MX-200, MX-200E]
        category: BarcodeScanner
        firmware: ["01.20", "01.21"]
        protocols: [TCP, RS232]
        documentRevision: "01.0"
        source: manual.pdf
        symbols: [M:Devices.Scanner.Trigger, M:Devices.Scanner.Reset]
        ---
        # Setup
        ## Trigger
        Use TRIGGER to start a scan.
        ## Errors
        E-104 means unavailable. Read 0x03.
        """;

    /// <summary>
    /// Standard notes are explicitly opted in, including when a root is inside the solution.
    /// </summary>
    [Theory]
    [InlineData("# Just text")]
    [InlineData("---\ntitle: Private\n---\n# Ignored")]
    [InlineData("---\ngrail: false\nkind: Hardware\n---")]
    [InlineData("---\ngrail: \"true\"\n---")]
    public void OrdinaryMarkdownIsIgnored(string text) => Assert.Null(MarkdownParser.Parse("note", text));

    /// <summary>
    /// Malformed opted-in metadata cannot be mistaken for a valid manual.
    /// </summary>
    [Theory]
    [InlineData("kind: Unknown\ntitle: Invalid")]
    [InlineData("kind: General")]
    [InlineData("kind: Hardware\ntitle: Scanner\nmodels: [MX]")]
    [InlineData("kind: Hardware\ntitle: Scanner\nmanufacturer: Test\nmodels: []")]
    [InlineData("kind: Hardware\ntitle: Scanner\nmanufacturer: Test\nmodels: MX")]
    [InlineData("kind: General\ntitle: Example\nsymbols: [")]
    public void InvalidFrontMatterIsDiagnosed(string header) =>
        Assert.Throws<InvalidDataException>(() => MarkdownParser.Parse("bad", $"---\ngrail: true\n{header}\n---\n"));

    /// <summary>
    /// Duplicate headings stay addressable and embedded code is never interpreted as a new heading.
    /// </summary>
    [Fact]
    public void SectionRangesRetainRawMarkdown()
    {
        var entry = MarkdownParser.Parse("stock", Guide)!;
        Assert.Equal(["receiving", "exceptions", "exceptions-2"], entry.Sections.Select(section => section.Id));
        Assert.Equal("Receiving / Exceptions", entry.Sections[2].Breadcrumb);
        var section = entry.Read("exceptions-2", 1);
        Assert.Contains("# This is code", section.Content);
        Assert.Contains("| 01 | Invalid |", section.Content);
        Assert.DoesNotContain("Reject", section.Content);
        Assert.False(section.HasMore);
        Assert.Throws<ArgumentException>(() => entry.Read("../other", 1));
        Assert.Throws<ArgumentException>(() => entry.Read(null, 0));
        Assert.Throws<ArgumentException>(() => entry.Read(null, 2));
    }

    /// <summary>
    /// A line larger than a page can contain multibyte and supplementary characters.
    /// </summary>
    [Fact]
    public void PaginationIsLossless()
    {
        var markdown = Guide + "\r\n" + string.Concat(Enumerable.Repeat("a\U0001F4E6", 5000));
        var entry = MarkdownParser.Parse("stock", markdown)!;
        var output = new StringBuilder();
        for (var i = 1; ; i++)
        {
            var (content, more) = entry.Read(null, i);
            Assert.InRange(Encoding.UTF8.GetByteCount(content), 1, 8192);
            output.Append(content);
            if (!more) break;
        }
        Assert.Equal(entry.Content, output.ToString());
    }

    /// <summary>
    /// The ready-to-copy examples remain valid inputs to the production parser.
    /// </summary>
    [Theory]
    [InlineData("general", DocumentationKind.General)]
    [InlineData("hardware", DocumentationKind.Hardware)]
    public void PublishedTemplatesAreValid(string name, DocumentationKind kind)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "../../../../docs/templates", name + ".md");
        var doc = MarkdownParser.Parse(name, File.ReadAllText(path));
        Assert.NotNull(doc);
        Assert.Equal(kind, doc.Metadata.Kind);
        Assert.NotEmpty(doc.Sections);
    }

    /// <summary>
    /// Searches keep exact identifiers, metadata and headings distinct across overlapping models.
    /// </summary>
    [Fact]
    public void SearchFindsModelsCommandsAndProjectGuidance()
    {
        var manual = MarkdownParser.Parse("manual", Manual)!;
        var metadata = Assert.IsType<HardwareMetadata>(manual.Metadata);
        Assert.Equal("01.0", metadata.DocumentRevision);
        var similar = MarkdownParser.Parse("similar", Manual.Replace("MX-200", "MX-2000").Replace("E-104", "E-1040"))!;
        var search = new DocumentationSearch([similar, manual, MarkdownParser.Parse("stock", Guide)!], default);
        Assert.Equal("manual", search.Find("MX-200", new()).First().Document.Id);
        Assert.Equal("manual", Assert.Single(search.Find("E-104", new())).Document.Id);
        Assert.Equal("errors", search.Find("0x03", new()).First().Section.Id);
        Assert.Equal("trigger", search.Find("how to trigger a scan", new()).First().Section.Id);
        Assert.Equal("stock", search.Find("goods in", new(Project: "Warehouse")).First().Document.Id);
        Assert.Equal("stock", search.Find("validate deliveries", new(DocumentationKind.General)).First().Document.Id);
        Assert.Empty(search.Find("goods in", new(Project: "Unknown")));
        var filter = new DocumentationFilter(Manufacturer: "example automation", Model: "mx-200",
            Category: "barcodescanner", Protocol: "tcp", Firmware: "01.20");
        Assert.Equal("manual", Assert.Single(search.Find("", filter)).Document.Id);
        Assert.Empty(search.Find("", filter with { Firmware = "1.2" }));
        Assert.Empty(search.Find("", filter with { Protocol = "TC" }));
        Assert.Empty(search.Find("E-10", new()));
    }

    /// <summary>
    /// Scans explicitly configured folders and removes stale entries when collisions or opt-in change.
    /// </summary>
    [Fact]
    public void RootBoundariesAndDuplicateIdsAreEnforced()
    {
        var root = Directory.CreateTempSubdirectory("grail-notes-");
        try
        {
            var a = root.CreateSubdirectory("a");
            var b = root.CreateSubdirectory("b");
            var nested = a.CreateSubdirectory("sub");
            var other = root.CreateSubdirectory("abc");
            var options = DocumentationOptions.Parse(Path.Combine(root.FullName, "Sample.csproj"), "a/sub;a;b;a");
            Assert.Equal(2, options.Roots.Count);
            var scanner = new DocumentationScanner(options);
            var duplicate = Path.Combine(b.FullName, "guide.md");
            var original = Path.Combine(a.FullName, "guide.md");
            File.WriteAllText(original, Guide);
            File.WriteAllText(duplicate, Guide);
            File.WriteAllText(Path.Combine(nested.FullName, "manual.md"), Manual);
            File.WriteAllText(Path.Combine(other.FullName, "outside.md"), Guide);
            File.WriteAllText(Path.Combine(a.CreateSubdirectory(".hidden").FullName, "hidden.md"), Guide);
            File.WriteAllText(Path.Combine(a.CreateSubdirectory("bin").FullName, "build.md"), Guide);
            File.WriteAllText(Path.Combine(a.FullName, "broken.md"), "---\ngrail: true\nkind: General");
            var files = scanner.Scan(DocumentationFiles.Empty, default);
            var docs = DocumentationIndexBuilder.Build(files, _ => null, default);
            Assert.Equal("sub/manual", Assert.Single(docs.Documents).Key);
            Assert.Equal(2, docs.UnresolvedCount);
            Assert.Equal(4, docs.Warnings.Length);
            Assert.False(scanner.Includes(other.FullName));
            var traversal = Path.Combine(a.FullName, "..", "abc", "outside.md");
            Assert.Same(files, scanner.Scan(files, default, [traversal]));
            Assert.Same(files, scanner.Scan(files, default));
            File.Delete(duplicate);
            files = scanner.Scan(files, default, [duplicate]);
            docs = DocumentationIndexBuilder.Build(files, s => s, default);
            Assert.Equal(2, docs.Documents.Count);
            Assert.Equal("guide", Assert.Single(docs.ForSymbol("method", "T:Devices.Scanner")).Id);
            File.WriteAllText(original, Guide.Replace("grail: true", "grail: false"));
            files = scanner.Scan(files, default, [original]);
            Assert.Single(DocumentationIndexBuilder.Build(files, s => s, default).Documents);
        }
        finally { root.Delete(true); }
    }
}
