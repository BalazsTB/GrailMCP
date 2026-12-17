using Grail.MCP.Documentation.Configuration;
using Grail.MCP.Indexing.Refresh;
using Microsoft.Extensions.Logging;

namespace Grail.MCP.Indexing.Monitoring;

/// <summary>
/// Converts filesystem events to invalidations. A failed watcher is replaced on the next reload.
/// </summary>
public sealed class IndexChangeMonitor(IndexOptions options, IndexProvider provider, ILogger<IndexChangeMonitor> logger) : IDisposable
{
    // An empty string cannot collide with an absolute watcher path.
    internal const string Rescan = "";
    private List<FileSystemWatcher> _watchers = [];

    /// <summary>
    /// Enables the replacement set before closing previous watchers to cover handover races.
    /// </summary>
    internal void Watch(InputManifest scope)
    {
        var next = new List<FileSystemWatcher>();
        var recursive = new DocumentationOptions(scope.Roots.Concat(options.Documentation.Roots)).Roots;
        foreach (var folder in recursive.Concat(scope.ExtraFolders).Distinct(InputManifest.Paths))
        {
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = recursive.Contains(folder, InputManifest.Paths),
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                                   NotifyFilters.LastWrite | NotifyFilters.Size
                };
                next.Add(watcher);
                watcher.Changed += (_, e) => Observe(scope, e.FullPath, false);
                watcher.Created += (_, e) => Observe(scope, e.FullPath, true);
                watcher.Deleted += (_, e) => Observe(scope, e.FullPath, true);
                watcher.Renamed += (_, e) =>
                {
                    Observe(scope, e.OldFullPath, true);
                    Observe(scope, e.FullPath, true);
                };
                watcher.Error += (_, e) =>
                {
                    logger.LogWarning(e.GetException(), "Lost index events under {Folder}. Reloading.", folder);
                    provider.Invalidate(folder, true);
                };
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                logger.LogWarning(ex, "Cannot watch {Folder}. Using periodic reconciliation.", folder);
            }
        }
        var previous = _watchers;
        _watchers = next;
        foreach (var watcher in previous) watcher.Dispose();
    }

    /// <summary>
    /// Recognizes atomic document replacements as well as additions and deletions.
    /// </summary>
    private void Observe(InputManifest scope, string path, bool membership)
    {
        if (options.Documentation.Roots.Any(root => DocumentationOptions.Contains(root, path)))
        {
            if (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                provider.Invalidate(path, false);
                return;
            }
            if (membership && !scope.Relevant(path) && (Directory.Exists(path) || !File.Exists(path)))
            {
                // A directory move can also add or remove project inputs. Reconcile both manifests.
                provider.Invalidate(Rescan, false);
                return;
            }
        }
        if (!scope.Relevant(path) && !(membership && scope.DirectoryChanged(path))) return;
        logger.LogDebug("Detected index input change at {Path}.", path);
        provider.Invalidate(path, !scope.IsDocument(path));
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var watcher in _watchers) watcher.Dispose();
        _watchers.Clear();
    }
}
