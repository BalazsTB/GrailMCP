using System.Collections.Immutable;
using Grail.MCP.Documentation.Models;
using YamlDotNet.RepresentationModel;

namespace Grail.MCP.Documentation.Parsing;

/// <summary>
/// Validates field shapes and reads scalars as strings, including numeric-looking model numbers.
/// </summary>
internal sealed class MetadataValidator(YamlMappingNode map)
{
    /// <summary>
    /// Builds one of the two supported metadata records.
    /// </summary>
    internal static GeneralMetadata Validate(YamlMappingNode map)
    {
        var fields = new MetadataValidator(map);
        var title = fields.Required("title");
        GeneralMetadata metadata = fields.Required("kind") switch
        {
            "General" => new GeneralMetadata { Title = title },
            "Hardware" => new HardwareMetadata
            {
                Title = title,
                Manufacturer = fields.Required("manufacturer"),
                Models = fields.List("models") is { Length: > 0 } models ? models :
                    throw new InvalidDataException("Hardware requires at least one model."),
                Category = fields.Optional("category"),
                Firmware = fields.List("firmware"),
                Protocols = fields.List("protocols"),
                DocumentRevision = fields.Optional("documentRevision"),
                Source = fields.Optional("source")
            },
            _ => throw new InvalidDataException("Kind must be General or Hardware.")
        };
        return metadata with
        {
            Description = fields.Optional("description"),
            Aliases = fields.List("aliases"),
            Tags = fields.List("tags"),
            Projects = fields.List("projects"),
            Symbols = fields.List("symbols")
        };
    }

    /// <summary>
    /// Requires one nonblank scalar when the field is present.
    /// </summary>
    private static string Scalar(YamlNode node, string key) =>
        node is YamlScalarNode { Value: { } value } && !string.IsNullOrWhiteSpace(value)
            ? value.Trim() : throw new InvalidDataException($"Expected a nonempty string in {key}.");

    /// <summary>
    /// Gets a single optional string.
    /// </summary>
    private string? Optional(string key) =>
        map.Children.TryGetValue(new YamlScalarNode(key), out var node) ? Scalar(node, key) : null;

    /// <summary>
    /// Ensures a required string exists.
    /// </summary>
    private string Required(string key) => Optional(key) ?? throw new InvalidDataException($"Missing {key}.");

    /// <summary>
    /// Reads an optional sequence without treating a scalar as a collection of characters.
    /// </summary>
    private ImmutableArray<string> List(string key)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out var node)) return [];
        if (node is not YamlSequenceNode items) throw new InvalidDataException($"Expected a list in {key}.");
        return items.Children.Select(item => Scalar(item, key)).Distinct(StringComparer.Ordinal).ToImmutableArray();
    }
}
