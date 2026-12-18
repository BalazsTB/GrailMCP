namespace Grail.MCP.Documentation.Models;

/// <summary>
/// Retains the offending Markdown path and guidance while keeping it separate from searchable content.
/// </summary>
public sealed record DocumentationWarning(string Path, string Message, string Suggestion)
{
    /// <summary>
    /// Provides concrete front matter examples for common opt-in and validation errors.
    /// </summary>
    internal static DocumentationWarning FromException(string path, Exception error)
    {
        var suggestion = error.Message switch
        {
            "Missing title." => "Add a top-level YAML field such as title: Receiving stock, and check kind: General or kind: Hardware.",
            "Missing kind." or "Kind must be General or Hardware." => "Set kind: General or kind: Hardware in the YAML header.",
            "Missing manufacturer." => "Add the manufacturer field to the manual's YAML header.",
            "Hardware requires at least one model." => "List one or more device models, for example models: [MX-200].",
            "Missing closing YAML delimiter." => "End the YAML header with --- on its own line.",
            _ when error.Message.StartsWith("Expected a list", StringComparison.Ordinal) =>
                "Use a YAML sequence, for example [first, second].",
            _ when error is UnauthorizedAccessException or IOException => "Check that the file exists and is readable.",
            _ => "Check the YAML header against the general or hardware template, then save the file."
        };
        return new(path, error.Message, suggestion);
    }
}
