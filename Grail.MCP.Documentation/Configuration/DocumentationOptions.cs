namespace Grail.MCP.Documentation.Configuration;

/// <summary>
/// Explicit Markdown roots, resolved relative to the configured solution or project.
/// </summary>
public sealed class DocumentationOptions
{
    public static StringComparer Paths { get; } = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    public static DocumentationOptions Empty { get; } = new([]);
    public IReadOnlyList<string> Roots { get; }

    /// <summary>
    /// Keeps the outermost root so overlapping folders have one stable relative identity.
    /// </summary>
    public DocumentationOptions(IEnumerable<string> folders)
    {
        var roots = folders.Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
            .Distinct(Paths).OrderBy(path => path.Length).ThenBy(path => path, Paths).ToArray();
        Roots = Array.AsReadOnly(roots.Where(path => !roots.Any(other => !Paths.Equals(path, other)
            && Contains(other, path))).ToArray());
    }

    /// <summary>
    /// Reads the same semicolon-separated setting used by the installer and dashboard.
    /// </summary>
    public static DocumentationOptions Parse(string solutionPath, string folders) =>
        new(folders.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.GetFullPath(folder, Path.GetDirectoryName(Path.GetFullPath(solutionPath))!)));

    /// <summary>
    /// Tests complete directory boundaries, including a volume root.
    /// </summary>
    public static bool Contains(string root, string path) =>
        Paths.Equals(root, path) || path.StartsWith(Path.EndsInDirectorySeparator(root)
            ? root : root + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
