namespace Grail.MCP.Configuration;

/// <summary>
/// Reads the library location independently of the clients connecting to Grail.
/// </summary>
internal static class ServerSettings
{
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail.MCP", "settings.json");

    /// <summary>
    /// Uses the installed settings or the environment for a standalone launch without a settings file.
    /// </summary>
    public static string? ReadSolutionPath()
    {
        if (!File.Exists(FilePath))
            return Environment.GetEnvironmentVariable(ConfigValidator.VariableName);

        using var settings = new ConfigurationManager();
        settings.AddJsonFile(FilePath);
        return settings[ConfigValidator.VariableName];
    }
}
