using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Grail.MCP.Documentation.Models;

/// <summary>
/// Project guidance and common searchable fields. Only resolved and visible links are exposed to clients.
/// </summary>
[JsonDerivedType(typeof(HardwareMetadata))]
public record GeneralMetadata
{
    public virtual DocumentationKind Kind => DocumentationKind.General;
    public required string Title { get; init; }
    public string? Description { get; init; }
    public ImmutableArray<string> Aliases { get; init; } = [];
    public ImmutableArray<string> Tags { get; init; } = [];
    public ImmutableArray<string> Projects { get; init; } = [];
    [JsonIgnore]
    public ImmutableArray<string> Symbols { get; init; } = [];
}
