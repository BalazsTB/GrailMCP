using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.Extensions.Logging;

namespace Grail.MCP.Indexing.CSharp;

/// <summary>
/// Opens the Roslyn project graph and selects the projects visible to discovery.
/// </summary>
public sealed class SolutionLoader(ILogger<SolutionLoader> logger)
{
    /// <summary>
    /// Opens a fresh project graph, preserving the existing assembly and platform selection rules.
    /// </summary>
    internal async Task<(Solution Solution, ProjectId[] Selected)> OpenAsync(
        MSBuildWorkspace workspace, string path, CancellationToken cancellationToken)
    {
        IReadOnlyList<Project> projects;
        if (Path.GetExtension(path).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            projects = [await workspace.OpenProjectAsync(path, cancellationToken: cancellationToken)];
        else
        {
            var opened = await workspace.OpenSolutionAsync(path, cancellationToken: cancellationToken);
            projects = SelectProjects(opened.Projects.ToArray());
        }

        LogWorkspaceDiagnostics(workspace.Diagnostics);
        if (projects.Count == 0)
            throw new InvalidOperationException("The workspace has no loadable C# projects.");

        var solution = workspace.CurrentSolution;
        foreach (var project in solution.Projects)
            if (project.ParseOptions is { } options)
                solution = solution.WithProjectParseOptions(project.Id, options.WithDocumentationMode(DocumentationMode.Parse));

        return (solution, projects.Select(p => p.Id).ToArray());
    }

    /// <summary>
    /// One project per assembly name: X64, then AnyCpu, then other platforms; ties keep solution order.
    /// </summary>
    public IReadOnlyList<Project> SelectProjects(IReadOnlyList<Project> projects)
    {
        var selected = new List<Project>();
        foreach (var group in projects
            .Where(p => p.Language == LanguageNames.CSharp)
            .GroupBy(p => p.AssemblyName, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group
                .Select((project, order) => (Project: project, Order: order))
                .OrderBy(x => PlatformRank(x.Project))
                .ThenBy(x => x.Order)
                .Select(x => x.Project)
                .ToArray();

            selected.Add(ordered[0]);
            foreach (var skipped in ordered.Skip(1))
            {
                logger.LogWarning(
                    "Skipping project {Skipped}: it builds the same assembly {Assembly} as {Kept}.",
                    skipped.Name,
                    group.Key,
                    ordered[0].Name);
            }
        }

        return selected;
    }

    /// <summary>
    /// Assigns the selection priority for duplicate assembly names.
    /// </summary>
    private static int PlatformRank(Project project) => project.CompilationOptions?.Platform switch
    {
        Platform.X64 => 0,
        Platform.AnyCpu or Platform.AnyCpu32BitPreferred => 1,
        _ => 2,
    };

    /// <summary>
    /// Reports a bounded sample of workspace diagnostics.
    /// </summary>
    private void LogWorkspaceDiagnostics(IReadOnlyCollection<WorkspaceDiagnostic> diagnostics)
    {
        if (diagnostics.Count == 0)
        {
            logger.LogInformation("MSBuildWorkspace reported 0 diagnostics.");
            return;
        }

        logger.LogWarning("MSBuildWorkspace reported {Count} diagnostics.", diagnostics.Count);
        foreach (var diagnostic in diagnostics.Take(20))
            logger.LogWarning("{Kind}: {Message}", diagnostic.Kind, diagnostic.Message);
    }
}
