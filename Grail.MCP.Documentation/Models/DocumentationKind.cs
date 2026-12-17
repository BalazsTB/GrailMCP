using System.Text.Json.Serialization;

namespace Grail.MCP.Documentation.Models;

/// <summary>
/// The two explicit Markdown front matter schemas.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<DocumentationKind>))]
public enum DocumentationKind { General, Hardware }
