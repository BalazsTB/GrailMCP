using System.Globalization;
using Library.MCP.DataModels;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Library.MCP.Indexing;

internal sealed class WpfRegistrationReader(SemanticModel model, WpfEvidence evidence, CancellationToken token)
{
    private static readonly SymbolDisplayFormat ValueTypeFormat = SymbolExtractor.FullNameFormat
        .WithGenericsOptions(SymbolDisplayGenericsOptions.IncludeTypeParameters);

    internal HashSet<SyntaxNode> Read(SyntaxNode root)
    {
        var boilerplate = new HashSet<SyntaxNode>();
        foreach (var field in root.DescendantNodes().OfType<FieldDeclarationSyntax>())
        {
            var type = model.GetTypeInfo(field.Declaration.Type, token).Type;
            if (!WpfType(type, "DependencyProperty") && !WpfType(type, "DependencyPropertyKey"))
                continue;
            foreach (var variable in field.Declaration.Variables)
            {
                if (model.GetDeclaredSymbol(variable, token) is not IFieldSymbol symbol || Id(symbol) is not { } id)
                    continue;
                var expression = variable.Initializer?.Value;
                if (expression is not null && FieldOf(model.GetOperation(expression, token)) is { } other && Id(other) is { } otherId)
                {
                    evidence.Aliases[id] = otherId;
                    boilerplate.Add(expression);
                }
                // Keep provenance even when a helper constructs the registration at runtime.
                var source = Location((SyntaxNode?)expression ?? variable);
                evidence.Registrations.TryAdd(id, new(null, null, null, null, true, new(false, null),
                    UnknownMetadata(source), null, source));
                if (symbol.Name.EndsWith("Property", StringComparison.Ordinal))
                    AddName(symbol.ContainingType, symbol.Name[..^8], symbol);
            }
        }
        foreach (var syntax in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = syntax.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                _ => "",
            };
            if (name is not ("Register" or "RegisterAttached" or "RegisterReadOnly" or "RegisterAttachedReadOnly" or
                "AddOwner" or "OverrideMetadata" or "GetValue" or "SetValue" or "SetCurrentValue"))
                continue;
            if (model.GetOperation(syntax, token) is not IInvocationOperation call)
                continue;
            var owner = call.TargetMethod.ContainingType;
            if (WpfType(owner, "DependencyObject") && name is "GetValue" or "SetValue" or "SetCurrentValue")
            {
                if (ReadWrapper(call))
                    boilerplate.Add(syntax);
            }
            else if (WpfType(owner, "DependencyProperty") || WpfType(owner, "DependencyPropertyKey"))
            {
                ReadRegistration(name, syntax, call);
                boilerplate.Add(syntax.Parent is AssignmentExpressionSyntax assignment && assignment.Right == syntax
                    ? assignment : syntax);
            }
        }
        foreach (var ctor in root.DescendantNodes().OfType<ConstructorDeclarationSyntax>().Where(c => c.Modifiers.Any(m => m.ValueText == "static")))
        foreach (var assignment in ctor.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            if (model.GetSymbolInfo(assignment.Left, token).Symbol is not IFieldSymbol field ||
                !(WpfType(field.Type, "DependencyProperty") || WpfType(field.Type, "DependencyPropertyKey")))
                continue;
            if (FieldOf(model.GetOperation(assignment.Right, token)) is { } original
                && Id(field) is { } alias && Id(original) is { } originalId)
            {
                evidence.Aliases[alias] = originalId;
                boilerplate.Add(assignment);
            }
        }
        return boilerplate;
    }

    private void ReadRegistration(string method, InvocationExpressionSyntax syntax, IInvocationOperation call)
    {
        var storage = AssignedField(syntax);
        var owner = TypeArgument(Argument(call, "ownerType", "forType")) as INamedTypeSymbol;
        var metadata = ReadMetadata(Argument(call, "typeMetadata", "defaultMetadata"));
        var source = Location(syntax);
        // Conditional initialization cannot establish effective runtime metadata.
        if (syntax.Ancestors().Any(n => n is IfStatementSyntax or ConditionalExpressionSyntax or SwitchSectionSyntax
            or SwitchExpressionArmSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax
            or MethodDeclarationSyntax or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax))
            metadata = UnknownMetadata(source);
        if (method.StartsWith("Register", StringComparison.Ordinal))
        {
            if (Id(storage) is not { } field)
                return;
            var name = Argument(call, "name")?.ConstantValue.Value as string;
            var valueType = TypeArgument(Argument(call, "propertyType"));
            evidence.Registrations[field] = new(name, Id(owner), valueType?.ToDisplayString(ValueTypeFormat),
                method.EndsWith("ReadOnly", StringComparison.Ordinal), method.StartsWith("RegisterAttached", StringComparison.Ordinal),
                TypeDefault(valueType), metadata, Callback(Argument(call, "validateValueCallback")), source);
            if (name is not null && owner is not null)
            {
                AddName(owner, name, storage!);
                AddName(storage!.ContainingType, name, storage);
            }
            return;
        }
        if (FieldOf(call.Instance) is not { } original || Id(original) is not { } originalId || Id(owner) is not { } target)
            return;
        if (method == "AddOwner" && Id(storage) is { } added)
            evidence.Aliases[added] = originalId;
        if (!original.Locations.Any(l => l.IsInSource))
        {
            var name = original.Name.EndsWith("Property", StringComparison.Ordinal) ? original.Name[..^8] : "";
            var wrapper = original.ContainingType.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault();
            evidence.ReferencedFields[originalId] = new(originalId, original.Name, wrapper?.Name);
        }
        evidence.Changes.Add(new(originalId, target, metadata, source));
    }

    private bool ReadWrapper(IInvocationOperation call)
    {
        var field = FieldOf(call.Arguments.FirstOrDefault()?.Value);
        if (field is null || Id(field) is not { } fieldId)
            return false;
        var enclosing = model.GetEnclosingSymbol(call.Syntax.SpanStart, token) as IMethodSymbol;
        ISymbol? member = enclosing?.AssociatedSymbol;
        string? name = member?.Name;
        if (member is null && enclosing is { IsStatic: true } &&
            ((enclosing.Name.StartsWith("Get", StringComparison.Ordinal) && enclosing.Parameters.Length == 1)
            || (enclosing.Name.StartsWith("Set", StringComparison.Ordinal) && enclosing.Parameters.Length == 2)))
        {
            member = enclosing;
            name = enclosing.Name[3..];
        }
        if (member is null || name is null || Id(member) is not { } identity)
            return false;
        if (field.Name != name + "Property" && field.Name != name + "PropertyKey"
            && evidence.Registrations.GetValueOrDefault(fieldId)?.Name != name)
            return false;
        evidence.Aliases[identity] = fieldId;
        AddName(member.ContainingType, name, member);
        return true;
    }

    private void AddName(INamedTypeSymbol owner, string name, ISymbol member)
    {
        if (Id(owner) is { } type && Id(member) is { } id)
            evidence.Names.Add((type, name, id));
    }

    private IFieldSymbol? AssignedField(ExpressionSyntax expression)
    {
        SyntaxNode current = expression;
        while (current.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax
               || current.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "DependencyProperty" })
            current = current.Parent;
        return current.Parent switch
        {
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax variable } => model.GetDeclaredSymbol(variable, token) as IFieldSymbol,
            AssignmentExpressionSyntax assignment when assignment.Right == current => model.GetSymbolInfo(assignment.Left, token).Symbol as IFieldSymbol,
            _ => null,
        };
    }

    private static IFieldSymbol? FieldOf(IOperation? operation) => Unwrap(operation) switch
    {
        IFieldReferenceOperation field => field.Field,
        IPropertyReferenceOperation property when property.Property.Name == "DependencyProperty"
            && WpfType(property.Property.ContainingType, "DependencyPropertyKey") => FieldOf(property.Instance),
        _ => null,
    };

    private static MetadataValues UnknownMetadata(EvidenceLocation source) => new(new(false, null, source.Expression),
        null, null, new(source.Expression, null, null, source.FilePath, source.Line, "unknown"), UnknownMerge: true);

    private static MetadataValues ReadMetadata(IOperation? expression)
    {
        expression = Unwrap(expression);
        if (expression is null || expression.ConstantValue is { HasValue: true, Value: null })
            return new();
        if (expression is not IObjectCreationOperation creation || creation.Type is not { } type
            || !(WpfType(type, "PropertyMetadata") || WpfType(type, "UIPropertyMetadata") || WpfType(type, "FrameworkPropertyMetadata")))
            return UnknownMetadata(Location(expression.Syntax));
        DefaultFact? value = null;
        bool? twoWay = false, notBindable = false;
        CallbackInfo? coerce = null;
        foreach (var argument in creation.Arguments)
        {
            var parameter = argument.Parameter;
            if (parameter?.Type.SpecialType == SpecialType.System_Object)
                value = DefaultValue(argument.Value);
            else if (WpfType(parameter?.Type, "FrameworkPropertyMetadataOptions"))
            {
                twoWay = Flag(argument, "BindsTwoWayByDefault");
                notBindable = Flag(argument, "NotDataBindable");
            }
            else if (WpfType(parameter?.Type, "CoerceValueCallback"))
                coerce = Callback(argument.Value);
        }
        if (creation.Initializer is not null)
        {
            foreach (var assignment in creation.Initializer.Initializers.OfType<ISimpleAssignmentOperation>())
            {
                if (assignment.Target is not IPropertyReferenceOperation property)
                    continue;
                switch (property.Property.Name)
                {
                    case "DefaultValue": value = DefaultValue(assignment.Value); break;
                    case "BindsTwoWayByDefault": twoWay = assignment.Value.ConstantValue.Value as bool?; break;
                    case "IsNotDataBindable": notBindable = assignment.Value.ConstantValue.Value as bool?; break;
                    case "CoerceValueCallback": coerce = Callback(assignment.Value); break;
                }
            }
        }
        return new(value, twoWay, notBindable, coerce);
    }

    private static bool? Flag(IArgumentOperation argument, string name)
    {
        if (argument.Value.ConstantValue is not { HasValue: true, Value: { } bits } ||
            ((INamedTypeSymbol)argument.Parameter!.Type).GetMembers(name).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue is not { } mask)
            return null;
        return (Convert.ToInt64(bits) & Convert.ToInt64(mask)) != 0;
    }

    private static DefaultFact DefaultValue(IOperation expression)
    {
        var value = Unwrap(expression)!;
        var text = value.Syntax.ToString();
        if (value.ConstantValue is { HasValue: true } constant)
        {
            object? data = constant.Value;
            if (data is double d && !double.IsFinite(d) || data is float f && !float.IsFinite(f))
                data = Convert.ToString(data, CultureInfo.InvariantCulture);
            return new(true, data, text);
        }
        if (value is ITypeOfOperation type)
            return new(true, type.TypeOperand.ToDisplayString(ValueTypeFormat), text);
        if (value is IFieldReferenceOperation { Field.Name: "Empty", Field.ContainingType.SpecialType: SpecialType.System_String })
            return new(true, "", text);
        return new(false, null, text);
    }

    private static DefaultFact TypeDefault(ITypeSymbol? type)
    {
        if (type is null)
            return new(false, null);
        if (type.IsReferenceType || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return new(true, null);
        if (type.TypeKind == TypeKind.Enum)
            return new(true, 0);
        return type.SpecialType switch
        {
            SpecialType.System_Boolean => new(true, false),
            SpecialType.System_Char => new(true, '\0'),
            >= SpecialType.System_SByte and <= SpecialType.System_Double => new(true, 0),
            _ => new(false, null, $"default({type.ToDisplayString()})"),
        };
    }

    private static CallbackInfo? Callback(IOperation? operation)
    {
        operation = Unwrap(operation);
        if (operation is null || operation.ConstantValue is { HasValue: true, Value: null })
            return null;
        var target = operation is IDelegateCreationOperation creation ? creation.Target : operation;
        var method = (target as IMethodReferenceOperation)?.Method;
        var declaration = method?.Locations.FirstOrDefault(l => l.IsInSource);
        var location = (declaration ?? target.Syntax.GetLocation()).GetLineSpan();
        var summary = method is null ? "" : DocumentationText.GetSummary(method.GetDocumentationCommentXml() ?? "");
        return new(target.Syntax.ToString(), method?.ToDisplayString(), summary.Length == 0 ? null : summary,
            location.Path, location.StartLinePosition.Line + 1);
    }

    private static IOperation? Unwrap(IOperation? operation) => operation switch
    {
        IConversionOperation conversion when conversion.IsImplicit => Unwrap(conversion.Operand),
        IParenthesizedOperation parentheses => Unwrap(parentheses.Operand),
        _ => operation,
    };

    private static IOperation? Argument(IInvocationOperation call, params string[] names) =>
        call.Arguments.FirstOrDefault(a => names.Contains(a.Parameter?.Name))?.Value;
    private static ITypeSymbol? TypeArgument(IOperation? operation) => (Unwrap(operation) as ITypeOfOperation)?.TypeOperand;
    private static SymbolIdentity? Id(ISymbol? symbol) => SymbolExtractor.Identity(symbol);
    private static bool WpfType(ITypeSymbol? type, string name) => type?.Name == name
        && type.ContainingNamespace.ToDisplayString() == "System.Windows"
        && type.ContainingAssembly.Name is "WindowsBase" or "PresentationCore" or "PresentationFramework";
    private static EvidenceLocation Location(SyntaxNode syntax)
    {
        var lines = syntax.GetLocation().GetLineSpan();
        return new(lines.Path, lines.StartLinePosition.Line + 1, syntax.ToString());
    }
}
