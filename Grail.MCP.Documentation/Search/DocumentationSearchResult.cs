using Grail.MCP.Documentation.Models;

namespace Grail.MCP.Documentation.Search;

/// <summary>
/// A section match with the source excerpt and strongest matching fields.
/// </summary>
public sealed record DocumentationSearchResult(DocumentationEntry Document, DocumentationSection Section,
    string Excerpt, string[] MatchedOn, int Score);

/// <summary>
/// Exact metadata filters shared by general and hardware searches.
/// </summary>
public sealed record DocumentationFilter(DocumentationKind? Kind = null, string? Project = null,
    string? Manufacturer = null, string? Model = null, string? Category = null, string? Protocol = null,
    string? Firmware = null)
{
    public bool HasHardware => Manufacturer is not null || Model is not null || Category is not null ||
        Protocol is not null || Firmware is not null;

    /// <summary>
    /// Matches explicit values only. Firmware identifiers have no implied ordering or ranges.
    /// </summary>
    internal bool Allows(GeneralMetadata metadata)
    {
        if (Kind is not null && Kind != metadata.Kind || !Includes(metadata.Projects, Project)) return false;
        return !HasHardware || metadata is HardwareMetadata hardware &&
            Matches(hardware.Manufacturer, Manufacturer) && Includes(hardware.Models, Model) &&
            Matches(hardware.Category, Category) && Includes(hardware.Protocols, Protocol) &&
            Includes(hardware.Firmware, Firmware);
    }

    /// <summary>
    /// Checks a list for a complete metadata value.
    /// </summary>
    private static bool Includes(IEnumerable<string> values, string? filter) =>
        filter is null || values.Any(value => Matches(value, filter));

    /// <summary>
    /// Compares a filter without changing meaningful punctuation or leading zeros.
    /// </summary>
    private static bool Matches(string? value, string? filter) => filter is null ||
        filter.Trim().Length > 0 && string.Equals(value, filter.Trim(), StringComparison.OrdinalIgnoreCase);
}
