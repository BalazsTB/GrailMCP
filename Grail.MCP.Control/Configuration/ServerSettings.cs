using System.Text.Json;
using System.Text.Json.Nodes;

namespace Grail.MCP.Configuration;

/// <summary>
/// A snapshot of the account's settings. Saving an edit preserves other keys and detects concurrent edits.
/// </summary>
public sealed class ServerSettings
{
    public const int McpPort = 48765;
    private const string NotesKey = "BASE_LIBRARY_NOTES";
    private readonly string _path;
    private readonly string? _original;
    private readonly JsonObject _document;

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail.MCP", "settings.json");
    public string SolutionPath { get; }
    public string NotesPath { get; }

    /// <summary>
    /// Reads existing JSON, including comments and older settings containing only the project path.
    /// </summary>
    private ServerSettings(string path, string? original)
    {
        _path = path;
        _original = original;
        var options = new JsonNodeOptions { PropertyNameCaseInsensitive = true };
        try
        {
            _document = original is null ? new JsonObject(options) :
                JsonNode.Parse(original, options, new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
                }) as JsonObject ?? throw new InvalidDataException($"Expected a JSON object in {path}.");
            SolutionPath = ReadString(ConfigValidator.VariableName);
            NotesPath = ReadString(NotesKey);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException($"Could not read settings in {path}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Loads the per-user file, falling back to environment settings if the file is absent.
    /// </summary>
    public static ServerSettings Load(string? path = null)
    {
        path = Path.GetFullPath(path ?? FilePath);
        return new ServerSettings(path, ReadExisting(path));
    }

    /// <summary>
    /// Validates all paths and replaces the file atomically after checking the editor's original version.
    /// </summary>
    public void Save(string solutionPath, string notesPath)
    {
        var error = ConfigValidator.Validate(solutionPath);
        if (error is not null) throw new ArgumentException(error);
        var solution = Path.GetFullPath(solutionPath);
        var notes = notesPath.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.GetFullPath(folder, Path.GetDirectoryName(solution)!)).ToArray();
        foreach (var folder in notes)
            if (!Directory.Exists(folder)) throw new ArgumentException($"Notes folder does not exist: {folder}");

        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        using var editLock = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        if (ReadExisting(_path) != _original)
            throw new IOException("Settings changed in another editor. Reopen Settings to load the latest values.");

        var document = (JsonObject)_document.DeepClone();
        document[ConfigValidator.VariableName] = solution;
        document[NotesKey] = string.Join(';', notes);
        var temporary = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(temporary, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            if (_original is null) File.Move(temporary, _path);
            else File.Replace(temporary, _path, destinationBackupFileName: null);
        }
        finally { File.Delete(temporary); }
    }

    /// <summary>
    /// Returns a saved string or the standalone environment default for a missing file.
    /// </summary>
    private string ReadString(string key) =>
        (_original is null ? Environment.GetEnvironmentVariable(key) : _document[key]?.GetValue<string>()) ?? "";

    /// <summary>
    /// Distinguishes an absent file from an unreadable file.
    /// </summary>
    private static string? ReadExisting(string path)
    {
        try { return File.ReadAllText(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
