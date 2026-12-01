using Library.MCP.DataModels;

namespace Library.MCP.Tools;

/// <summary>List item: { id, kind, name, namespace, signature, summary, obsolete? }.</summary>
public sealed record BriefView(
    string Id,
    string Kind,
    string Name,
    string? Namespace,
    string Signature,
    string? Summary,
    string? Obsolete);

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
    bool IsOverride);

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
    bool IsGenericReceiver);

public sealed record ErrorResult(string Error);

public static class SymbolViews
{
    public static BriefView Brief(LibrarySymbol s) =>
        new(s.Id, s.Kind, s.Name, NullIfEmpty(s.Namespace), s.Signature, NullIfEmpty(s.Summary), s.ObsoleteMessage);

    public static MemberView Member(LibrarySymbol s) =>
        new(s.Id, s.Kind, s.Name, NullIfEmpty(s.Namespace), s.Signature, NullIfEmpty(s.Summary), s.ObsoleteMessage,
            s.IsStatic, s.IsAbstract, s.IsVirtual, s.IsOverride);

    public static FullView Full(LibrarySymbol s) =>
        new(s.Id, s.Name, s.FullName, NullIfEmpty(s.Namespace), s.Kind, s.Accessibility, s.Signature,
            NullIfEmpty(s.Summary), NullIfEmpty(s.Documentation), s.ContainingTypeId,
            s.IsStatic, s.IsAbstract, s.IsVirtual, s.IsOverride, s.IsSealed,
            s.ObsoleteMessage, s.Project, s.FilePath, s.StartLine, s.EndLine,
            NullIfEmpty(s.OtherFilePaths), NullIfEmpty(s.BaseTypes), NullIfEmpty(s.Interfaces),
            s.IsExtension, s.ReceiverTypeKey, s.IsGenericReceiver);

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private static IReadOnlyList<string>? NullIfEmpty(IReadOnlyList<string> values) => values.Count == 0 ? null : values;
}
