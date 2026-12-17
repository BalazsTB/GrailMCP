namespace Grail.MCP.Indexing.Search;

/// <summary>
/// Lexical and compiler-derived evidence for one declaration. No literal values or comment trivia are collected.
/// </summary>
internal sealed class BodyEvidence
{
    internal HashSet<string> Calls { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Behaviours { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Identifiers { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Uses resolved API identities so a local method called Replace cannot imply file replacement.
    /// </summary>
    internal void AddCall(string type, string member)
    {
        var shortName = type.Split('.').Last();
        Calls.Add(member == ".ctor" ? shortName : $"{shortName}.{member}");
        var behaviour = (type, member) switch
        {
            ("System.IO.File", "Replace") => "atomic file replacement overwrite",
            ("System.IO.File", "ReadAllText" or "ReadAllTextAsync") => "load text from disk",
            ("System.IO.File", "WriteAllText" or "WriteAllTextAsync") => "persist text to disk",
            ("System.Text.Json.JsonSerializer", "Deserialize" or "DeserializeAsync") => "parse deserialize JSON",
            ("System.Threading.SemaphoreSlim", "WaitAsync") => "asynchronous concurrency control",
            ("System.Threading.CancellationToken", "ThrowIfCancellationRequested") => "cooperative cancellation",
            ("System.Threading.Tasks.Task", "WhenAll") => "parallel concurrent asynchronous processing",
            ("System.IO.FileSystemWatcher", ".ctor") => "filesystem change monitoring",
            _ => null
        };
        if (behaviour is not null) Behaviours.Add(behaviour);
    }
}
