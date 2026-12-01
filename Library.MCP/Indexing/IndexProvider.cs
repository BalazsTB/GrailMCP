using System.Diagnostics;
using System.Xml;
using Library.MCP.DataModels;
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
    Func<string, CancellationToken, Task<IReadOnlyList<LoadedProject>>> loadProjects,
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
            var projects = await loadProjects(options.SolutionPath, cancellationToken);
            var symbols = new List<LibrarySymbol>();
            var xaml = new List<LibraryEntry>();
            foreach (var project in projects)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (project.Compilation is { } compilation)
                    symbols.AddRange(SymbolExtractor.Extract(compilation));
                foreach (var file in project.XamlFiles)
                {
                    try
                    {
                        xaml.AddRange(await XamlExtractor.ReadAsync(project.AssemblyName, file, cancellationToken));
                    }
                    catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
                    {
                        logger.LogWarning("Skipping XAML file {Path}: {Message}", file.FilePath, ex.Message);
                    }
                }
            }
            if (symbols.Count == 0 && xaml.Count == 0)
                throw new InvalidOperationException($"No public symbols found in {options.SolutionPath}.");

            var index = new LibraryIndex(symbols, xaml);
            logger.LogInformation(
                "Library index ready: {Count} symbols in {Seconds:F1} s.",
                index.Entries.Count,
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
