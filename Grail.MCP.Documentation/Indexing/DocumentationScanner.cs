using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Grail.MCP.Documentation.Configuration;
using Grail.MCP.Documentation.Models;
using Grail.MCP.Documentation.Parsing;

namespace Grail.MCP.Documentation.Indexing;

/// <summary>
/// Captured inputs, including ineligible files so a later opt-in is detected during reconciliation.
/// </summary>
public sealed class DocumentationFiles
{
    internal ImmutableDictionary<string, Input> Files { get; }
    public static DocumentationFiles Empty { get; } = new(
        ImmutableDictionary.Create<string, Input>(DocumentationOptions.Paths));

    /// <summary>
    /// Retains only a fingerprint and immutable parse result, never an open file.
    /// </summary>
    internal sealed record Input(string? Hash, DocumentationEntry? Entry, DocumentationWarning? Warning);

    /// <summary>
    /// Freezes the inputs of one scan.
    /// </summary>
    internal DocumentationFiles(ImmutableDictionary<string, Input> files) => Files = files;
}

/// <summary>
/// Scans only explicit roots. Incremental edits reuse every unchanged file and its parsed sections.
/// </summary>
public sealed class DocumentationScanner(DocumentationOptions options)
{
    /// <summary>
    /// Detects files inside configured folders without accepting sibling paths with similar names.
    /// </summary>
    public bool Includes(string path) => options.Roots.Any(root => DocumentationOptions.Contains(root, path));

    /// <summary>
    /// Reconciles membership and hashes or refreshes a known set of Markdown files.
    /// Returns the previous object for duplicate events and identical content.
    /// </summary>
    public DocumentationFiles Scan(DocumentationFiles previous, CancellationToken token,
        IReadOnlyCollection<string>? changes = null)
    {
        if (options.Roots.Count == 0) return DocumentationFiles.Empty;
        var files = previous.Files.ToBuilder();
        if (changes is not null && changes.All(path => IsMarkdown(path) && !Directory.Exists(path)) &&
            !files.Values.Any(file => file.Hash is null))
        {
            foreach (var path in changes)
            {
                token.ThrowIfCancellationRequested();
                var root = options.Roots.FirstOrDefault(dir => DocumentationOptions.Contains(dir, path));
                if (root is null || !Path.IsPathFullyQualified(path) ||
                    !DocumentationOptions.Paths.Equals(path, Path.GetFullPath(path))) continue;
                if (File.Exists(path) && SafePath(root, path)) Capture(root, path);
                else files.Remove(path);
            }
        }
        else
        {
            var seen = new HashSet<string>(DocumentationOptions.Paths);
            foreach (var root in options.Roots)
            {
                if (!SafePath(root, root))
                {
                    seen.Add(root);
                    files[root] = new(null, null, new(root, "Unavailable or linked documentation root.",
                        "Choose an existing, readable directory without links in Settings."));
                    continue;
                }
                var pending = new Stack<string>();
                pending.Push(root);
                while (pending.TryPop(out var folder))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                        {
                            token.ThrowIfCancellationRequested();
                            if (Ignored(item)) continue;
                            if (item is DirectoryInfo) pending.Push(item.FullName);
                            else if (IsMarkdown(item.Name))
                            {
                                seen.Add(item.FullName);
                                Capture(root, item.FullName);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        seen.Add(folder);
                        files[folder] = new(null, null, new(folder, "Cannot enumerate documentation folder.",
                            "Check the directory and its read permissions."));
                    }
                }
            }
            foreach (var path in previous.Files.Keys.Where(p => !seen.Contains(p))) files.Remove(path);
        }
        var snapshot = files.ToImmutable();
        return ReferenceEquals(snapshot, previous.Files) ? previous : new(snapshot);

        void Capture(string root, string path)
        {
            var id = Path.GetRelativePath(root, path)[..^3].Replace(Path.DirectorySeparatorChar, '/');
            string? hash = null;
            try
            {
                var bytes = File.ReadAllBytes(path);
                hash = Convert.ToHexString(SHA256.HashData(bytes));
                if (previous.Files.TryGetValue(path, out var old) && old.Hash == hash &&
                    (old.Entry is null || old.Entry.Id == id)) return;
                var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
                files[path] = new(hash, MarkdownParser.Parse(id, text), null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or YamlDotNet.Core.YamlException or ArgumentException or FormatException)
            {
                files[path] = new(hash, null, DocumentationWarning.FromException(path, ex));
            }
        }
    }

    /// <summary>
    /// Recognizes Markdown extensions on all supported filesystems.
    /// </summary>
    private static bool IsMarkdown(string path) => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Skips hidden entries, generated outputs and links, including linked files.
    /// </summary>
    private static bool Ignored(FileSystemInfo item) => item.Name.StartsWith('.') ||
        (item.Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) != 0 ||
        item is DirectoryInfo && (item.Name.Equals("bin", StringComparison.OrdinalIgnoreCase)
            || item.Name.Equals("obj", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// An individual watcher notification may originate inside a linked or excluded directory.
    /// </summary>
    private static bool SafePath(string root, string path)
    {
        try
        {
            if (!Directory.Exists(root)) return false;
            for (var dir = new DirectoryInfo(root); dir is not null; dir = dir.Parent)
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            if (DocumentationOptions.Paths.Equals(root, path)) return true;
            if (Ignored(new FileInfo(path))) return false;
            for (var dir = Directory.GetParent(path); dir is not null; dir = dir.Parent)
            {
                if (DocumentationOptions.Paths.Equals(root, dir.FullName)) return true;
                if (Ignored(dir)) return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }
}
