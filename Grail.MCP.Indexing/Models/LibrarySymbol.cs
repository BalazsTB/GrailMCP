using Microsoft.CodeAnalysis.Text;
using System.Text.Json.Serialization;

namespace Grail.MCP.Indexing.Models;

/// <summary>
/// One source symbol of the indexed library.
/// </summary>
public sealed record LibrarySymbol(
    string Id,
    string Name,
    string FullName,
    string Namespace,
    string Kind,
    string Accessibility,
    string Signature,
    string Summary,
    string Documentation,
    string SearchText,
    string? ContainingTypeId,
    bool IsStatic,
    bool IsAbstract,
    bool IsVirtual,
    bool IsOverride,
    bool IsSealed,
    string? ObsoleteMessage,
    string Project,
    string? FilePath,
    int? StartLine,
    int? EndLine,
    IReadOnlyList<string> OtherFilePaths,
    IReadOnlyList<string> BaseTypes,
    IReadOnlyList<string> Interfaces,
    bool IsExtension,
    string? ReceiverTypeKey,
    bool IsGenericReceiver)
{
    /// <summary>
    /// Immutable text shared by all declarations from the same Roslyn syntax tree.
    /// </summary>
    [JsonIgnore]
    public SourceText? Source { get; init; }

    public string DocumentationId { get; init; } = Id;
    public string Assembly { get; init; } = Project;
    public Visibility Visibility { get; init; }
    public string EffectiveAccessibility => Visibility switch
    {
        Visibility.All => "Private",
        Visibility.Internal => "Internal",
        _ => Accessibility
    };
    public bool IsTest { get; init; }
    public IReadOnlyList<string> AncestorIds { get; init; } = [];
    public string? ReceiverId { get; init; }
    public bool IsType => LibrarySymbolKinds.IsTypeKind(Kind);
}

/// <summary>
/// The values of <see cref="LibrarySymbol.Kind"/>.
/// </summary>
public static class LibrarySymbolKinds
{
    public const string Class = "Class";
    public const string Struct = "Struct";
    public const string Interface = "Interface";
    public const string Enum = "Enum";
    public const string Delegate = "Delegate";
    public const string Method = "Method";
    public const string Constructor = "Constructor";
    public const string Property = "Property";
    public const string Field = "Field";
    public const string Event = "Event";
    public const string EnumMember = "EnumMember";

    /// <summary>
    /// Recognizes supported public type kinds.
    /// </summary>
    public static bool IsTypeKind(string kind) =>
        kind is Class or Struct or Interface or Enum or Delegate;
}
