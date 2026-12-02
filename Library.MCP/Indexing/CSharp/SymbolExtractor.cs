using Library.MCP.DataModels;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Library.MCP.Indexing;

/// <summary>Converts the public API of one compilation into <see cref="LibrarySymbol"/> records.</summary>
public static class SymbolExtractor
{
    internal static readonly SymbolDisplayFormat FullNameFormat = new(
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

    public static IReadOnlyList<LibrarySymbol> Extract(Compilation compilation, bool hasWpfItems = false)
    {
        var symbols = new List<LibrarySymbol>();
        VisitNamespace(compilation.Assembly.GlobalNamespace, compilation.AssemblyName ?? "", symbols);
        if (hasWpfItems || compilation.ReferencedAssemblyNames.Any(a => a.Name is "PresentationFramework" or "PresentationCore")
            || compilation.GetTypeByMetadataName("System.Windows.DependencyObject")?.ContainingAssembly.Name == "WindowsBase")
        {
            for (var i = 0; i < symbols.Count; i++)
                if (symbols[i].IsType)
                    symbols[i] = symbols[i] with { IsWpfType = true };
        }
        return symbols;
    }

    private static void VisitNamespace(INamespaceSymbol ns, string project, List<LibrarySymbol> symbols)
    {
        foreach (var child in ns.GetNamespaceMembers())
            VisitNamespace(child, project, symbols);

        foreach (var type in ns.GetTypeMembers())
            VisitType(type, project, symbols);
    }

    private static void VisitType(INamedTypeSymbol type, string project, List<LibrarySymbol> symbols)
    {
        if (type.DeclaredAccessibility != Accessibility.Public || type.IsImplicitlyDeclared || !IsIndexable(type))
            return;

        symbols.Add(Create(type, project));

        foreach (var member in type.GetMembers())
        {
            if (member is INamedTypeSymbol nested)
                VisitType(nested, project, symbols);
            else if (IsIncludedMember(member, type) && IsIndexable(member))
                symbols.Add(Create(member, project));
        }
    }

    private static bool IsIncludedMember(ISymbol member, INamedTypeSymbol type)
    {
        if (member.IsImplicitlyDeclared)
            return false;

        var visible = member.DeclaredAccessibility switch
        {
            Accessibility.Public => true,
            Accessibility.Protected or Accessibility.ProtectedOrInternal => !type.IsSealed,
            _ => false,
        };

        return visible && member switch
        {
            IMethodSymbol method => method.MethodKind is MethodKind.Ordinary or MethodKind.Constructor,
            IPropertySymbol or IFieldSymbol or IEventSymbol => true,
            _ => false,
        };
    }

    private static bool IsIndexable(ISymbol symbol) =>
        !symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute")
        && SourceReferences(symbol).Any();

    private static IEnumerable<SyntaxReference> SourceReferences(ISymbol symbol) =>
        symbol.DeclaringSyntaxReferences.Where(r => !IsGeneratedPath(r.SyntaxTree.FilePath));

    internal static bool IsGeneratedPath(string path) =>
        path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase);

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

        var enumField = symbol as IFieldSymbol;
        var enumValue = enumField is { ContainingType.TypeKind: TypeKind.Enum, HasConstantValue: true }
            ? enumField.ConstantValue : null;
        var signature = symbol.ToDisplayString(SignatureFormat);
        if (enumValue is not null)
            signature = signature.Split(" = ", 2)[0] + " = " + Convert.ToString(enumValue, System.Globalization.CultureInfo.InvariantCulture);
        var bases = BaseTypesOf(type).ToArray();
        var attachedSetter = method is { IsStatic: true, ReturnsVoid: true, DeclaredAccessibility: Accessibility.Public,
            Parameters.Length: 2 } && name.StartsWith("Set", StringComparison.Ordinal) && name.Length > 3;
        var valueType = (symbol as IPropertySymbol)?.Type ?? (attachedSetter ? method!.Parameters[1].Type : null);
        var underlying = valueType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0] : valueType;
        var enumType = underlying as INamedTypeSymbol;
        return new LibrarySymbol(
            Id: symbol.GetDocumentationCommentId() ?? symbol.ToDisplayString(),
            Name: name,
            FullName: fullName,
            Namespace: symbol.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : "",
            Kind: GetKind(symbol),
            Accessibility: symbol.DeclaredAccessibility == Accessibility.ProtectedOrInternal
                ? "ProtectedInternal"
                : symbol.DeclaredAccessibility.ToString(),
            Signature: signature,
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
            BaseTypes: bases.Select(t => t.ToDisplayString(FullNameFormat)).ToArray(),
            Interfaces: type is null
                ? []
                : type.AllInterfaces.Select(i => i.OriginalDefinition.ToDisplayString(FullNameFormat)).Distinct().ToArray(),
            IsExtension: receiver is not null,
            ReceiverTypeKey: receiverKey,
            IsGenericReceiver: receiver is not null && receiverKey is null)
        {
            BaseTypeIdentities = bases.Select(t => Identity(t)).OfType<SymbolIdentity>().ToArray(),
            Declaration = SourceDeclarationOf(symbol, project),
            SourceMembers = type is null ? [] : type.GetMembers().Where(m => !m.IsImplicitlyDeclared
                && m is not IMethodSymbol { AssociatedSymbol: not null } && IsIndexable(m))
                .Select(m => SourceDeclarationOf(m, project)).Where(d => d.Parts.Count > 0).ToArray(),
            HasPublicSetter = symbol is IPropertySymbol { IsStatic: false, IsIndexer: false, SetMethod.DeclaredAccessibility: Accessibility.Public },
            AttachedPropertyName = attachedSetter ? name[3..] : null,
            HasAttachedGetter = attachedSetter && method!.ContainingType.GetMembers("Get" + name[3..]).OfType<IMethodSymbol>()
                .Any(g => g is { IsStatic: true, DeclaredAccessibility: Accessibility.Public, Parameters.Length: 1 }
                    && SymbolEqualityComparer.Default.Equals(g.Parameters[0].Type, method.Parameters[0].Type)
                    && SymbolEqualityComparer.Default.Equals(g.ReturnType, valueType)),
            ValueType = valueType?.ToDisplayString(FullNameFormat.WithGenericsOptions(SymbolDisplayGenericsOptions.IncludeTypeParameters)),
            PropertyEnum = enumType?.TypeKind == TypeKind.Enum && Identity(enumType) is { } enumId
                ? new(enumId.Id, enumId.Assembly, EnumValues(enumType)) : null,
            DefaultBindingProperty = type?.GetAttributes().FirstOrDefault(a =>
                a.AttributeClass?.ToDisplayString() == "System.ComponentModel.DefaultBindingPropertyAttribute")
                ?.ConstructorArguments.FirstOrDefault().Value as string,
            EnumValue = enumValue,
            EnumMembers = type?.TypeKind == TypeKind.Enum ? EnumValues(type) : null,
        };
    }

    private static EnumMemberValue[] EnumValues(INamedTypeSymbol type) => type.GetMembers().OfType<IFieldSymbol>()
        .Where(f => !f.IsImplicitlyDeclared && f.HasConstantValue)
        .OrderBy(f => f.Locations.FirstOrDefault(l => l.IsInSource)?.SourceSpan.Start)
        .Select(f => new EnumMemberValue(f.Name, f.ConstantValue)).ToArray();

    internal static SyntaxNode DeclarationNode(SyntaxNode node) =>
        node is VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax field } ? field : node;

    private static SourceDeclaration SourceDeclarationOf(ISymbol symbol, string project)
    {
        var references = SourceReferences(symbol);
        if (symbol is IMethodSymbol { PartialImplementationPart: { } implementation })
            references = references.Concat(SourceReferences(implementation));
        var parts = references.Select(r =>
        {
            var node = DeclarationNode(r.GetSyntax());
            var text = node.SyntaxTree.GetText();
            var first = node.GetLeadingTrivia().FirstOrDefault(t => t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
                || t.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia));
            var start = first.RawKind == 0 ? node.SpanStart : first.FullSpan.Start;
            var line = text.Lines.GetLineFromPosition(start);
            if (text.ToString(TextSpan.FromBounds(line.Start, start)).All(char.IsWhiteSpace)) start = line.Start;
            return new DeclarationPart(r.SyntaxTree.FilePath, text, start, node.Span.End);
        }).DistinctBy(p => (p.FilePath, p.Start)).OrderBy(p => p.FilePath, StringComparer.Ordinal).ThenBy(p => p.Start).ToArray();
        return new(symbol.GetDocumentationCommentId() ?? symbol.ToDisplayString(), symbol.Name,
            symbol.DeclaredAccessibility.ToString(), symbol.ContainingType?.ToDisplayString(FullNameFormat) ?? "",
            symbol.ToDisplayString(SignatureFormat), project, parts);
    }

    internal static (int Start, int End) GetLines(SyntaxNode node)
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

    internal static SymbolIdentity? Identity(ISymbol? symbol)
    {
        symbol = symbol?.OriginalDefinition;
        return symbol?.ContainingAssembly is { } assembly && symbol.GetDocumentationCommentId() is { } id
            ? new(assembly.Name, id) : null;
    }

    private static IEnumerable<INamedTypeSymbol> BaseTypesOf(INamedTypeSymbol? type)
    {
        for (var current = type?.BaseType; current is not null; current = current.BaseType)
            yield return current.OriginalDefinition;
    }

    private static string? GetTypeKey(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => null,
        IArrayTypeSymbol array => GetTypeKey(array.ElementType),
        _ => type.OriginalDefinition.ToDisplayString(FullNameFormat),
    };
}
