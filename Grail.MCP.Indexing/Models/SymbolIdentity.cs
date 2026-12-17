using Microsoft.CodeAnalysis;

namespace Grail.MCP.Indexing.Models;

/// <summary>
/// Maps symbols in a compilation and its project references to stable, project-qualified identities.
/// The solution loader selects one project per assembly name.
/// </summary>
internal sealed class SymbolIdentity(IReadOnlyDictionary<string, string> prefixes)
{
    /// <summary>
    /// Canonicalizes extension syntax, constructed generic members and partial methods.
    /// </summary>
    internal static ISymbol Definition(ISymbol symbol)
    {
        if (symbol is IMethodSymbol method)
            symbol = method.ReducedFrom ?? method.PartialDefinitionPart ?? method;
        return symbol.OriginalDefinition;
    }

    /// <summary>
    /// Gives unsupported documentation IDs a location-based identity.
    /// </summary>
    internal static string DocumentationId(ISymbol symbol)
    {
        var location = symbol.Locations.FirstOrDefault(l => l.IsInSource);
        return symbol.GetDocumentationCommentId()
            ?? $"{symbol.Kind}:{symbol.ToDisplayString()}@{location?.SourceTree?.FilePath}#{location?.SourceSpan.Start}";
    }

    /// <summary>
    /// Resolves a symbol in the selected graph. External identities cannot collide with source declarations.
    /// </summary>
    internal string Key(ISymbol symbol)
    {
        symbol = Definition(symbol);
        var assembly = symbol.ContainingAssembly?.Name ?? "";
        var prefix = prefixes.GetValueOrDefault(assembly, $"external::{assembly}::");
        return prefix + DocumentationId(symbol);
    }

    /// <summary>
    /// Checks whether an edge can end in an indexed declaration.
    /// </summary>
    internal bool Contains(ISymbol symbol) => prefixes.ContainsKey(symbol.ContainingAssembly?.Name ?? "");

    /// <summary>
    /// Calculates the minimum discovery scope over the full containment chain.
    /// </summary>
    internal static Visibility VisibilityOf(ISymbol symbol)
    {
        var visibility = Visibility.Public;
        for (ISymbol? current = symbol; current is not null; current = current.ContainingType)
        {
            if (current is INamedTypeSymbol { IsFileLocal: true } ||
                current.DeclaredAccessibility is Accessibility.Private or Accessibility.ProtectedAndInternal)
                return Visibility.All;
            if (current.DeclaredAccessibility == Accessibility.Internal ||
                current.DeclaredAccessibility == Accessibility.Protected && current.ContainingType?.IsSealed == true)
                visibility = Visibility.Internal;
        }
        return visibility;
    }
}

/// <summary>
/// Minimum scope needed to discover a declaration.
/// </summary>
public enum Visibility { Public, Internal, All }
