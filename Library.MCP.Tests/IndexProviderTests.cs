using Library.MCP.Indexing;
using Library.MCP.DataModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Library.MCP.Tests;

public partial class IndexProviderTests
{
    private static readonly IndexOptions Options = new("Library.slnx", TimeSpan.FromSeconds(5));

    private static IndexProvider Create(Func<string, CancellationToken, Task<IReadOnlyList<LoadedProject>>> load) =>
        new(Options, load, NullLogger<IndexProvider>.Instance);

    [Fact]
    public async Task GetIndexAsync_ReturnsTheIndexBuiltFromTheLoadedCompilations()
    {
        string? loadedPath = null;
        var provider = Create((path, _) =>
        {
            loadedPath = path;
            return Task.FromResult<IReadOnlyList<LoadedProject>>([new("Lib", TestCompilation.Create(("A.cs", "namespace Lib { public class Printer { } }")), [])]);
        });

        await provider.StartAsync(CancellationToken.None);
        var index = await provider.GetIndexAsync(CancellationToken.None);

        Assert.Equal("Library.slnx", loadedPath);
        Assert.Equal("T:Lib.Printer", Assert.Single(index.Symbols).Id);
    }

    [Fact]
    public async Task GetIndexAsync_ThrowsTheLoadFailure()
    {
        var provider = Create((_, _) => throw new InvalidOperationException("broken solution"));

        await provider.StartAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetIndexAsync(CancellationToken.None));
        Assert.Equal("broken solution", error.Message);
    }

    [Fact]
    public async Task GetIndexAsync_FailsWhenNoPublicSymbolsAreFound()
    {
        var provider = Create((_, _) =>
            Task.FromResult<IReadOnlyList<LoadedProject>>([new("Lib", TestCompilation.Create(("A.cs", "namespace Lib { internal class Hidden { } }")), [])]));

        await provider.StartAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetIndexAsync(CancellationToken.None));
        Assert.Equal("No public symbols found in Library.slnx.", error.Message);
    }

    [Fact]
    public async Task GetIndexAsync_PublishesXamlOnlyResourcesAndSkipsAnEntireMalformedFile()
    {
        var directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            XamlFile good = new(Path.Combine(directory, "Good.xaml"), "Good.xaml");
            XamlFile broken = new(Path.Combine(directory, "Broken.xaml"), "Broken.xaml");
            const string root = "<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>";
            const string brush = "<SolidColorBrush xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Key='Café'/>";
            var markup = "<?xml version='1.0' encoding='iso-8859-1'?>" + root + brush + "</ResourceDictionary>";
            await File.WriteAllTextAsync(good.FilePath, markup, System.Text.Encoding.Latin1);
            await File.WriteAllTextAsync(broken.FilePath, root + "<Style TargetType='TextBox'/><");
            var log = new WarningLog();
            var provider = new IndexProvider(Options,
                (_, _) => Task.FromResult<IReadOnlyList<LoadedProject>>([new("ThemeKit", null, [broken, good])]), log);
            await provider.StartAsync(CancellationToken.None);
            var index = await provider.GetIndexAsync(CancellationToken.None);
            Assert.Equal(2, index.Entries.Count);
            Assert.All(index.Entries, entry => Assert.Equal(good.FilePath, entry.SourceSpan!.FilePath));
            Assert.Single(index.ResolveSymbols("Café"));
            Assert.Contains(broken.FilePath, Assert.Single(log.Warnings));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class WarningLog : ILogger<IndexProvider>
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format)
        {
            if (level == LogLevel.Warning)
                Warnings.Add(format(state, error));
        }
    }
}
