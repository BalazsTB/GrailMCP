using Library.MCP.DataModels;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Library.MCP.Indexing;

// Resolve the receiver in each configured compilation so overload reduction uses its own references.
internal sealed class ExternalReceivers(IReadOnlyList<LoadedProject> projects)
{
    private readonly Compilation[] _compilations = projects.Select(p => p.Compilation).OfType<Compilation>().ToArray();
    internal bool HasCompilations => _compilations.Length > 0;

    internal sealed record Resolution(string? TypeName, string[] Candidates, Dictionary<string, ITypeSymbol> ByProject);

    internal Resolution Resolve(string input)
    {
        var name = input.Trim().Replace("global::", "").Replace('+', '.');
        int? arity = null;
        var marker = name.LastIndexOf('`');
        if (marker > 0 && int.TryParse(name[(marker + 1)..], out var metadataArity))
        {
            arity = metadataArity;
            name = name[..marker];
        }
        var syntax = SyntaxFactory.ParseTypeName(name);
        var matches = new Dictionary<(string Assembly, string Name), Dictionary<string, ITypeSymbol>>();
        foreach (var compilation in _compilations)
        foreach (var receiver in ResolveType(compilation, syntax, arity))
        {
            var identity = (receiver.ContainingAssembly?.Name ?? "", receiver.ToDisplayString());
            if (!matches.TryGetValue(identity, out var byProject)) matches.Add(identity, byProject = []);
            byProject[compilation.AssemblyName!] = receiver;
        }
        if (matches.Count == 1)
        {
            var pair = matches.Single();
            return new(pair.Key.Name, [], pair.Value);
        }
        return new(null, matches.Keys.Select(k => k.Name).Distinct().Order(StringComparer.Ordinal).ToArray(), []);
    }

    private static IEnumerable<ITypeSymbol> ResolveType(Compilation compilation, TypeSyntax syntax, int? arity = null)
    {
        if (syntax is ArrayTypeSyntax array)
        {
            foreach (var element in ResolveType(compilation, array.ElementType))
                yield return array.RankSpecifiers.Reverse().Aggregate(element, (type, rank) => compilation.CreateArrayTypeSymbol(type, rank.Rank));
            yield break;
        }
        if (syntax is NullableTypeSyntax nullable)
        {
            foreach (var element in ResolveType(compilation, nullable.ElementType))
                yield return element.IsValueType ? compilation.GetSpecialType(SpecialType.System_Nullable_T).Construct(element)
                    : element.WithNullableAnnotation(NullableAnnotation.Annotated);
            yield break;
        }
        if (syntax is PredefinedTypeSyntax keyword)
        {
            if (compilation.GetTypeByMetadataName(TypeNames.Normalize(keyword.ToString())) is { } primitive)
                yield return primitive;
            yield break;
        }
        var qualifier = (syntax as QualifiedNameSyntax)?.Left;
        var leaf = (syntax as QualifiedNameSyntax)?.Right ?? syntax as SimpleNameSyntax;
        if (leaf is null) yield break;
        var identifier = leaf.Identifier.ValueText;
        var generic = leaf as GenericNameSyntax;
        arity ??= generic?.Arity;
        IEnumerable<INamedTypeSymbol> definitions;
        if (qualifier is null)
            definitions = Namespaces(compilation.GlobalNamespace).SelectMany(ns => ns.GetTypeMembers(identifier));
        else
        {
            var metadata = qualifier + "." + identifier + (arity > 0 ? "`" + arity : "");
            var direct = compilation.GetTypesByMetadataName(metadata);
            definitions = direct.IsEmpty ? ResolveType(compilation, qualifier).OfType<INamedTypeSymbol>()
                .SelectMany(owner => owner.GetTypeMembers(identifier)) : direct;
        }
        foreach (var type in definitions.Where(t => t.DeclaredAccessibility == Accessibility.Public && (arity is null || t.Arity == arity)))
        {
            if (generic is null)
            {
                yield return type;
                continue;
            }
            var args = new List<ITypeSymbol>();
            foreach (var arg in generic.TypeArgumentList.Arguments)
            {
                if (arg is OmittedTypeArgumentSyntax || arg.ToString() == type.TypeParameters[args.Count].Name)
                    args.Add(type.TypeParameters[args.Count]);
                else if (ResolveType(compilation, arg).Distinct<ITypeSymbol>(SymbolEqualityComparer.Default).Take(2).ToArray() is [var resolved])
                    args.Add(resolved);
                else break;
            }
            if (args.Count == type.Arity) yield return type.Construct(args.ToArray());
        }
    }

    private static IEnumerable<INamespaceSymbol> Namespaces(INamespaceSymbol root)
    {
        yield return root;
        foreach (var child in root.GetNamespaceMembers())
        foreach (var ns in Namespaces(child)) yield return ns;
    }

    internal bool Applies(LibrarySymbol extension, Resolution resolution)
    {
        if (!resolution.ByProject.TryGetValue(extension.Project, out var receiver)) return false;
        var project = _compilations.First(c => c.AssemblyName == extension.Project);
        var method = DocumentationCommentId.GetFirstSymbolForDeclarationId(extension.Id, project) as IMethodSymbol;
        return method?.ReduceExtensionMethod(CloseOpenParameters(project, receiver)) is not null;
    }

    // Roslyn will not reduce against a type's own unbound parameters, such as IEnumerable<T>.
    // Error-type stand-ins let inference treat each parameter as "some T" while concrete arguments still fail.
    private static ITypeSymbol CloseOpenParameters(Compilation compilation, ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol parameter => compilation.CreateErrorTypeSymbol(null, parameter.Name, 0),
        IArrayTypeSymbol array => compilation.CreateArrayTypeSymbol(CloseOpenParameters(compilation, array.ElementType), array.Rank),
        INamedTypeSymbol { IsGenericType: true } named when named.TypeArguments.Any(ContainsTypeParameter) =>
            named.OriginalDefinition.Construct(named.TypeArguments.Select(a => CloseOpenParameters(compilation, a)).ToArray()),
        _ => type,
    };

    private static bool ContainsTypeParameter(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => true,
        IArrayTypeSymbol array => ContainsTypeParameter(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.Any(ContainsTypeParameter),
        _ => false,
    };
}
