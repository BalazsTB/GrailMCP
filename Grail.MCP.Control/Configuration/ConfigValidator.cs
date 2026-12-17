namespace Grail.MCP.Configuration;

/// <summary>
/// Validates the library path used by the server and settings editor.
/// </summary>
public static class ConfigValidator
{
    public const string VariableName = "BASE_LIBRARY_SOLUTION";

    private static readonly string[] Extensions = [".csproj", ".sln", ".slnx"];

    /// <summary>
    /// Returns an error message, or null when the path is valid.
    /// </summary>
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
