using Grail.MCP.Documentation.Models;
using Grail.MCP.Indexing.Models;
using Grail.MCP.Indexing.CSharp;
using Grail.MCP.Indexing.Search;

namespace Grail.MCP.Tools.CSharp;

/// <summary>
/// List item: { id, kind, name, namespace, signature, summary, obsolete? }.
/// </summary>
public sealed record BriefView(
    string Id,
    string Kind,
    string Name,
    string? Namespace,
    string Signature,
    string? Summary,
    string? Obsolete,
    string Project, string Assembly, string DocumentationId, string QualifiedName, string Accessibility,
    string EffectiveAccessibility, bool IsTest, string[]? MatchedOn = null, string[]? Evidence = null, bool? Suggestion = null);

/// <summary>
/// Brief item plus modifiers, used by get_type_members.
/// </summary>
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
    string Project, string DocumentationId, string Accessibility, string EffectiveAccessibility,
    bool IsTest, string[]? Contracts);

/// <summary>
/// All <see cref="LibrarySymbol"/> fields except SearchText. Empty values are null so that JSON omits them.
/// </summary>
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
    bool IsGenericReceiver,
    string Assembly, string DocumentationId, string EffectiveAccessibility, bool IsTest, object? Relationships)
{
    public DocumentationSummary[]? DocumentationLinks { get; init; }
}

/// <summary>
/// A visible note linked directly to a declaration or to its containing type.
/// </summary>
public sealed record DocumentationSummary(string Id, DocumentationKind Kind, string Title);

/// <summary>
/// Describes an unsuccessful source read.
/// </summary>
public sealed record ErrorResult(string Error);

/// <summary>
/// Projects indexed declarations without exposing stored source text.
/// </summary>
public static class SymbolViews
{
    /// <summary>
    /// Builds a compact, individually selectable declaration.
    /// </summary>
    public static BriefView Brief(LibrarySymbol s) =>
        new(s.Id, s.Kind, s.Name, NullIfEmpty(s.Namespace), s.Signature, NullIfEmpty(s.Summary), s.ObsoleteMessage,
            s.Project, s.Assembly, s.DocumentationId, s.FullName, s.Accessibility, s.EffectiveAccessibility, s.IsTest);

    /// <summary>
    /// Exposes the evidence used in ranking only when requested.
    /// </summary>
    public static BriefView Hit(SearchHit hit, bool explain) => Brief(hit.Symbol) with
    {
        MatchedOn = explain ? hit.MatchedOn : null,
        Evidence = explain ? hit.Evidence : null,
        Suggestion = hit.Suggestion ? true : null
    };

    /// <summary>
    /// Includes verified contract and override links.
    /// </summary>
    public static MemberView Member(LibrarySymbol s, LibraryIndex index) =>
        new(s.Id, s.Kind, s.Name, NullIfEmpty(s.Namespace), s.Signature, NullIfEmpty(s.Summary), s.ObsoleteMessage,
            s.IsStatic, s.IsAbstract, s.IsVirtual, s.IsOverride, s.Project, s.DocumentationId, s.Accessibility,
            s.EffectiveAccessibility, s.IsTest, index.Contracts(s.Id).ToArray() is { Length: > 0 } ids ? ids : null);

    /// <summary>
    /// Projects full metadata with an optional relationship summary.
    /// </summary>
    public static FullView Full(LibrarySymbol s, object? relationships = null) =>
        new(s.Id, s.Name, s.FullName, NullIfEmpty(s.Namespace), s.Kind, s.Accessibility, s.Signature,
            NullIfEmpty(s.Summary), NullIfEmpty(s.Documentation), s.ContainingTypeId,
            s.IsStatic, s.IsAbstract, s.IsVirtual, s.IsOverride, s.IsSealed,
            s.ObsoleteMessage, s.Project, s.FilePath, s.StartLine, s.EndLine,
            NullIfEmpty(s.OtherFilePaths), NullIfEmpty(s.BaseTypes), NullIfEmpty(s.Interfaces),
            s.IsExtension, s.ReceiverTypeKey, s.IsGenericReceiver,
            s.Assembly, s.DocumentationId, s.EffectiveAccessibility, s.IsTest, relationships);

    /// <summary>
    /// Omits blank text from compact views.
    /// </summary>
    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    /// <summary>
    /// Omits empty arrays from compact views.
    /// </summary>
    private static IReadOnlyList<string>? NullIfEmpty(IReadOnlyList<string> values) => values.Count == 0 ? null : values;
}
