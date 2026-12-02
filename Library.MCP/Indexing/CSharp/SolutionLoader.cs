using Library.MCP.DataModels;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.Extensions.Logging;

namespace Library.MCP.Indexing;

public sealed record LoadedProject(string AssemblyName, Compilation? Compilation, IReadOnlyList<XamlFile> XamlFiles,
    string? DirectoryPath = null);

/// <summary>Loads the compilation and evaluated XAML items for each selected project.</summary>
public sealed class SolutionLoader(ILogger<SolutionLoader> logger)
{
    public async Task<IReadOnlyList<LoadedProject>> LoadAsync(string path, CancellationToken cancellationToken)
    {
        using var workspace = MSBuildWorkspace.Create();

        IReadOnlyList<Project> projects;
        var singleProject = Path.GetExtension(path).Equals(".csproj", StringComparison.OrdinalIgnoreCase);
        if (singleProject)
        {
            projects = [await workspace.OpenProjectAsync(path, cancellationToken: cancellationToken)];
        }
        else
        {
            var solution = await workspace.OpenSolutionAsync(path, cancellationToken: cancellationToken);
            projects = SelectProjects(solution.Projects.ToArray());
        }

        LogWorkspaceDiagnostics(workspace.Diagnostics);

        var loaded = new List<LoadedProject>();
        foreach (var project in projects)
        {
            var withDocs = project.ParseOptions is null
                ? project
                : project.WithParseOptions(project.ParseOptions.WithDocumentationMode(DocumentationMode.Parse));

            var compilation = await withDocs.GetCompilationAsync(cancellationToken);
            var xaml = await XamlProjectItems.ReadAsync(project, singleProject ? null : Path.GetDirectoryName(Path.GetFullPath(path)),
                logger, cancellationToken);
            loaded.Add(new(project.AssemblyName ?? project.Name, compilation, xaml, Path.GetDirectoryName(project.FilePath)));
            if (compilation is null)
            {
                logger.LogWarning("Project {Project} has no C# compilation.", project.Name);
                continue;
            }

            var errors = compilation.GetDeclarationDiagnostics(cancellationToken)
                .Count(d => d.Severity == DiagnosticSeverity.Error);
            logger.LogInformation(
                "Loaded project {Project} ({Platform}): {Documents} documents, {Errors} declaration errors.",
                project.Name,
                project.CompilationOptions?.Platform,
                project.DocumentIds.Count,
                errors);
        }

        return loaded;
    }

    /// <summary>One project per assembly name: X64, then AnyCpu, then other platforms; ties keep solution order.</summary>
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

    private static int PlatformRank(Project project) => project.CompilationOptions?.Platform switch
    {
        Platform.X64 => 0,
        Platform.AnyCpu or Platform.AnyCpu32BitPreferred => 1,
        _ => 2,
    };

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
