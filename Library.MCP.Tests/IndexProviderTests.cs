using Library.MCP.Indexing;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.Logging.Abstractions;

namespace Library.MCP.Tests;

public class IndexProviderTests
{
    private static readonly IndexOptions Options = new("Library.slnx", TimeSpan.FromSeconds(5));

    private static IndexProvider Create(Func<string, CancellationToken, Task<IReadOnlyList<Compilation>>> load) =>
        new(Options, load, NullLogger<IndexProvider>.Instance);

    [Fact]
    public async Task GetIndexAsync_ReturnsTheIndexBuiltFromTheLoadedCompilations()
    {
        string? loadedPath = null;
        var provider = Create((path, _) =>
        {
            loadedPath = path;
            return Task.FromResult<IReadOnlyList<Compilation>>([TestCompilation.Create(("A.cs", "namespace Lib { public class Printer { } }"))]);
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
            Task.FromResult<IReadOnlyList<Compilation>>([TestCompilation.Create(("A.cs", "namespace Lib { internal class Hidden { } }"))]));

        await provider.StartAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetIndexAsync(CancellationToken.None));
        Assert.Equal("No public symbols found in Library.slnx.", error.Message);
    }
}
