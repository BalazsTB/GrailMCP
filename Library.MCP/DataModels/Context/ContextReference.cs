namespace Library.MCP.DataModels;

/// <summary>A note an agent can open from a code lookup.</summary>
public sealed record ContextReference(string Id, string Title, string Description);
