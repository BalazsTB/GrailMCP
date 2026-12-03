namespace Library.MCP.Configuration;

/// <summary>Validates the BASE_LIBRARY_SOLUTION value.</summary>
public static class ConfigValidator
{
    public const string VariableName = "BASE_LIBRARY_SOLUTION";

    private static readonly string[] Extensions = [".csproj", ".sln", ".slnx"];

    public static IReadOnlyList<string> NoteRoots(string? value, string solutionPath, Action<string> warn)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        var directory = Path.GetDirectoryName(Path.GetFullPath(solutionPath))!;
        var roots = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var path in value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                roots.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, directory)));
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                warn($"Skipping invalid notes root '{path}': {ex.Message}");
            }
        }
        return roots.Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Returns an error message, or null when the path is valid.</summary>
    public static string? Validate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return $"{VariableName} is not set. Set it to the path of a .csproj, .sln or .slnx file.";

        if (!Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            return $"{VariableName} must point to a .csproj, .sln or .slnx file: {path}";

        if (!File.Exists(path))
            return $"{VariableName} file not found: {path}";

        return null;
    }
}
