using Library.MCP.Indexing;

namespace Library.MCP.Tests;

public sealed class ContextCatalogTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("grail-notes-").FullName;
    private readonly List<string> _warnings = [];
    private string Solution => Path.Combine(_temp, "solution", "example.slnx");
    private string Docs => Path.Combine(_temp, "solution", "docs");
    private string External => Path.Combine(_temp, "outside");

    private static string Write(string root, string name, string content)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private Task<ContextCatalog> Scan(params string[] roots) =>
        ContextCatalog.ScanAsync(Solution, roots, _warnings.Add, default);

    [Fact]
    public async Task Reads_sections_and_links_using_the_same_Markdown_as_the_index()
    {
        Write(Docs, "guide #1.md", """
            ---
            aliases: [receiving, "goods, in"]
            symbols:
              - T:LedgerKit.Journal
            projects: [LedgerKit]
            ---
            # Intake

            Receive items through the [journal](details.md#steps).

            ## Dock pass
            ![private alt](private.png)
            <!-- private
            comment -->
            ```cs
            ## not a heading
            Journal.Append();
            ```
            ### Dock pass
            Second section. <!-- secret --> Remaining text.
            """);
        Write(Docs, "details.md", "Journal details.");
        var catalog = await Scan(Docs);
        var note = Assert.Single(catalog.Notes, n => n.Id == "guide #1");
        Assert.Equal("grail://context/guide%20%231", note.Uri);
        Assert.Equal("Intake", note.Title);
        Assert.Equal("Receive items through the journal.", note.Description);
        Assert.Equal(["receiving", "goods, in"], note.Aliases);
        Assert.Equal(4, Assert.Single(note.SymbolReferences).Line);
        Assert.Equal(["preamble", "dock-pass", "dock-pass-2"], note.Sections.Select(s => s.Id));
        Assert.Contains("Journal.Append", note.Sections[1].Body);
        Assert.DoesNotContain("private", note.Sections[1].Body);
        var read = Assert.IsType<Library.MCP.DataModels.ContextRead>(await catalog.ReadAsync(note.Id, default));
        Assert.Equal(["details"], read.RelatedIds);
        Assert.Contains("```cs", read.Markdown);
        Assert.DoesNotContain("aliases:", read.Markdown);
        Assert.DoesNotContain("secret", read.Markdown);
        Assert.DoesNotContain("private", read.Markdown);
    }

    [Fact]
    public async Task External_notes_require_explicit_boolean_opt_in_on_each_read()
    {
        Write(Docs, "internal.md", "# Included");
        Write(Docs, ".git/skipped.md", "# Hidden");
        Write(External, "private.md", "# Never listed");
        Write(External, "string.md", "---\ngrail: \"true\"\n---\nprivate");
        Write(External, "malformed.md", "---\ngrail: true\naliases: [no\n---\nprivate");
        var path = Write(External, "allowed.md", "---\ngrail: true\n---\n# Public");
        var catalog = await Scan(Docs, External);
        Assert.Equal(["allowed", "internal"], catalog.Notes.Select(n => n.Id));
        File.WriteAllText(path, "---\ngrail: true\n---\n## New heading");
        var updated = await catalog.ReadAsync("allowed", default);
        Assert.Contains(updated!.Sections, s => s.Id == "new-heading");
        Assert.DoesNotContain(catalog.Find("allowed")!.Sections, s => s.Id == "new-heading");
        File.WriteAllText(path, "# No longer opted in");
        Assert.Null(await catalog.ReadAsync("allowed", default));
        File.Delete(path);
        Assert.Null(await catalog.ReadAsync("allowed", default));
        Assert.Null(await catalog.ReadAsync("../private", default));
        Assert.Equal(2, _warnings.Count);
    }

    [Fact]
    public async Task Overlapping_roots_keep_one_path_and_conflicting_ids_are_omitted()
    {
        Write(Docs, "guides/file.md", "safe");
        Write(Docs, "collision.md", "# One");
        Write(External, "collision.md", "---\ngrail: true\n---\n# Two");
        var catalog = await Scan(Docs, Path.Combine(Docs, "guides"), External);
        Assert.Equal("guides/file", Assert.Single(catalog.Notes).Id);
        Assert.Contains("collision", Assert.Single(_warnings));
    }

    [Fact]
    public async Task A_replaced_directory_link_cannot_expose_an_external_note()
    {
        Write(Docs, "examples/guide.md", "# Included");
        Write(External, "guide.md", "# Private");
        var catalog = await Scan(Docs);
        var original = Path.Combine(Docs, "examples");
        Directory.Move(original, Path.Combine(Docs, "moved"));
        try { Directory.CreateSymbolicLink(original, External); }
        catch (IOException) when (OperatingSystem.IsWindows()) { return; } // Some Windows hosts restrict symlink creation.
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { return; }

        Assert.Null(await catalog.ReadAsync("examples/guide", default));
        var rescanned = await Scan(Docs, original);
        Assert.Equal("moved/guide", Assert.Single(rescanned.Notes).Id);
    }

    public void Dispose() => Directory.Delete(_temp, recursive: true);
}
