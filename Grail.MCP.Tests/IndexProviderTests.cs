using Grail.MCP.Control;
using Grail.MCP.Indexing.CSharp;
using Grail.MCP.Indexing.Refresh;
using Grail.MCP.Indexing.Snapshots;

namespace Grail.MCP.Tests;

/// <summary>
/// Exercises the admission and publication boundary independently of file event timing.
/// </summary>
public class IndexProviderTests
{
    private readonly IndexProvider _provider = new(
        new IndexOptions("Library.slnx", TimeSpan.FromSeconds(5)) { Debounce = TimeSpan.Zero }, TimeProvider.System);

    /// <summary>
    /// Produces a candidate with an optional public declaration.
    /// </summary>
    private static IndexSnapshot Candidate(bool empty = false) => new("", default,
        new LibraryIndex(empty ? [] : [TestSymbols.Type("Lib.Printer")]), 1, 1, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// A disconnected caller does not cancel or restart the shared work.
    /// </summary>
    [Fact]
    public async Task CancelledClientLeavesTheOtherClientUsingTheSameBuild()
    {
        var batch = await _provider.BeginAsync(TimeSpan.Zero, CancellationToken.None);
        using var disconnect = new CancellationTokenSource();
        var first = _provider.GetSnapshotAsync(disconnect.Token);
        var second = _provider.GetSnapshotAsync(CancellationToken.None);
        disconnect.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.True(_provider.Publish(batch.Generation, Candidate(), "Full"));
        var snapshot = await second;
        Assert.Same(snapshot, await _provider.GetSnapshotAsync(CancellationToken.None));
        Assert.Equal("T:Lib.Printer", Assert.Single(snapshot.Index.Symbols).Id);
    }

    /// <summary>
    /// Coalesces duplicate events and prevents superseded builds from satisfying new requests.
    /// </summary>
    [Fact]
    public async Task NewerGenerationWinsAndCanRemoveTheFinalSymbol()
    {
        _provider.Publish(0, Candidate(), "Full");
        var old = await _provider.GetSnapshotAsync(CancellationToken.None);
        _provider.Invalidate("A.cs", false);
        _provider.Invalidate("A.cs", false);
        var batch = await _provider.BeginAsync(TimeSpan.Zero, CancellationToken.None);
        Assert.Single(batch.Paths);
        Assert.False(batch.Full);
        var waiting = _provider.GetSnapshotAsync(CancellationToken.None);
        _provider.Invalidate("B.cs", true);
        Assert.False(_provider.Publish(batch.Generation, Candidate(), "Incremental"));
        Assert.False(waiting.IsCompleted);
        var next = await _provider.BeginAsync(TimeSpan.Zero, CancellationToken.None);
        Assert.True(next.Full);
        Assert.Equal(2, next.Paths.Length);
        Assert.True(_provider.Publish(next.Generation, Candidate(true), "Full"));
        var current = await waiting;
        Assert.Empty(current.Index.Symbols);
        Assert.Single(old.Index.Symbols);
        Assert.NotEqual(current.Revision, old.Revision);
        Assert.EndsWith(":2", current.Revision);
    }

    /// <summary>
    /// Errors close admission while preserving the previous publication for diagnostics.
    /// </summary>
    [Fact]
    public async Task FailureAndRecovery()
    {
        _provider.Fail(0, new InvalidOperationException("broken solution"));
        Assert.Equal(IndexState.Failed, _provider.Status.State);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _provider.GetSnapshotAsync(CancellationToken.None));
        Assert.Equal("broken solution", error.Message);
        _provider.Invalidate("Library.slnx", true);
        var retry = await _provider.BeginAsync(TimeSpan.FromMinutes(1), CancellationToken.None);
        _provider.Publish(retry.Generation, Candidate(), "Full");
        Assert.Null(_provider.Status.LastError);
        _provider.Invalidate("A.cs", false);
        var reload = await _provider.BeginAsync(TimeSpan.Zero, CancellationToken.None);
        _provider.Fail(reload.Generation, new IOException("locked"));
        Assert.True(_provider.Status.IsStale);
        Assert.Equal(1, _provider.Status.SymbolCount);
        await Assert.ThrowsAsync<IOException>(() => _provider.GetSnapshotAsync(CancellationToken.None));
    }

    /// <summary>
    /// Duplicate notifications keep the revision stable and do not complete a newer batch.
    /// </summary>
    [Fact]
    public async Task DuplicateEventsPreserveTheRevision()
    {
        _provider.Publish(0, Candidate(), "Full");
        var snapshot = await _provider.GetSnapshotAsync(CancellationToken.None);
        _provider.Invalidate("A.cs", false);
        var first = await _provider.BeginAsync(TimeSpan.Zero, CancellationToken.None);
        _provider.Invalidate("A.cs", false);
        Assert.False(_provider.ConfirmUnchanged(first.Generation));
        var next = await _provider.BeginAsync(TimeSpan.Zero, CancellationToken.None);
        Assert.True(_provider.ConfirmUnchanged(next.Generation));
        Assert.Same(snapshot, await _provider.GetSnapshotAsync(CancellationToken.None));
    }

    /// <summary>
    /// Shutdown releases waiters and blocks late publication.
    /// </summary>
    [Fact]
    public async Task StopCancelsWaiters()
    {
        var waiting = _provider.GetSnapshotAsync(CancellationToken.None);
        _provider.Stop();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.False(_provider.Publish(0, Candidate(), "Full"));
    }
}
