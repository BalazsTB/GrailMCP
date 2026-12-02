using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Library.MCP.DataModels;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace Library.MCP.Indexing;

/// <summary>Read evaluated WPF items, including SDK globs, removals and linked files.</summary>
internal static class XamlProjectItems
{
    public static async Task<IReadOnlyList<XamlFile>> ReadAsync(Project project, string? solutionDirectory,
        ILogger logger, CancellationToken cancellationToken)
    {
        var projectPath = project.FilePath!;
        try
        {
            // Roslyn adds "(target framework)" to the project name when it loads multiple inner builds.
            var prefix = Path.GetFileNameWithoutExtension(projectPath) + "(";
            var framework = project.Name.StartsWith(prefix, StringComparison.Ordinal) && project.Name.EndsWith(')')
                ? project.Name[prefix.Length..^1] : null;
            using var evaluation = await EvaluateAsync(projectPath, solutionDirectory, framework, cancellationToken);
            var properties = evaluation.RootElement.GetProperty("Properties");
            var frameworks = properties.GetProperty("TargetFrameworks").GetString();
            if (framework is null && string.IsNullOrEmpty(properties.GetProperty("TargetFramework").GetString())
                && !string.IsNullOrWhiteSpace(frameworks))
            {
                using var inner = await EvaluateAsync(projectPath, solutionDirectory, frameworks.Split(';')[0], cancellationToken);
                return GetFiles(inner.RootElement, project);
            }
            return GetFiles(evaluation.RootElement, project);
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or JsonException or InvalidOperationException)
        {
            logger.LogWarning("Cannot evaluate XAML items in {Project}: {Message}", projectPath, ex.Message);
            return [];
        }
    }

    private static IReadOnlyList<XamlFile> GetFiles(JsonElement evaluation, Project project)
    {
        var items = evaluation.GetProperty("Items");
        var properties = evaluation.GetProperty("Properties");
        // A resource-only legacy library can import the WPF build targets without referencing a WPF type.
        var resourceTargets = properties.GetProperty("PrepareResourcesDependsOn").GetString() ?? "";
        var isWpf = string.Equals(properties.GetProperty("UseWPF").GetString(), "true", StringComparison.OrdinalIgnoreCase)
            || resourceTargets.Split(';', StringSplitOptions.TrimEntries).Contains("MarkupCompilePass1", StringComparer.OrdinalIgnoreCase)
            || project.MetadataReferences.OfType<PortableExecutableReference>().Any(r =>
                string.Equals(Path.GetFileName(r.FilePath), "PresentationFramework.dll", StringComparison.OrdinalIgnoreCase));
        if (!isWpf)
            return [];

        var directory = Path.GetDirectoryName(project.FilePath!)!;
        var files = new List<XamlFile>();
        var itemKinds = new[] { "Page", "Resource", "ApplicationDefinition", "Content" };
        foreach (var (kind, item) in itemKinds.SelectMany(kind => items.GetProperty(kind).EnumerateArray().Select(item => (kind, item))))
        {
            var physical = item.GetProperty("FullPath").GetString()!;
            if (!Path.GetExtension(physical).Equals(".xaml", StringComparison.OrdinalIgnoreCase))
                continue;
            var logical = Metadata(item, "LogicalName");
            if (logical is null)
            {
                var path = Metadata(item, "Link")?.Replace('\\', Path.DirectorySeparatorChar) ?? physical;
                var relative = Path.GetRelativePath(directory, Path.GetFullPath(path, directory));
                logical = Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    ? Path.GetFileName(path) : relative;
            }
            files.Add(new(physical, logical.Replace('\\', '/'), UsageOnly: kind is "ApplicationDefinition" or "Content"));
        }
        return files.DistinctBy(f => (f.FilePath, f.LogicalPath)).ToArray();
    }

    private static string? Metadata(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.GetString() is { Length: > 0 } text ? text : null;

    private static async Task<JsonDocument> EvaluateAsync(string projectPath, string? solutionDirectory,
        string? framework, CancellationToken cancellationToken)
    {
        var host = Environment.ProcessPath;
        var dotnet = string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase)
            ? host! : Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var start = new ProcessStartInfo(dotnet)
        {
            WorkingDirectory = Path.GetDirectoryName(projectPath)!,
            ArgumentList = { "msbuild", projectPath, "-nologo", "-getItem:Page,Resource,ApplicationDefinition,Content",
                "-getProperty:UseWPF,TargetFramework,TargetFrameworks,PrepareResourcesDependsOn", "-p:DesignTimeBuild=true" },
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.Environment["DOTNET_NOLOGO"] = "1";
        if (solutionDirectory is not null)
            start.ArgumentList.Add("-p:SolutionDir=" + solutionDirectory + Path.DirectorySeparatorChar);
        if (framework is not null)
            start.ArgumentList.Add("-p:TargetFramework=" + framework);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw;
        }
        var output = await stdout;
        var errors = await stderr;
        if (process.ExitCode != 0)
            throw new InvalidOperationException(errors.Length == 0 ? output.Trim() : errors.Trim());
        return JsonDocument.Parse(output);
    }
}
