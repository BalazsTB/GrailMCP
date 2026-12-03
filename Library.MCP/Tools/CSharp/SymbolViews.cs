using Library.MCP.DataModels;
using Library.MCP.Indexing;

namespace Library.MCP.Tools;

/// <summary>List item: { id, kind, name, namespace, signature, summary, obsolete? }.</summary>
public sealed record BriefView(
    string Id,
    string Kind,
    string Name,
    string? Namespace,
    string Signature,
    string? Summary,
    string? Obsolete)
{
    public object? MatchedMember { get; init; }
}

/// <summary>Brief item plus modifiers, used by get_type_members.</summary>
public sealed record MemberView(
    string Id,
    string Kind,
    string Name,
    string? Namespace,
    string Signature,
    string? Summary,
    string? Obsolete,
    bool IsStatic,
    bool IsAbstract,
    bool IsVirtual,
    bool IsOverride,
    object? Value);

/// <summary>All <see cref="LibrarySymbol"/> fields except SearchText. Empty values are null so that JSON omits them.</summary>
public sealed record FullView(
    string Id,
    string Name,
    string FullName,
    string? Namespace,
    string Kind,
    string Accessibility,
    string Signature,
    string? Summary,
    string? Documentation,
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
    IReadOnlyList<string>? OtherFilePaths,
    IReadOnlyList<string>? BaseTypes,
    IReadOnlyList<string>? Interfaces,
    bool IsExtension,
    string? ReceiverTypeKey,
    bool IsGenericReceiver)
{
    public string? ClrNamespace { get; init; }
    public string? AssemblyName { get; init; }
    public string? Xmlns { get; init; }
    public object? DependencyProperty { get; init; }
    public IReadOnlyList<ContextReference>? Context { get; init; }
    public object? Value { get; init; }
    public IReadOnlyList<EnumMemberValue>? EnumMembers { get; init; }
}

public static class SymbolViews
{
    public static BriefView Brief(LibrarySymbol s) =>
        new(s.Id, s.Kind, s.Name, NullIfEmpty(s.Namespace), s.Signature, NullIfEmpty(s.Summary), s.ObsoleteMessage);

    public static MemberView Member(LibrarySymbol s) =>
        new(s.Id, s.Kind, s.Name, NullIfEmpty(s.Namespace), s.Signature, NullIfEmpty(s.Summary), s.ObsoleteMessage,
            s.IsStatic, s.IsAbstract, s.IsVirtual, s.IsOverride, s.EnumValue);

    internal static string? Xmlns(LibrarySymbol? type) => type is { IsWpfType: true }
        ? $"xmlns:cc=\"clr-namespace:{System.Security.SecurityElement.Escape(type.Namespace)};assembly={System.Security.SecurityElement.Escape(type.Project)}\"" : null;

    public static FullView Full(LibrarySymbol s) =>
        new(s.Id, s.Name, s.FullName, NullIfEmpty(s.Namespace), s.Kind, s.Accessibility, s.Signature,
            NullIfEmpty(s.Summary), NullIfEmpty(s.Documentation), s.ContainingTypeId,
            s.IsStatic, s.IsAbstract, s.IsVirtual, s.IsOverride, s.IsSealed,
            s.ObsoleteMessage, s.Project, s.FilePath, s.StartLine, s.EndLine,
            NullIfEmpty(s.OtherFilePaths), NullIfEmpty(s.BaseTypes), NullIfEmpty(s.Interfaces),
            s.IsExtension, s.ReceiverTypeKey, s.IsGenericReceiver)
        {
            ClrNamespace = s.IsWpfType ? s.Namespace : null,
            AssemblyName = s.IsWpfType ? s.Project : null,
            Xmlns = Xmlns(s),
            Value = s.EnumValue,
            EnumMembers = s.EnumMembers,
        };

    internal static object Compact(LibrarySymbol s, LibraryIndex index, DependencyPropertyDetails? property) => new
    {
        s.Id, s.Name, s.FullName, @namespace = NullIfEmpty(s.Namespace), s.Kind, s.Signature, summary = NullIfEmpty(s.Summary), s.Accessibility,
        s.ContainingTypeId, s.Project, filePath = s.FilePath is null ? null : index.RelativePath(s.Project, s.FilePath),
        s.StartLine, s.EndLine, obsolete = s.ObsoleteMessage, value = s.EnumValue, s.EnumMembers,
        isStatic = Flag(s.IsStatic), isAbstract = Flag(s.IsAbstract), isVirtual = Flag(s.IsVirtual),
        isOverride = Flag(s.IsOverride), isSealed = Flag(s.IsSealed), isExtension = Flag(s.IsExtension),
        s.ReceiverTypeKey, isGenericReceiver = Flag(s.IsGenericReceiver),
        clrNamespace = s.IsWpfType ? s.Namespace : null, assemblyName = s.IsWpfType ? s.Project : null,
        xmlns = Xmlns(s), dependencyProperty = index.RelativeEvidence(property, s.Project),
        context = index.ContextLinks.For(s),
    };

    private static bool? Flag(bool value) => value ? true : null;

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private static IReadOnlyList<string>? NullIfEmpty(IReadOnlyList<string> values) => values.Count == 0 ? null : values;
}
