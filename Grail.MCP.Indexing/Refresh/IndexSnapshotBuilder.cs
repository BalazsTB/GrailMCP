using System.Diagnostics;
using Grail.MCP.Control;
using Grail.MCP.Documentation.Indexing;
using Grail.MCP.Indexing.CSharp;
using Grail.MCP.Indexing.Models;
using Grail.MCP.Indexing.Relationships;
using Grail.MCP.Indexing.Monitoring;
using Grail.MCP.Indexing.Snapshots;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.Text;
using Microsoft.Extensions.Logging;

namespace Grail.MCP.Indexing.Refresh;

/// <summary>
/// Owns the current Roslyn graph. Published snapshots retain immutable text without requiring a live workspace.
/// </summary>
public sealed class IndexSnapshotBuilder(IndexOptions options, SolutionLoader loader, IndexChangeMonitor monitor,
    IndexProvider provider, ILogger<IndexSnapshotBuilder> logger) : IDisposable
{
    /// <summary>
    /// Reusable output of one selected project.
    /// </summary>
    private sealed record ProjectSymbols(ProjectAnalysis Analysis, IndexIssue[] Issues);

    /// <summary>
    /// Builder state replaced as a unit only after a successful publication.
    /// </summary>
    private sealed record Graph(MSBuildWorkspace Workspace, Solution Solution, ProjectId[] Selected,
        InputManifest Scope, Dictionary<string, string?> Hashes, Dictionary<ProjectId, ProjectSymbols> Projects)
    {
        internal DocumentationIndex? Documentation { get; set; }
        internal LibraryIndex? Code { get; set; }
        internal DocumentationFiles Files { get; init; } = DocumentationFiles.Empty;
        internal double ExtractionMs { get; set; }
    }

    private volatile Graph? _current;
    private readonly DocumentationScanner _scanner = new(options.Documentation);

    /// <summary>
    /// Revalidates inputs independently of watcher delivery.
    /// </summary>
    internal void Reconcile(CancellationToken token)
    {
        var graph = _current;
        if (graph is null) return;
        var scan = graph.Scope.Scan(token);
        if (!ReferenceEquals(graph, _current)) return;
        if (!InputManifest.Matches(graph.Hashes, scan)) provider.Invalidate(options.SolutionPath, true);
        else if (!ReferenceEquals(graph.Files, _scanner.Scan(graph.Files, token)) && ReferenceEquals(graph, _current))
            provider.Invalidate(IndexChangeMonitor.Rescan, false);
    }

    /// <summary>
    /// Uses Roslyn's immutable document updates when membership is unchanged.
    /// </summary>
    internal async Task<bool> BuildAsync(long generation, bool full, string[] paths, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        if (!full && _current is { } previous)
        {
            var rescan = paths.Contains(IndexChangeMonitor.Rescan);
            var codePaths = paths.Where(path => path != IndexChangeMonitor.Rescan &&
                !(path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && _scanner.Includes(path))).ToArray();
            var canReuse = rescan
                ? InputManifest.Matches(previous.Hashes, previous.Scope.Scan(token))
                : codePaths.All(path => previous.Scope.IsDocument(path) && File.Exists(path));
            if (canReuse)
            {
                var files = rescan ? _scanner.Scan(previous.Files, token)
                    : _scanner.Scan(previous.Files, token, paths.Except(codePaths, InputManifest.Paths).ToArray());
                if (codePaths.Length == 0)
                {
                    if (ReferenceEquals(files, previous.Files)) return provider.ConfirmUnchanged(generation);
                    return Commit(previous with { Files = files, ExtractionMs = 0 }, generation, "Documentation", timer, token);
                }
                try
                {
                    return await UpdateAsync(previous, codePaths, files, generation, timer, token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Incremental indexing failed. Reloading the project graph.");
                }
            }
        }

        var workspace = MSBuildWorkspace.Create();
        try
        {
            var openedAt = DateTime.UtcNow;
            var (solution, selected) = await loader.OpenAsync(workspace, options.SolutionPath, token);
            var scope = new InputManifest(options.SolutionPath, solution);
            monitor.Watch(scope);
            var hashes = scope.Scan(token, openedAt);
            var graph = new Graph(workspace, solution, selected, scope, hashes, new())
            {
                Files = _scanner.Scan(_current?.Files ?? DocumentationFiles.Empty, token)
            };
            await ExtractAsync(graph, selected, token);
            if (!InputManifest.Matches(hashes, scope.Scan(token)))
            {
                provider.Invalidate(options.SolutionPath, true);
                return false;
            }
            var old = _current;
            if (!Commit(graph, generation, "Full", timer, token)) return false;
            old?.Workspace.Dispose();
            return true;
        }
        catch (InputsChangedException)
        {
            provider.Invalidate(options.SolutionPath, true);
            return false;
        }
        finally
        {
            if (_current?.Workspace != workspace) workspace.Dispose();
        }
    }

    /// <summary>
    /// Updates all linked occurrences, then re-extracts affected projects and transitive dependants.
    /// </summary>
    private async Task<bool> UpdateAsync(Graph previous, string[] paths, DocumentationFiles files, long generation,
        Stopwatch timer, CancellationToken token)
    {
        var solution = previous.Solution;
        var hashes = new Dictionary<string, string?>(previous.Hashes, InputManifest.Paths);
        var affected = new HashSet<ProjectId>();
        var dependencies = solution.GetProjectDependencyGraph();
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            var ids = solution.GetDocumentIdsWithFilePath(path);
            if (ids.IsEmpty) throw new InvalidOperationException($"Missing document membership for {path}.");
            var bytes = await File.ReadAllBytesAsync(path, token);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            if (hashes[path] == hash) continue;
            hashes[path] = hash;
            var text = SourceText.From(bytes, bytes.Length);
            foreach (var id in ids)
            {
                solution = solution.WithDocumentText(id, text);
                affected.Add(id.ProjectId);
                affected.UnionWith(dependencies.GetProjectsThatTransitivelyDependOnThisProject(id.ProjectId));
            }
        }

        var graph = previous with
        {
            Solution = solution, Hashes = hashes, Projects = new(previous.Projects), Files = files,
            Code = affected.Count > 0 ? null : previous.Code
        };
        await ExtractAsync(graph, previous.Selected.Where(affected.Contains), token);
        foreach (var path in paths)
        {
            if (hashes[path] == InputManifest.Hash(path)) continue;
            provider.Invalidate(path, false);
            return false;
        }
        if (affected.Count == 0 && ReferenceEquals(files, previous.Files)) return provider.ConfirmUnchanged(generation);
        return Commit(graph, generation, "Incremental", timer, token);
    }

    /// <summary>
    /// Workspace failures prevent publication. Ordinary C# declaration errors remain visible as coverage warnings.
    /// </summary>
    private static async Task ExtractAsync(Graph graph, IEnumerable<ProjectId> selected, CancellationToken token)
    {
        var extraction = Stopwatch.StartNew();
        var root = Path.GetDirectoryName(graph.Solution.FilePath ?? graph.Solution.GetProject(graph.Selected[0])!.FilePath!)!;
        var prefixes = graph.Selected.Select(id => graph.Solution.GetProject(id)!)
            .ToDictionary(p => p.AssemblyName!, p => $"{Path.GetRelativePath(root, p.FilePath!).Replace('\\', '/')}::{p.AssemblyName}::",
                StringComparer.OrdinalIgnoreCase);
        var identity = new SymbolIdentity(prefixes);
        foreach (var id in selected)
        {
            var project = graph.Solution.GetProject(id)!;
            var compilation = await project.GetCompilationAsync(token)
                ?? throw new InvalidOperationException($"Missing compilation for {project.Name}.");
            var diagnostics = compilation.GetDeclarationDiagnostics(token);
            var test = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions
                .TryGetValue("build_property.IsTestProject", out var flag) && bool.TryParse(flag, out var enabled)
                ? enabled : compilation.ReferencedAssemblyNames.Any(a => a.Name is "xunit.core" or "xunit.v3.core"
                    or "nunit.framework" or "Microsoft.VisualStudio.TestPlatform.TestFramework");
            var analysis = new RelationshipExtractor(identity, project.Name, test, token).Extract(compilation);
            graph.Projects[id] = new(analysis, diagnostics
                .Where(d => d.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error)
                .Select(d => Describe(d, project.FilePath)).ToArray());
        }
        graph.ExtractionMs = extraction.Elapsed.TotalMilliseconds;
        var failure = graph.Workspace.Diagnostics.FirstOrDefault(d => d.Kind == WorkspaceDiagnosticKind.Failure);
        if (failure is not null) throw new InvalidOperationException(failure.Message);
    }

    /// <summary>
    /// Copies diagnostic text and its physical source coordinates without retaining compiler objects.
    /// </summary>
    private static IndexIssue Describe(Diagnostic diagnostic, string? project)
    {
        var location = diagnostic.Location;
        var span = location.GetLineSpan();
        var source = location.IsInSource && span.IsValid;
        var suggestion = diagnostic.Id switch
        {
            "CS0246" or "CS0234" => "Check the namespace and project or package references.",
            "CS0108" or "CS0114" => "Check whether the member should override or intentionally hide the inherited member.",
            "CS8632" => "Check the nullable annotations setting for this file or project.",
            _ => $"Review {diagnostic.Id} in the project build output and correct the declaration or project settings."
        };
        return new("C#", diagnostic.GetMessage(), source ? span.Path : project,
            source ? span.StartLinePosition.Line + 1 : null, source ? span.StartLinePosition.Character + 1 : null,
            diagnostic.Id, suggestion, diagnostic.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>
    /// Preserves selection order and publishes all lookups together.
    /// </summary>
    private bool Commit(Graph graph, long generation, string kind, Stopwatch timer, CancellationToken token)
    {
        var index = graph.Code ??= new LibraryIndex(graph.Selected.Select(id => graph.Projects[id].Analysis).ToArray());
        var docs = DocumentationIndexBuilder.Build(graph.Files, index.ResolveDocumentationLink, token, _current?.Documentation);
        graph.Documentation = docs;
        var issues = docs.Warnings.Select(w => new IndexIssue("Documentation", w.Message, w.Path, Suggestion: w.Suggestion))
            .Concat(graph.Workspace.Diagnostics.Select(d => new IndexIssue("Workspace", d.Message, options.SolutionPath,
                Suggestion: "Check project loading, restore dependencies and rebuild the solution.")))
            .Concat(graph.Projects.Values.SelectMany(p => p.Issues))
            .OrderByDescending(i => i.IsError).ThenBy(i => i.Source, StringComparer.Ordinal)
            .ThenBy(i => i.File, StringComparer.Ordinal).ThenBy(i => i.Line).ThenBy(i => i.Column)
            .ThenBy(i => i.Message, StringComparer.Ordinal).ToArray();
        var errors = issues.Count(i => i.IsError);
        var snapshot = new IndexSnapshot("", default, index, graph.Selected.Length,
            graph.Selected.Sum(id => graph.Solution.GetProject(id)!.DocumentIds.Count),
            issues.Length - errors, errors, timer.Elapsed, graph.ExtractionMs)
        {
            Documentation = docs, Issues = [.. issues]
        };
        token.ThrowIfCancellationRequested();
        if (!provider.Publish(generation, snapshot, kind)) return false;
        _current = graph;
        foreach (var warning in docs.Warnings) logger.LogWarning("Documentation: {Warning}", warning);
        logger.LogInformation("Published {Revision} ({Kind}): {Count} symbols in {Duration} ms.",
            provider.Status.Revision, kind, index.Symbols.Count, timer.ElapsedMilliseconds);
        return true;
    }

    /// <inheritdoc/>
    public void Dispose() => _current?.Workspace.Dispose();
}
