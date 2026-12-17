using System.Collections.Immutable;

namespace Grail.MCP.Documentation.Models;

/// <summary>
/// A manufacturer's manual. Firmware, revision and identifiers retain their exact spelling.
/// </summary>
public sealed record HardwareMetadata : GeneralMetadata
{
    public override DocumentationKind Kind => DocumentationKind.Hardware;
    public required string Manufacturer { get; init; }
    public required ImmutableArray<string> Models { get; init; }
    public string? Category { get; init; }
    public ImmutableArray<string> Protocols { get; init; } = [];
    public ImmutableArray<string> Firmware { get; init; } = [];
    public string? DocumentRevision { get; init; }
    public string? Source { get; init; }
}
