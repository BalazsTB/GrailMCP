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

public sealed record IndexOptions(string SolutionPath, TimeSpan WaitTimeout, bool UseSqlite = false,
    IReadOnlyList<string>? NoteRoots = null);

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
        _ = _index.Task.ContinueWith(t => t.Result.Dispose(), CancellationToken.None,
            TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return Task.CompletedTask;
    }

    private async Task BuildAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            logger.LogInformation("Building the library index from {Path}.", options.SolutionPath);
            var projects = await loadProjects(options.SolutionPath, cancellationToken);
            var symbols = projects.Where(p => p.Compilation is not null)
                .SelectMany(p => SymbolExtractor.Extract(p.Compilation!, p.XamlFiles.Count > 0)).ToArray();
            var selectedSymbols = symbols.DistinctBy(s => s.Id).ToDictionary(s => s.Identity);
            var usages = new List<UsageLocation>();
            var evidence = new WpfEvidence();
            var csharp = new CSharpUsageReader(symbols);
            foreach (var project in projects)
                if (project.Compilation is { } compilation)
                    csharp.Read(compilation, evidence, usages, cancellationToken);
            var properties = new DependencyProperties(evidence, selectedSymbols);
            var xaml = new List<LibraryEntry>();
            var instances = new List<XamlInstance>();
            foreach (var project in projects)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var references = project.XamlFiles.Count > 0 && project.Compilation is { } compilation
                    ? new XamlUsageReader(compilation, selectedSymbols, properties) : null;
                foreach (var file in project.XamlFiles)
                {
                    try
                    {
                        var (entries, document) = await XamlExtractor.ReadAsync(project.AssemblyName, file, cancellationToken);
                        if (references is not null)
                            usages.AddRange(references.Read(file, document, cancellationToken, instances));
                        xaml.AddRange(entries);
                    }
                    catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
                    {
                        logger.LogWarning("Skipping XAML file {Path}: {Message}", file.FilePath, ex.Message);
                    }
                }
            }
            if (symbols.Length == 0 && xaml.Count == 0)
                throw new InvalidOperationException($"No public symbols found in {options.SolutionPath}.");

            void Warn(string diagnostic) => logger.LogWarning("{Diagnostic}", diagnostic);
            var context = options.NoteRoots is { Count: > 0 } roots
                ? await ContextCatalog.ScanAsync(options.SolutionPath, roots, Warn, cancellationToken)
                : ContextCatalog.Empty;
            var index = new LibraryIndex(symbols, xaml, properties, usages, projects, instances, options.UseSqlite, context, Warn);
            logger.LogInformation(
                "Library index ready: {Count} entries and {Notes} notes in {Seconds:F1} s.",
                index.Entries.Count, context.Notes.Count,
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
