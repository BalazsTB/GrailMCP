namespace Grail.MCP.Documentation.Models;

/// <summary>
/// A heading with its breadcrumb and the range of Markdown belonging directly to it.
/// </summary>
public sealed record DocumentationSection(string Id, string Heading, string Breadcrumb, int Start, int Length);
