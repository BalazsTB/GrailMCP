using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace Grail.MCP.Indexing;

/// <summary>
/// Gives tools access to the shared index while it is building and after it becomes available.
/// </summary>
public interface IIndexSource
{
    /// <summary>
    /// Waits for the index with the calling client's cancellation token.
    /// </summary>
    Task<LibraryIndex> GetIndexAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Specifies which library to load and how long each tool call can wait for it.
/// </summary>
public sealed record IndexOptions(string SolutionPath, TimeSpan WaitTimeout);

/// <summary>
/// Builds the index on a background task when the server starts.
/// </summary>
public sealed class IndexProvider(
    IndexOptions options,
    Func<string, CancellationToken, Task<IReadOnlyList<Compilation>>> loadCompilations,
    ILogger<IndexProvider> logger) : IIndexSource
{
    private readonly TaskCompletionSource<LibraryIndex> _index = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <inheritdoc/>
    public Task<LibraryIndex> GetIndexAsync(CancellationToken cancellationToken) =>
        _index.Task.WaitAsync(cancellationToken);

    /// <summary>
    /// Starts the shared build after the HTTP listener opens and cancels it when the host stops.
    /// </summary>
    public void Start(CancellationToken stopping) => _ = Task.Run(() => BuildAsync(stopping));

    /// <summary>
    /// Publishes the indexed symbols or the load error to every waiting client.
    /// </summary>
    private async Task BuildAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            logger.LogInformation("Building the library index from {Path}.", options.SolutionPath);
            var compilations = await loadCompilations(options.SolutionPath, cancellationToken);
            var symbols = compilations.SelectMany(SymbolExtractor.Extract).ToList();
            if (symbols.Count == 0)
                throw new InvalidOperationException($"No public symbols found in {options.SolutionPath}.");

            var index = new LibraryIndex(symbols);
            logger.LogInformation(
                "Library index ready: {Count} symbols in {Seconds:F1} s.",
                index.Symbols.Count,
                stopwatch.Elapsed.TotalSeconds);
            _index.TrySetResult(index);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Building the library index failed.");
            _index.TrySetException(ex);
        }
    }
}
