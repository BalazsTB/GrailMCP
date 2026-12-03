using System.Text.Json;
using Library.MCP.Indexing;
using Library.MCP.Tools;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.Logging.Abstractions;

namespace Library.MCP.Tests;

public partial class IndexProviderTests
{
    [Fact]
    public async Task ContextLinks_ReportInvalidEntriesAndKeepValidLinksInTheSameNote()
    {
        var root = Directory.CreateTempSubdirectory();
        var notePath = Path.Combine(root.FullName, "guide.md");
        var log = new WarningLog();
        var options = Options with { SolutionPath = Path.Combine(root.FullName, "fixture.slnx"), NoteRoots = [root.FullName] };
        var source = "namespace Lib; " + string.Join(' ', Enumerable.Range(0, 200).Select(i => $"public class Group{i} {{ }}")) +
            " public class Extra { public unsafe void Touch(int* value) {} }";
        var compilation = (CSharpCompilation)TestCompilation.Create(("Kit.cs", source));
        var project = new LoadedProject("TestLibrary", compilation.WithOptions(compilation.Options.WithAllowUnsafe(true)), []);
        var provider = new IndexProvider(options, (_, _) => Task.FromResult<IReadOnlyList<LoadedProject>>([project]), log);
        try
        {
            await File.WriteAllTextAsync(notePath, """
                ---
                symbols:
                  - T:Lib.Group*
                  - T:Lib.*
                  - T:Absent.*
                  - T:Lib.Missing
                  - M:Lib.Extra.Touch(System.Int32*)
                ---
                # Guide
                """);
            await provider.StartAsync(default);
            await provider.GetIndexAsync(default);
            Assert.Equal(3, log.Warnings.Count);
            Assert.Contains(log.Warnings, w => w.Contains($"{notePath}:4 pattern matches more than 200 symbols"));
            Assert.Contains(log.Warnings, w => w.Contains($"{notePath}:5 pattern matches no symbols"));
            Assert.Contains(log.Warnings, w => w.Contains($"{notePath}:6 unknown symbol"));
            var tools = new LibraryTools(provider, options, NullLogger<LibraryTools>.Instance);
            using var result = JsonDocument.Parse(await tools.GetSymbol(names:
                ["T:Lib.Group199", "T:Lib.Extra", "M:Lib.Extra.Touch(System.Int32*)"]));
            var rows = result.RootElement.GetProperty("results").EnumerateArray()
                .Select(row => row.GetProperty("result").GetProperty("results")[0]).ToArray();
            Assert.True(rows[0].TryGetProperty("context", out _));
            Assert.False(rows[1].TryGetProperty("context", out _));
            Assert.True(rows[2].TryGetProperty("context", out _));
        }
        finally
        {
            await provider.StopAsync(default);
            root.Delete(true);
        }
    }
}
