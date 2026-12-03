using Library.MCP.DataModels;
using YamlDotNet.Core;

namespace Library.MCP.Indexing;

/// <summary>Maps public IDs to files selected at startup. Reads can only use this map.</summary>
public sealed class ContextCatalog
{
    private sealed record Entry(ContextNote Note, string Root, bool InsideSolution);
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ?
        StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Dictionary<string, Entry> _entries;
    private readonly Dictionary<string, string> _idsByPath;
    public IReadOnlyList<ContextNote> Notes { get; }
    public static ContextCatalog Empty { get; } = new([]);

    private ContextCatalog(IEnumerable<Entry> entries)
    {
        _entries = entries.ToDictionary(e => e.Note.Id, StringComparer.Ordinal);
        Notes = _entries.Values.Select(e => e.Note).OrderBy(n => n.Id, StringComparer.Ordinal).ToArray();
        _idsByPath = Notes.ToDictionary(n => n.FilePath, n => n.Id, Paths);
    }

    public ContextNote? Find(string id) => _entries.GetValueOrDefault(id)?.Note;

    public static async Task<ContextCatalog> ScanAsync(string solutionPath, IReadOnlyList<string> roots,
        Action<string> warn, CancellationToken cancellationToken)
    {
        if (roots.Count == 0) return Empty;
        var solutionDirectory = PhysicalDirectory(Path.GetDirectoryName(Path.GetFullPath(solutionPath))!);
        var seen = new HashSet<string>(Paths);
        var entries = new List<Entry>();
        foreach (var configuredRoot in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string root;
            try { root = PhysicalDirectory(Path.GetFullPath(configuredRoot, solutionDirectory)); }
            catch (Exception ex) when (IsFileError(ex)) { warn($"context: {configuredRoot}: {ex.Message}"); continue; }

            foreach (var path in Files(root, warn, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!seen.Add(path)) continue;
                var relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
                var id = relative[..^3];
                if (Path.GetFileNameWithoutExtension(path) is "" or "." or "..")
                {
                    warn($"context: {path}: file name cannot identify a note");
                    continue;
                }
                var inside = ContainsPath(solutionDirectory, path);
                try
                {
                    var parsed = await ReadFile(path, id, inside, cancellationToken);
                    if (parsed is not null) entries.Add(new(parsed.Read.Note, root, inside));
                }
                catch (Exception ex) when (IsFileError(ex)) { warn($"context: {path}: {ex.Message}"); }
            }
        }

        var unique = new List<Entry>();
        foreach (var group in entries.GroupBy(n => n.Note.Id, StringComparer.Ordinal))
        {
            if (group.Count() == 1) unique.Add(group.First());
            else warn($"context: conflicting ID '{group.Key}': {string.Join(", ", group.Select(e => e.Note.FilePath))}");
        }
        return new(unique);
    }

    public async Task<ContextRead?> ReadAsync(string id, CancellationToken cancellationToken)
    {
        if (!_entries.TryGetValue(id, out var entry)) return null;
        try
        {
            var parsed = await ReadFile(entry.Note.FilePath, id, entry.InsideSolution, cancellationToken);
            if (parsed is null) return null;
            var related = parsed.Links.Select(link => RelatedId(entry, link)).OfType<string>()
                .Where(target => target != id).Distinct(StringComparer.Ordinal).ToArray();
            return parsed.Read with { RelatedIds = related };
        }
        catch (Exception ex) when (IsFileError(ex)) { return null; }
    }

    private string? RelatedId(Entry entry, string link)
    {
        var end = link.IndexOfAny(['#', '?']);
        var target = Uri.UnescapeDataString(end < 0 ? link : link[..end]);
        if (!target.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(target) ||
            Uri.TryCreate(target, UriKind.Absolute, out _)) return null;
        try
        {
            var path = Path.GetFullPath(target, Path.GetDirectoryName(entry.Note.FilePath)!);
            return ContainsPath(entry.Root, path) ? _idsByPath.GetValueOrDefault(path) : null;
        }
        catch (Exception ex) when (IsFileError(ex)) { return null; }
    }

    private static IEnumerable<string> Files(string root, Action<string> warn, CancellationToken token)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(root));
        while (pending.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            FileSystemInfo[] children;
            try
            {
                if (!Paths.Equals(directory.FullName, PhysicalDirectory(directory.FullName))) continue;
                children = directory.GetFileSystemInfos();
            }
            catch (Exception ex) when (IsFileError(ex)) { warn($"context: {directory.FullName}: {ex.Message}"); continue; }
            foreach (var child in children)
            {
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (child is DirectoryInfo subdir)
                {
                    if (!child.Name.StartsWith('.')) pending.Push(subdir);
                }
                else if (child.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase))
                    yield return child.FullName;
            }
        }
    }

    private static async Task<ParsedContext?> ReadFile(string path, string id, bool insideSolution, CancellationToken token)
    {
        // Paths in the snapshot are canonical. Reject a replaced parent directory or file link.
        if (IsRedirected(path)) return null;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (IsRedirected(path)) return null;
        using var reader = new StreamReader(stream);
        var text = await reader.ReadToEndAsync(token);
        return ContextMarkdown.Parse(text, id, path, File.GetLastWriteTimeUtc(path), insideSolution);
    }

    private static bool IsRedirected(string path)
    {
        var parent = Path.GetDirectoryName(path)!;
        return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) || !Paths.Equals(parent, PhysicalDirectory(parent));
    }

    private static string PhysicalDirectory(string path, int depth = 0)
    {
        if (depth > 40) throw new IOException("Too many directory links.");
        var root = Path.GetPathRoot(path)!;
        var result = root;
        foreach (var component in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = new DirectoryInfo(Path.Combine(result, component));
            result = dir.Attributes.HasFlag(FileAttributes.ReparsePoint)
                ? PhysicalDirectory((dir.ResolveLinkTarget(true) ?? throw new IOException("Unresolved directory link.")).FullName, depth + 1)
                : dir.FullName;
        }
        return result;
    }

    private static bool ContainsPath(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static bool IsFileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or FormatException or YamlException;
}
