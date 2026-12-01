using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Library.MCP.Indexing;

/// <summary>Gives the tools access to the index, which may still be building.</summary>
public interface IIndexSource
{
    Task<LibraryIndex> GetIndexAsync(CancellationToken cancellationToken);
}

public sealed record IndexOptions(string SolutionPath, TimeSpan WaitTimeout);

/// <summary>Builds the index on a background task when the host starts.</summary>
public sealed class IndexProvider(
    IndexOptions options,
    Func<string, CancellationToken, Task<IReadOnlyList<Compilation>>> loadCompilations,
    ILogger<IndexProvider> logger) : IIndexSource, IHostedService
{
    private readonly TaskCompletionSource<LibraryIndex> _index = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stopping = new();

    public Task<LibraryIndex> GetIndexAsync(CancellationToken cancellationToken) =>
        _index.Task.WaitAsync(cancellationToken);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = Task.Run(() => BuildAsync(_stopping.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();
        return Task.CompletedTask;
    }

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
