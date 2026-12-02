namespace Library.MCP.DataModels;

/// <summary>One public symbol of the indexed library.</summary>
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
    bool IsGenericReceiver) : EntryDetails
{
    public bool IsType => LibrarySymbolKinds.IsTypeKind(Kind);
    public bool IsWpfType { get; init; }
    public object? EnumValue { get; init; }
    public IReadOnlyList<EnumMemberValue>? EnumMembers { get; init; }
    internal bool HasPublicSetter { get; init; }
    internal string? AttachedPropertyName { get; init; }
    internal string? ValueType { get; init; }
    internal EnumDefinition? PropertyEnum { get; init; }
    internal bool HasAttachedGetter { get; init; }
    internal string? DefaultBindingProperty { get; init; }
    internal SourceDeclaration? Declaration { get; init; }
    internal IReadOnlyList<SourceDeclaration> SourceMembers { get; init; } = [];
    internal SymbolIdentity Identity => new(Project, Id);
    internal IReadOnlyList<SymbolIdentity> BaseTypeIdentities { get; init; } = [];
}

public sealed record EnumMemberValue(string Name, object? Value);
internal sealed record EnumDefinition(string Id, string Project, IReadOnlyList<EnumMemberValue> EnumMembers);
internal readonly record struct SymbolIdentity(string Assembly, string Id);

/// <summary>The values of <see cref="LibrarySymbol.Kind"/>.</summary>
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

    public static bool IsTypeKind(string kind) =>
        kind is Class or Struct or Interface or Enum or Delegate;
}
