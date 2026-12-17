using Grail.MCP.Indexing.CSharp;
using Grail.MCP.Indexing.Models;
using Grail.MCP.Indexing.Search;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Grail.MCP.Indexing.Relationships;

/// <summary>
/// Reusable project contributions. Roslyn operations and semantic models are released after extraction.
/// </summary>
internal sealed record ProjectAnalysis(IReadOnlyList<LibrarySymbol> Symbols, List<ReferenceSite> Sites,
    Dictionary<string, BodyEvidence> Evidence, int Unresolved);

/// <summary>
/// Binds C# declarations and references inside a single compilation, including non-public callers.
/// </summary>
internal sealed class RelationshipExtractor(SymbolIdentity identity, string project, bool isTest, CancellationToken token)
{
    private readonly Dictionary<ISymbol, LibrarySymbol> _owners = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<string, BodyEvidence> _evidence = [];
    private readonly List<ReferenceSite> _sites = [];
    private int _unresolved;

    /// <summary>
    /// Collects declarations before binding usages so declaration order cannot hide earlier callers.
    /// </summary>
    internal ProjectAnalysis Extract(Compilation compilation)
    {
        var symbols = SymbolExtractor.Extract(compilation, identity, project, isTest, Register, token).ToList();
        foreach (var tree in compilation.SyntaxTrees)
        {
            token.ThrowIfCancellationRequested();
            if (SymbolExtractor.IsGeneratedPath(tree.FilePath)) continue;
            var root = tree.GetRoot(token);
            var model = compilation.GetSemanticModel(tree);
            if (root is CompilationUnitSyntax unit && unit.Members.OfType<GlobalStatementSyntax>().FirstOrDefault() is { } first)
            {
                var entry = compilation.GetEntryPoint(token);
                if (entry is not null)
                {
                    var id = identity.Key(entry);
                    var top = new LibrarySymbol(id, "Main", "Program.Main", "", "Method", "Internal",
                        "top-level statements", "", "", "", null, true, false, false, false, false, null,
                        project, tree.FilePath, first.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                        unit.Members.OfType<GlobalStatementSyntax>().Last().GetLocation().GetLineSpan().EndLinePosition.Line + 1,
                        [], [], [], false, null, false)
                    {
                        Assembly = compilation.AssemblyName!, Visibility = Visibility.Internal, IsTest = isTest,
                        DocumentationId = SymbolIdentity.DocumentationId(entry), Source = tree.GetText(token)
                    };
                    symbols.Add(top);
                    _owners[entry] = top;
                }
            }
            var owners = new Dictionary<SyntaxNode, LibrarySymbol?>();
            foreach (var node in root.DescendantNodes())
            {
                if (node is not (SimpleNameSyntax or BaseObjectCreationExpressionSyntax or
                    InvocationExpressionSyntax or YieldStatementSyntax or ConstructorInitializerSyntax)) continue;
                token.ThrowIfCancellationRequested();
                var member = node.FirstAncestorOrSelf<MemberDeclarationSyntax>();
                if (member is null) continue;
                // Each variable in a field declaration has its own initializer and identity.
                SyntaxNode declaration = member is BaseFieldDeclarationSyntax &&
                    node.FirstAncestorOrSelf<VariableDeclaratorSyntax>() is { } variable ? variable : member;
                if (!owners.TryGetValue(declaration, out var owner))
                {
                    owner = declaration is GlobalStatementSyntax ? Owner(compilation.GetEntryPoint(token)) :
                        Owner(model.GetDeclaredSymbol(declaration, token));
                    owner ??= Owner(model.GetEnclosingSymbol(node.SpanStart, token));
                    owners[declaration] = owner;
                }
                if (owner is null) continue;
                if (!_evidence.TryGetValue(owner.Id, out var evidence))
                    _evidence[owner.Id] = evidence = new();
                Bind(model, node, owner.Id, evidence);
            }
        }
        return new(symbols, _sites, _evidence, _unresolved);
    }

    /// <summary>
    /// Maps declarations to interface contracts and overridden members with compiler identities.
    /// </summary>
    private void Register(ISymbol symbol, LibrarySymbol declaration)
    {
        _owners[symbol] = declaration;
        var location = symbol.Locations.First(l => l.IsInSource);
        if (symbol is INamedTypeSymbol type)
        {
            foreach (var ancestor in SymbolExtractor.Ancestors(type).Where(identity.Contains))
            {
                Record(ancestor, declaration.Id, ancestor.TypeKind == TypeKind.Interface ? "Implementation" : "Inheritance", location);
                if (ancestor.TypeKind != TypeKind.Interface) continue;
                foreach (var member in ancestor.GetMembers())
                {
                    if (member is IMethodSymbol { AssociatedSymbol: not null }) continue;
                    var implementation = type.FindImplementationForInterfaceMember(member);
                    if (implementation is null || SymbolEqualityComparer.Default.Equals(implementation, member)) continue;
                    var site = implementation.Locations.FirstOrDefault(l => l.IsInSource);
                    if (site is not null) Record(member, identity.Key(implementation), "Implementation", site);
                }
            }
        }
        for (var parent = Overridden(symbol); parent is not null; parent = Overridden(parent))
            Record(parent, declaration.Id, "Override", location);
    }

    /// <summary>
    /// Follows override chains without treating name hiding as an override.
    /// </summary>
    private static ISymbol? Overridden(ISymbol symbol) => symbol switch
    {
        IMethodSymbol method => method.OverriddenMethod,
        IPropertySymbol property => property.OverriddenProperty,
        IEventSymbol ev => ev.OverriddenEvent,
        _ => null
    };

    /// <summary>
    /// Attributes lambdas, accessors and local functions to their containing indexed declaration.
    /// </summary>
    private LibrarySymbol? Owner(ISymbol? symbol)
    {
        while (symbol is not null)
        {
            if (symbol is IMethodSymbol { AssociatedSymbol: { } associated }) symbol = associated;
            if (_owners.TryGetValue(SymbolIdentity.Definition(symbol), out var owner)) return owner;
            if (symbol is INamedTypeSymbol) break;
            symbol = symbol.ContainingSymbol;
        }
        return null;
    }

    /// <summary>
    /// Records bound operations and selects useful identifiers while ignoring strings and comments.
    /// </summary>
    private void Bind(SemanticModel model, SyntaxNode node, string owner, BodyEvidence evidence)
    {
        switch (node)
        {
            case InvocationExpressionSyntax call:
                if (model.GetOperation(call, token) is IInvocationOperation invocation)
                {
                    var method = invocation.TargetMethod;
                    var location = call.Expression switch
                    {
                        MemberAccessExpressionSyntax access => access.Name.GetLocation(),
                        MemberBindingExpressionSyntax binding => binding.Name.GetLocation(),
                        _ => call.Expression.GetLocation()
                    };
                    Record(method, owner, "Invocation", location);
                    AddMethod(method, evidence);
                }
                else _unresolved++;
                break;
            case BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax:
                if (model.GetSymbolInfo(node, token).Symbol is IMethodSymbol constructor)
                {
                    Record(constructor, owner, "Construction", node.GetLocation());
                    Record(constructor.ContainingType, owner, "Construction", node.GetLocation());
                    AddMethod(constructor, evidence);
                }
                else _unresolved++;
                break;
            case YieldStatementSyntax statement when statement.IsKind(SyntaxKind.YieldReturnStatement):
                evidence.Behaviours.Add("lazy enumeration iterator yield return");
                break;
            case SimpleNameSyntax name:
                var target = model.GetSymbolInfo(name, token).Symbol;
                if (target is ILocalSymbol or IParameterSymbol or IPropertySymbol or IFieldSymbol or INamedTypeSymbol)
                    evidence.Identifiers.Add(target.Name);
                if (target is null || !identity.Contains(target)) break;
                if (target is INamedTypeSymbol)
                {
                    var kind = TypeUse(model, name, evidence);
                    Record(target, owner, kind, name.GetLocation(), kind is "Registration" or "Injection");
                }
                else if (target is IPropertySymbol or IFieldSymbol or IEventSymbol)
                {
                    var expression = name.Parent is MemberAccessExpressionSyntax access && access.Name == name
                        ? (ExpressionSyntax)access : name;
                    var assignment = expression.Parent as AssignmentExpressionSyntax;
                    var argument = (expression.Parent as ArgumentSyntax)?.RefKindKeyword.Kind();
                    var write = assignment?.Left == expression || argument is SyntaxKind.OutKeyword or SyntaxKind.RefKeyword ||
                        expression.Parent?.Kind() is SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression
                            or SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression;
                    if (write) Record(target, owner, "Write", name.GetLocation());
                    if (!write || argument != SyntaxKind.OutKeyword && assignment?.IsKind(SyntaxKind.SimpleAssignmentExpression) != true)
                        Record(target, owner, "Read", name.GetLocation());
                }
                else if (target is IMethodSymbol)
                {
                    var reference = name.Parent is MemberAccessExpressionSyntax access && access.Name == name
                        ? (ExpressionSyntax)access : name;
                    if (model.GetOperation(reference, token) is IMethodReferenceOperation)
                        Record(target, owner, "MethodReference", name.GetLocation());
                }
                break;
        }
    }

    /// <summary>
    /// Preserves qualified invocation evidence even for framework calls outside the indexed graph.
    /// </summary>
    private static void AddMethod(IMethodSymbol method, BodyEvidence evidence)
    {
        if (method.ContainingType is { } type)
            evidence.AddCall(type.OriginalDefinition.ToDisplayString(), method.Name);
    }

    /// <summary>
    /// Recognizes DI APIs only in the resolved extensions namespace. Constructor injection remains an inference.
    /// </summary>
    private string TypeUse(SemanticModel model, SimpleNameSyntax name, BodyEvidence evidence)
    {
        if (name.FirstAncestorOrSelf<ParameterSyntax>()?.Parent?.Parent is ConstructorDeclarationSyntax or TypeDeclarationSyntax)
            return "Injection";
        if (name.Parent is TypeArgumentListSyntax { Parent: GenericNameSyntax generic } &&
            model.GetSymbolInfo(generic, token).Symbol is IMethodSymbol method &&
            method.ContainingNamespace.ToDisplayString() == "Microsoft.Extensions.DependencyInjection")
        {
            if (method.Name is "AddSingleton" or "AddTransient" or "AddScoped" or "TryAddSingleton" or "TryAddTransient" or "TryAddScoped")
            {
                evidence.Behaviours.Add("dependency injection registration");
                return "Registration";
            }
            if (method.Name is "GetRequiredService" or "GetService" or "GetServices")
            {
                evidence.Behaviours.Add("service resolution");
                return "Resolution";
            }
        }
        return "TypeReference";
    }

    /// <summary>
    /// Captures a precise source position and immutable text for a selected project edge.
    /// </summary>
    private void Record(ISymbol target, string owner, string kind, Location location, bool inferred = false)
    {
        if (!identity.Contains(target) || location.SourceTree is not { } tree) return;
        var position = location.GetLineSpan().StartLinePosition;
        _sites.Add(new(identity.Key(target), owner, kind, tree.FilePath, position.Line + 1,
            position.Character + 1, tree.GetText(token), inferred));
    }
}
