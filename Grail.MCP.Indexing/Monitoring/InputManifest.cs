using System.Security.Cryptography;
using Microsoft.CodeAnalysis;

namespace Grail.MCP.Indexing.Monitoring;

/// <summary>
/// Tracks project roots, linked files and structural inputs, including changes missed by watchers.
/// </summary>
internal sealed class InputManifest
{
    internal static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    // Legacy WPF projects also emit design-time intermediates into obj64 while MSBuild opens them.
    private static readonly HashSet<string> Ignored = new(["bin", "obj", "obj64", ".git", ".vs"], Paths);
    private static readonly string[] AncestorFiles =
        ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "global.json", ".editorconfig"];
    private readonly HashSet<string> _explicit = new(Paths);
    private readonly HashSet<string> _documents = new(Paths);
    private readonly HashSet<string> _roots = new(Paths);
    internal IEnumerable<string> Roots => _roots;
    internal IEnumerable<string> ExtraFolders => _explicit.Select(p => Path.GetDirectoryName(p)!)
        .Where(Directory.Exists).Distinct(Paths).Where(p => !InProject(p));

    /// <summary>
    /// Constructs the scope from the actual graph, including referenced projects outside the solution folder.
    /// </summary>
    internal InputManifest(string entry, Solution? solution = null)
    {
        _explicit.Add(entry);
        if (solution is null)
        {
            _roots.Add(Path.GetDirectoryName(entry)!);
            return;
        }
        foreach (var project in solution.Projects)
        {
            if (project.FilePath is not { } path) continue;
            _explicit.Add(path);
            var root = Path.GetDirectoryName(path)!;
            _roots.Add(root);
            var intermediate = Path.Combine(root, "obj");
            _explicit.Add(Path.Combine(intermediate, "project.assets.json"));
            _explicit.Add(Path.Combine(intermediate, Path.GetFileName(path) + ".nuget.g.props"));
            _explicit.Add(Path.Combine(intermediate, Path.GetFileName(path) + ".nuget.g.targets"));
            foreach (var document in project.Documents.Concat<TextDocument>(project.AdditionalDocuments)
                         .Concat(project.AnalyzerConfigDocuments))
            {
                if (document.FilePath is not { } file || IgnoredPath(root, file)) continue;
                _explicit.Add(file);
                if (document is Document && file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    _documents.Add(file);
            }
            AddAncestors(root);
        }
        _roots.RemoveWhere(root => _roots.Any(other => !Paths.Equals(other, root) && Below(other, root)));
    }

    /// <summary>
    /// Includes inherited build settings and ordinary or linked worktree Git references.
    /// </summary>
    private void AddAncestors(string root)
    {
        var foundGit = false;
        for (var parent = new DirectoryInfo(root); parent is not null; parent = parent.Parent)
        {
            foreach (var file in AncestorFiles) _explicit.Add(Path.Combine(parent.FullName, file));
            if (foundGit) continue;
            var git = Path.Combine(parent.FullName, ".git");
            if (File.Exists(git))
            {
                _explicit.Add(git);
                var link = File.ReadAllText(git).Trim();
                if (link.StartsWith("gitdir: ", StringComparison.Ordinal))
                    git = Path.GetFullPath(link[8..], parent.FullName);
            }
            var head = Path.Combine(git, "HEAD");
            if (!File.Exists(head)) continue;
            foundGit = true;
            _explicit.Add(head);
            var reference = File.ReadAllText(head).Trim();
            var common = Path.Combine(git, "commondir");
            if (File.Exists(common)) git = Path.GetFullPath(File.ReadAllText(common).Trim(), git);
            if (reference.StartsWith("ref: refs/", StringComparison.Ordinal))
            {
                var target = Path.GetFullPath(reference[5..], git);
                if (Below(git, target)) _explicit.Add(target);
            }
        }
    }

    /// <summary>
    /// Checks ancestry using directory boundaries.
    /// </summary>
    private static bool Below(string root, string path) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>
    /// Filters build outputs and private tooling directories.
    /// </summary>
    private static bool IgnoredPath(string root, string path) =>
        Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).Any(Ignored.Contains);

    /// <summary>
    /// Identifies paths already covered by recursive project monitoring.
    /// </summary>
    private bool InProject(string path) =>
        _roots.Any(root => (Paths.Equals(root, path) || Below(root, path)) && !IgnoredPath(root, path));

    /// <summary>
    /// A replacement at the same document path can use the incremental path after fingerprinting.
    /// </summary>
    internal bool IsDocument(string path) => _documents.Contains(path);

    /// <summary>
    /// Selects files capable of changing a project's evaluated inputs.
    /// </summary>
    internal bool Relevant(string path) => _explicit.Contains(path) || InProject(path) &&
        Path.GetExtension(path).ToLowerInvariant() is ".cs" or ".csproj" or ".props" or ".targets" or ".editorconfig";

    /// <summary>
    /// Detects moves of directories containing relevant files.
    /// </summary>
    internal bool DirectoryChanged(string path) => InProject(path) &&
        (Directory.Exists(path) || _explicit.Any(file => Below(path, file)));

    /// <summary>
    /// Computes fingerprints for reconciliation and full build verification.
    /// </summary>
    internal Dictionary<string, string?> Scan(CancellationToken token, DateTime? openedAt = null)
    {
        var scanStarted = DateTime.UtcNow;
        var result = new Dictionary<string, string?>(Paths);
        var pending = new Stack<string>(_roots);
        while (pending.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            // New project roots may have been discovered only after MSBuild evaluated their globs.
            if (openedAt is { } start)
            {
                var timestamp = Directory.GetLastWriteTimeUtc(directory);
                if (timestamp >= start && timestamp <= scanStarted) throw new InputsChangedException();
            }
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo folder)
                {
                    if (!Ignored.Contains(folder.Name) && !folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        pending.Push(folder.FullName);
                }
                else if (Relevant(entry.FullName)) result.TryAdd(entry.FullName, null);
            }
        }
        foreach (var path in _explicit) result.TryAdd(path, null);
        foreach (var path in result.Keys)
        {
            token.ThrowIfCancellationRequested();
            if (openedAt is { } start)
            {
                var timestamp = File.GetLastWriteTimeUtc(path);
                if (timestamp >= start && timestamp <= scanStarted) throw new InputsChangedException();
            }
            result[path] = Hash(path);
        }
        return result;
    }

    /// <summary>
    /// Missing optional files remain in the manifest so later creation is detected.
    /// </summary>
    internal static string? Hash(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    /// <summary>
    /// Includes membership changes and same-size, same-timestamp rewrites.
    /// </summary>
    internal static bool Matches(Dictionary<string, string?> left, Dictionary<string, string?> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var hash) && hash == pair.Value);
}

/// <summary>
/// A newly discovered input changed while the workspace was evaluating its project graph.
/// </summary>
internal sealed class InputsChangedException : Exception;
