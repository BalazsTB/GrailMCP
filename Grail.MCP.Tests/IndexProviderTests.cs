using Grail.MCP.Indexing;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grail.MCP.Tests;

/// <summary>
/// Checks how the shared index publishes one build result to waiting clients.
/// </summary>
public class IndexProviderTests
{
    private static readonly IndexOptions Options = new("Library.slnx", TimeSpan.FromSeconds(5));

    /// <summary>
    /// Creates a provider around a test compilation loader.
    /// </summary>
    private static IndexProvider Create(Func<string, CancellationToken, Task<IReadOnlyList<Compilation>>> load) =>
        new(Options, load, NullLogger<IndexProvider>.Instance);

    /// <summary>
    /// Publishes the symbols loaded from the configured solution.
    /// </summary>
    [Fact]
    public async Task GetIndexAsync_ReturnsTheIndexBuiltFromTheLoadedCompilations()
    {
        string? loadedPath = null;
        var provider = Create((path, _) =>
        {
            loadedPath = path;
            return Task.FromResult<IReadOnlyList<Compilation>>([TestCompilation.Create(("A.cs", "namespace Lib { public class Printer { } }"))]);
        });

        provider.Start(CancellationToken.None);
        var index = await provider.GetIndexAsync(CancellationToken.None);

        Assert.Equal("Library.slnx", loadedPath);
        Assert.Equal("T:Lib.Printer", Assert.Single(index.Symbols).Id);
    }

    /// <summary>
    /// Cancelling one waiter permits other clients to finish using the original build.
    /// </summary>
    [Fact]
    public async Task CancelledClientLeavesTheOtherClientUsingTheSameBuild()
    {
        var loads = 0;
        var ready = new TaskCompletionSource<IReadOnlyList<Compilation>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = Create((_, _) =>
        {
            Interlocked.Increment(ref loads);
            return ready.Task;
        });
        provider.Start(CancellationToken.None);

        using var disconnect = new CancellationTokenSource();
        var first = provider.GetIndexAsync(disconnect.Token);
        var second = provider.GetIndexAsync(CancellationToken.None);
        disconnect.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        ready.SetResult([TestCompilation.Create(("A.cs", "namespace Lib { public class Printer { } }"))]);
        Assert.Same(await second, await provider.GetIndexAsync(CancellationToken.None));
        Assert.Equal(1, loads);
    }

    /// <summary>
    /// Makes the original load error available to callers.
    /// </summary>
    [Fact]
    public async Task GetIndexAsync_ThrowsTheLoadFailure()
    {
        var provider = Create((_, _) => throw new InvalidOperationException("broken solution"));

        provider.Start(CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetIndexAsync(CancellationToken.None));
        Assert.Equal("broken solution", error.Message);
    }

    /// <summary>
    /// Reports an empty library as an indexing error.
    /// </summary>
    [Fact]
    public async Task GetIndexAsync_FailsWhenNoPublicSymbolsAreFound()
    {
        var provider = Create((_, _) =>
            Task.FromResult<IReadOnlyList<Compilation>>([TestCompilation.Create(("A.cs", "namespace Lib { internal class Hidden { } }"))]));

        provider.Start(CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetIndexAsync(CancellationToken.None));
        Assert.Equal("No public symbols found in Library.slnx.", error.Message);
    }
}
