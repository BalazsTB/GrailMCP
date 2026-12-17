using Grail.MCP.Indexing.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Grail.MCP.Indexing.CSharp;

/// <summary>
/// Converts the declarations of one compilation into <see cref="LibrarySymbol"/> records.
/// </summary>
public static class SymbolExtractor
{
    private static readonly SymbolDisplayFormat FullNameFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.None);

    private static readonly SymbolDisplayFormat SignatureFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters
            | SymbolDisplayGenericsOptions.IncludeTypeConstraints
            | SymbolDisplayGenericsOptions.IncludeVariance,
        memberOptions: SymbolDisplayMemberOptions.IncludeAccessibility
            | SymbolDisplayMemberOptions.IncludeModifiers
            | SymbolDisplayMemberOptions.IncludeType
            | SymbolDisplayMemberOptions.IncludeParameters
            | SymbolDisplayMemberOptions.IncludeContainingType
            | SymbolDisplayMemberOptions.IncludeConstantValue
            | SymbolDisplayMemberOptions.IncludeRef,
        kindOptions: SymbolDisplayKindOptions.IncludeTypeKeyword,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType
            | SymbolDisplayParameterOptions.IncludeName
            | SymbolDisplayParameterOptions.IncludeDefaultValue
            | SymbolDisplayParameterOptions.IncludeParamsRefOut
            | SymbolDisplayParameterOptions.IncludeExtensionThis,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    /// <summary>
    /// Extracts declarations and their original immutable source text from one compilation.
    /// </summary>
    public static IReadOnlyList<LibrarySymbol> Extract(Compilation compilation) =>
        Extract(compilation, null, compilation.AssemblyName ?? "", false, null, CancellationToken.None);

    /// <summary>
    /// Traverses all supported source declarations once and supplies Roslyn symbols to the relationship collector.
    /// </summary>
    internal static IReadOnlyList<LibrarySymbol> Extract(Compilation compilation, SymbolIdentity? identity,
        string project, bool isTest, Action<ISymbol, LibrarySymbol>? collect, CancellationToken token)
    {
        var symbols = new List<LibrarySymbol>();
        Visit(compilation.Assembly.GlobalNamespace);
        return symbols;

        void Visit(INamespaceOrTypeSymbol container)
        {
            token.ThrowIfCancellationRequested();
            foreach (var member in container.GetMembers())
            {
                if (member is INamespaceSymbol child)
                {
                    Visit(child);
                    continue;
                }
                if (member.IsImplicitlyDeclared || !Supported(member) || !IsIndexable(member)) continue;
                var visibility = SymbolIdentity.VisibilityOf(member);
                if (identity is null && (visibility != Visibility.Public ||
                    member.DeclaredAccessibility == Accessibility.ProtectedOrInternal && member.ContainingType?.IsSealed == true))
                    continue;
                var declaration = Create(member, project);
                if (identity is not null)
                {
                    declaration = declaration with
                    {
                        Id = identity.Key(member),
                        Assembly = compilation.AssemblyName ?? "",
                        Visibility = visibility,
                        IsTest = isTest,
                        AncestorIds = member is INamedTypeSymbol type ? Ancestors(type).Select(identity.Key).ToArray() : [],
                        ContainingTypeId = member.ContainingType is null ? null : identity.Key(member.ContainingType),
                        ReceiverId = member is IMethodSymbol { IsExtensionMethod: true } ext &&
                            ext.Parameters[0].Type is INamedTypeSymbol receiver && identity.Contains(receiver)
                            ? identity.Key(receiver) : null
                    };
                }
                symbols.Add(declaration);
                collect?.Invoke(member, declaration);
                if (member is INamedTypeSymbol nested) Visit(nested);
            }
        }
    }

    /// <summary>
    /// Preserves Roslyn identities for inheritance navigation across duplicate type names.
    /// </summary>
    internal static IEnumerable<INamedTypeSymbol> Ancestors(INamedTypeSymbol type)
    {
        for (var parent = type.BaseType; parent is not null; parent = parent.BaseType)
            yield return parent;
        foreach (var contract in type.AllInterfaces) yield return contract;
    }

    /// <summary>
    /// Selects declaration kinds with a source representation.
    /// </summary>
    private static bool Supported(ISymbol member) => member switch
    {
        IMethodSymbol method => method.MethodKind is MethodKind.Ordinary or MethodKind.Constructor
            or MethodKind.ExplicitInterfaceImplementation,
        INamedTypeSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol => true,
        _ => false
    };

    /// <summary>
    /// Filters generated declarations and symbols without syntax.
    /// </summary>
    private static bool IsIndexable(ISymbol symbol) =>
        !symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute")
        && SourceReferences(symbol).Any();

    /// <summary>
    /// Selects syntax references outside generated files.
    /// </summary>
    private static IEnumerable<SyntaxReference> SourceReferences(ISymbol symbol) =>
        symbol.DeclaringSyntaxReferences.Where(r => !IsGeneratedPath(r.SyntaxTree.FilePath));

    /// <summary>
    /// Recognizes generated C# suffixes.
    /// </summary>
    internal static bool IsGeneratedPath(string path) =>
        path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Captures the symbol and text from the same declaration tree.
    /// </summary>
    private static LibrarySymbol Create(ISymbol symbol, string project)
    {
        var references = SourceReferences(symbol).ToList();
        var node = DeclarationNode(references[0].GetSyntax());
        var (startLine, endLine) = GetLines(node);
        var filePath = node.SyntaxTree.FilePath;
        var otherFiles = references.Skip(1)
            .Select(r => r.SyntaxTree.FilePath)
            .Where(p => !string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var xml = symbol.GetDocumentationCommentXml() ?? "";
        var type = symbol as INamedTypeSymbol;
        var method = symbol as IMethodSymbol;
        var receiver = method is { IsExtensionMethod: true } ? method.Parameters[0].Type : null;
        var receiverKey = receiver is null ? null : GetTypeKey(receiver);
        var name = method?.MethodKind == MethodKind.Constructor ? symbol.ContainingType.Name : symbol.Name;
        var fullName = type is not null
            ? type.ToDisplayString(FullNameFormat)
            : symbol.ContainingType.ToDisplayString(FullNameFormat) + "." + name;

        return new LibrarySymbol(
            Id: SymbolIdentity.DocumentationId(symbol),
            Name: name,
            FullName: fullName,
            Namespace: symbol.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : "",
            Kind: GetKind(symbol),
            Accessibility: symbol.DeclaredAccessibility == Accessibility.ProtectedOrInternal
                ? "ProtectedInternal"
                : symbol.DeclaredAccessibility.ToString(),
            Signature: symbol.ToDisplayString(SignatureFormat),
            Summary: DocumentationText.GetSummary(xml),
            Documentation: xml,
            SearchText: DocumentationText.GetSearchText(xml),
            ContainingTypeId: symbol.ContainingType?.GetDocumentationCommentId(),
            IsStatic: symbol.IsStatic,
            IsAbstract: symbol.IsAbstract,
            IsVirtual: symbol.IsVirtual,
            IsOverride: symbol.IsOverride,
            IsSealed: symbol.IsSealed,
            ObsoleteMessage: GetObsoleteMessage(symbol),
            Project: project,
            FilePath: filePath,
            StartLine: startLine,
            EndLine: endLine,
            OtherFilePaths: otherFiles,
            BaseTypes: type is null ? [] : GetBaseTypes(type),
            Interfaces: type is null
                ? []
                : type.AllInterfaces.Select(i => i.OriginalDefinition.ToDisplayString(FullNameFormat)).Distinct().ToArray(),
            IsExtension: receiver is not null,
            ReceiverTypeKey: receiverKey,
            IsGenericReceiver: receiver is not null && receiverKey is null)
        {
            Source = node.SyntaxTree.GetText()
        };
    }

    /// <summary>
    /// Expands individual field variables to their declaring statement.
    /// </summary>
    private static SyntaxNode DeclarationNode(SyntaxNode node) =>
        node is VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax field } ? field : node;

    private static (int Start, int End) GetLines(SyntaxNode node)
    {
        var start = node.SpanStart;
        var docComment = node.GetLeadingTrivia().FirstOrDefault(t =>
            t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
            || t.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia));
        if (docComment.RawKind != 0)
            start = docComment.SpanStart;

        var lines = node.SyntaxTree.GetLineSpan(TextSpan.FromBounds(start, node.Span.End));
        return (lines.StartLinePosition.Line + 1, lines.EndLinePosition.Line + 1);
    }

    /// <summary>
    /// Maps Roslyn symbols to the public kind names.
    /// </summary>
    private static string GetKind(ISymbol symbol) => symbol switch
    {
        INamedTypeSymbol { TypeKind: TypeKind.Struct } => LibrarySymbolKinds.Struct,
        INamedTypeSymbol { TypeKind: TypeKind.Interface } => LibrarySymbolKinds.Interface,
        INamedTypeSymbol { TypeKind: TypeKind.Enum } => LibrarySymbolKinds.Enum,
        INamedTypeSymbol { TypeKind: TypeKind.Delegate } => LibrarySymbolKinds.Delegate,
        INamedTypeSymbol => LibrarySymbolKinds.Class,
        IMethodSymbol { MethodKind: MethodKind.Constructor } => LibrarySymbolKinds.Constructor,
        IMethodSymbol => LibrarySymbolKinds.Method,
        IPropertySymbol => LibrarySymbolKinds.Property,
        IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } => LibrarySymbolKinds.EnumMember,
        IFieldSymbol => LibrarySymbolKinds.Field,
        IEventSymbol => LibrarySymbolKinds.Event,
        _ => symbol.Kind.ToString(),
    };

    /// <summary>
    /// Reads the optional obsolete attribute message.
    /// </summary>
    private static string? GetObsoleteMessage(ISymbol symbol)
    {
        var attribute = symbol.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute");
        if (attribute is null)
            return null;

        return attribute.ConstructorArguments.Length > 0
            ? attribute.ConstructorArguments[0].Value as string ?? ""
            : "";
    }

    /// <summary>
    /// Collects the base type chain in nearest-first order.
    /// </summary>
    private static string[] GetBaseTypes(INamedTypeSymbol type)
    {
        var result = new List<string>();
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            result.Add(current.OriginalDefinition.ToDisplayString(FullNameFormat));
        return result.ToArray();
    }

    /// <summary>
    /// Derives an extension receiver lookup key.
    /// </summary>
    private static string? GetTypeKey(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => null,
        IArrayTypeSymbol array => GetTypeKey(array.ElementType),
        _ => type.OriginalDefinition.ToDisplayString(FullNameFormat),
    };
}
