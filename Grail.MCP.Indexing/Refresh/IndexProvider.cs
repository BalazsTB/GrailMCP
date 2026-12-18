using Grail.MCP.Control;
using Grail.MCP.Indexing.Snapshots;
using Grail.MCP.Indexing.Monitoring;

namespace Grail.MCP.Indexing.Refresh;

/// <summary>
/// Provides one consistent revision per request and a nonblocking status read.
/// </summary>
public interface IIndexSource
{
    IndexStatus Status { get; }

    /// <summary>
    /// Waits only for this caller. The host owns the shared build.
    /// </summary>
    Task<IndexSnapshot> GetSnapshotAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Serializes change notifications with publication. Only the coordinator consumes work.
/// </summary>
public sealed class IndexProvider(IndexOptions options, TimeProvider clock) : IIndexSource
{
    private readonly Lock _gate = new();
    private readonly string _instance = Guid.NewGuid().ToString("D");
    private readonly HashSet<string> _pending = new(InputManifest.Paths);
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IndexStatus _status = new(IndexState.Initializing);
    private IndexSnapshot? _snapshot;
    private Exception? _failure;
    private long _generation;
    private long _publication;
    private long _firstChange;
    private long _lastChange;
    private bool _full = true;

    public IndexStatus Status
    {
        get
        {
            lock (_gate)
            {
                var age = _snapshot is null ? 0 : (clock.GetUtcNow() - _snapshot.CreatedAtUtc).TotalSeconds;
                return _status with { AgeSeconds = Math.Max(0, (long)age), PendingChanges = _pending.Count };
            }
        }
    }

    /// <inheritdoc/>
    public async Task<IndexSnapshot> GetSnapshotAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task changed;
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_status.State == IndexState.Ready) return _snapshot!;
                if (_status.State == IndexState.Failed) throw _failure!;
                if (_status.State == IndexState.Stopping) throw new OperationCanceledException("Index stopping.");
                changed = _changed.Task;
            }
            await changed.WaitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Returns one local dashboard page without waiting for a build or changing admission state.
    /// </summary>
    public WarningPage GetWarnings(int offset)
    {
        lock (_gate)
        {
            var issues = _snapshot?.Issues ?? [];
            if (offset < 0 || offset >= issues.Length) offset = 0;
            var count = Math.Min(WarningPage.Size, issues.Length - offset);
            return new(_snapshot?.Revision, _status.State, offset, issues.Length,
                issues.AsSpan(offset, count).ToArray(), _status.LastError);
        }
    }

    /// <summary>
    /// Closes admission immediately. A full reload request persists across superseded attempts.
    /// </summary>
    internal void Invalidate(string path, bool full)
    {
        lock (_gate)
        {
            if (_status.State == IndexState.Stopping) return;
            _generation++;
            _full |= full;
            _lastChange = clock.GetTimestamp();
            if (_status.State != IndexState.Dirty) _firstChange = _lastChange;
            _pending.Add(path);
            if (_status.State != IndexState.Dirty)
            {
                _status = _status with { State = IndexState.Dirty };
                Signal();
            }
        }
    }

    /// <summary>
    /// Wakes the worker for an invalidation or scheduled retry, bounding the debounce during bursts.
    /// </summary>
    internal async Task<(long Generation, bool Full, string[] Paths)> BeginAsync(TimeSpan retry, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task signal;
            TimeSpan delay;
            lock (_gate)
            {
                signal = _changed.Task;
                delay = _status.State switch
                {
                    IndexState.Ready => Timeout.InfiniteTimeSpan,
                    IndexState.Failed => retry,
                    IndexState.Dirty => TimeSpan.FromTicks(Math.Min(
                        (options.Debounce - clock.GetElapsedTime(_lastChange)).Ticks,
                        (options.MaxBatchDelay - clock.GetElapsedTime(_firstChange)).Ticks)),
                    IndexState.Stopping => throw new OperationCanceledException(token),
                    _ => TimeSpan.Zero
                };
                if (_status.State != IndexState.Ready && delay <= TimeSpan.Zero)
                {
                    _status = _status with
                    {
                        State = _snapshot is null ? IndexState.Initializing : IndexState.Refreshing,
                        RefreshType = _full ? "Full" : "Incremental"
                    };
                    return (_generation, _full, _pending.ToArray());
                }
            }
            try { await signal.WaitAsync(delay, clock, token); }
            catch (TimeoutException) { retry = TimeSpan.Zero; }
        }
    }

    /// <summary>
    /// Reopens the same revision after a duplicate notification with no input changes.
    /// </summary>
    internal bool ConfirmUnchanged(long generation)
    {
        lock (_gate)
        {
            if (_generation != generation || _status.State == IndexState.Stopping || _snapshot is null) return false;
            _pending.Clear();
            _status = _status with { State = IndexState.Ready };
            Signal();
            return true;
        }
    }

    /// <summary>
    /// Commits only when no change has been observed since this attempt began.
    /// </summary>
    internal bool Publish(long generation, IndexSnapshot candidate, string kind)
    {
        lock (_gate)
        {
            if (_generation != generation || _status.State == IndexState.Stopping) return false;
            var snapshot = candidate with { Revision = $"{_instance}:{++_publication}", CreatedAtUtc = clock.GetUtcNow() };
            _snapshot = snapshot;
            _pending.Clear();
            _failure = null;
            _full = false;
            _status = new(IndexState.Ready, snapshot.Revision, snapshot.CreatedAtUtc,
                ProjectCount: snapshot.ProjectCount, DocumentCount: snapshot.DocumentCount,
                SymbolCount: snapshot.Index.Symbols.Count, RefreshType: kind,
                LastRefreshDurationMs: snapshot.BuildDuration.TotalMilliseconds,
                WarningCount: snapshot.WarningCount, ErrorCount: snapshot.ErrorCount,
                InternalSymbolCount: snapshot.Index.InternalCount, PrivateSymbolCount: snapshot.Index.PrivateCount,
                RelationshipCount: snapshot.Index.RelationshipCount, SearchDocumentCount: snapshot.Index.DocumentCount,
                ExtractionMs: snapshot.ExtractionMs, UnresolvedCallCount: snapshot.Index.UnresolvedCount,
                GeneralDocumentationCount: snapshot.Documentation.Documents.Count - snapshot.Documentation.HardwareCount,
                HardwareManualCount: snapshot.Documentation.HardwareCount,
                DocumentationSectionCount: snapshot.Documentation.SectionCount,
                DocumentationLinkCount: snapshot.Documentation.LinkCount,
                UnresolvedDocumentationLinkCount: snapshot.Documentation.UnresolvedCount,
                DocumentationWarningCount: snapshot.Documentation.Warnings.Length);
            Signal();
            return true;
        }
    }

    /// <summary>
    /// Makes the failure visible until the next attempt or a correcting change.
    /// </summary>
    internal void Fail(long generation, Exception failure)
    {
        lock (_gate)
        {
            if (generation != _generation || _status.State == IndexState.Stopping) return;
            _full = true;
            _failure = failure;
            _status = _status with { State = IndexState.Failed, LastError = failure.Message };
            Signal();
        }
    }

    /// <summary>
    /// Releases waiters and prevents further publication.
    /// </summary>
    internal void Stop()
    {
        lock (_gate)
        {
            _status = _status with { State = IndexState.Stopping };
            Signal();
        }
    }

    /// <summary>
    /// Broadcasts a transition under the state lock.
    /// </summary>
    private void Signal()
    {
        _changed.TrySetResult();
        _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
