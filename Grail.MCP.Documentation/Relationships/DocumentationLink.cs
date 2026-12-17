namespace Grail.MCP.Documentation.Relationships;

/// <summary>
/// A resolved link between an indexed document and a project-qualified C# declaration.
/// </summary>
public sealed record DocumentationLink(string DocumentId, string SymbolId);
