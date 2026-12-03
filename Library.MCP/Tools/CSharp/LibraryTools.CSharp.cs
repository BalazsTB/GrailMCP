using System.ComponentModel;
using System.Text.Json.Serialization;
using Library.MCP.DataModels;
using Library.MCP.Indexing;
using ModelContextProtocol.Server;

namespace Library.MCP.Tools;

public sealed partial class LibraryTools
{
    private const string AmbiguousTypeHint = "Several types match. Pass the id of one candidate as typeName.";
    private const string NonLibraryTypeHint =
        "This is not an indexed library type and its reference type could not be resolved. " +
        "These candidates match by receiver name. Use a fully qualified receiver for compiler-checked matches.";

    [McpServerTool(Name = "list_namespaces", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("List all namespaces of the indexed library with their number of public types.")]
    public Task<string> ListNamespaces(CancellationToken cancellationToken = default) =>
        RunAsync(index => index.GetNamespaces(), cancellationToken);

    [McpServerTool(Name = "get_namespace", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("List the public types in one library namespace.")]
    public Task<string> GetNamespace(
        [Description("Namespace name, for example Example.Library.")] string namespaceName,
        [Description("Number of types to skip.")] int offset = 0,
        [Description("Maximum number of types, 1 to 500.")] int limit = 100,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var types = index.GetTypesInNamespace(namespaceName);
            if (types.Count == 0)
                return new { total = 0, hint = "Unknown namespace. Use list_namespaces to see all namespaces.",
                    suggestions = index.GetNamespaces().Select(n => (n.Namespace, Score: LibraryIndex.Similarity(n.Namespace, namespaceName)))
                        .Where(n => n.Score > 0).OrderByDescending(n => n.Score).Take(5).Select(n => n.Namespace) };

            var skip = Math.Max(offset, 0);
            return new
            {
                total = types.Count,
                offset = skip,
                results = types.Skip(skip).Take(Math.Clamp(limit, 1, 500)).Select(SymbolViews.Brief),
            };
        }, cancellationToken);

    [McpServerTool(Name = "find_extension_methods", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Find matching extension methods for a known receiver in one call, including its base types and interfaces when resolvable from project references.")]
    public Task<string> FindExtensionMethods(
        [Description("Type name, for example BaseClass, Example.BaseClass, string or IEnumerable<T>.")] string typeName,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var result = index.FindExtensionMethods(typeName);
            if (result.AmbiguousTypes.Count > 0)
                return new { ambiguous = true, candidates = result.AmbiguousTypes.Select(SymbolViews.Brief), hint = AmbiguousTypeHint };
            if (result.ExternalCandidates is { } candidates)
                return new { ambiguous = true, candidates, hint = "Pass the fully qualified receiver name." };

            var knownType = result.Type is not null || result.ExternalType is not null;
            return new
            {
                type = result.Type?.FullName ?? result.ExternalType ?? TypeNames.Normalize(typeName),
                matches = result.Matches.Select(m => new { matchedOn = m.MatchedOn, method = SymbolViews.Brief(m.Method) }),
                genericReceiver = result.GenericReceiver.Select(SymbolViews.Brief),
                receiverTypes = knownType ? null : index.ExtensionReceiverTypes,
                hint = knownType ? null : NonLibraryTypeHint,
                suggestions = knownType ? null : index.Suggest(typeName, "Type"),
            };
        }, cancellationToken);

    [McpServerTool(Name = "get_type_members", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Get related members in one call. Use names for a known subset. For controls, xamlSettableOnly returns setter, effective default, binding and enum facts for each selected property.")]
    public Task<string> GetTypeMembers(
        [Description("Type name or full name, for example BaseClass.")] string typeName,
        [Description("Include members inherited from indexed library base types.")] bool includeInherited = true,
        [Description("Optional member kind, for example Property, Method or EnumMember.")] string? kind = null,
        [Description("Case-insensitive substring of the member name.")] string? nameContains = null,
        [Description("Restrict results to declarations on this type.")] bool declaredOnly = false,
        [Description("Show only signature and summary for each member.")] bool compact = true,
        [Description("Number of filtered members to skip.")] int offset = 0,
        [Description("Maximum number of members, 1 to 100.")] int limit = 20,
        CancellationToken cancellationToken = default,
        [Description("Exact member or attached property names to select before paging.")] string[]? names = null,
        [Description("Include value types and effective dependency property metadata.")] bool includeXamlMetadata = false,
        [Description("Select public writable instance or attached properties and include XAML metadata.")] bool xamlSettableOnly = false) =>
        RunAsync(index =>
        {
            var types = index.ResolveTypes(typeName);
            if (types.Count > 1)
                return new { ambiguous = true, candidates = types.Select(SymbolViews.Brief), hint = AmbiguousTypeHint };
            if (types.Count == 0)
                return new { found = false, suggestions = index.Suggest(typeName, "Type") };

            var inherit = includeInherited && !declaredOnly;
            var result = index.GetTypeMembers(types[0], inherit);
            var selected = names?.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var xaml = includeXamlMetadata || xamlSettableOnly;
            string Name(LibrarySymbol m) => xaml && index.IsAttachedSetter(m) ? m.AttachedPropertyName! : m.Name;
            var rows = result.Declared.Select(m => (Owner: (string?)null, Member: m))
                .Concat(result.Inherited.SelectMany(g => g.Members.Select(m => (Owner: (string?)g.DeclaringType, Member: m))))
                .Where(row => (!xamlSettableOnly || index.IsXamlSettable(row.Member))
                    && (string.IsNullOrWhiteSpace(kind) || row.Member.Kind.Equals(kind.Trim(), StringComparison.OrdinalIgnoreCase)
                        || xaml && kind.Trim().Equals("Property", StringComparison.OrdinalIgnoreCase) && index.IsAttachedSetter(row.Member))
                    && (string.IsNullOrWhiteSpace(nameContains) || Name(row.Member).Contains(nameContains.Trim(), StringComparison.OrdinalIgnoreCase))
                    && (selected is null || selected.Contains(Name(row.Member)) || selected.Contains(row.Member.Name)))
                .ToArray();
            var skip = Math.Max(0, offset);
            var page = rows.Skip(skip).Take(Math.Clamp(limit, 1, 100)).ToArray();
            object Member(LibrarySymbol member)
            {
                if (!xaml) return compact ? new { member.Signature, member.Summary } : SymbolViews.Member(member);
                var dp = index.DependencyProperty(member, result.Type);
                return new { name = Name(member), member.Signature, member.Summary, member.Id,
                    declaringType = member.Declaration?.DeclaringType, valueType = dp?.ValueType ?? member.ValueType,
                    enumType = member.PropertyEnum?.Id, xamlSettable = index.IsXamlSettable(member),
                    dependencyProperty = dp is null ? null : new BindingMetadata(dp.DefaultValueKnown, dp.DefaultValue, dp.BindsTwoWayByDefault, dp.BindingAdvice) };
            }
            return new
            {
                type = compact ? (object)new { result.Type.Id, result.Type.FullName } : SymbolViews.Full(result.Type) with { EnumMembers = null },
                context = index.ContextLinks.For(result.Type),
                total = rows.Length, offset = skip,
                enumTypes = xaml ? page.Select(r => r.Member.PropertyEnum).OfType<EnumDefinition>().DistinctBy(t => (t.Project, t.Id)) : null,
                primaryBindingProperty = xaml ? index.Examples.Primary(index, result.Type) : null,
                missingNames = selected?.Except(rows.Select(r => Name(r.Member)).Concat(rows.Select(r => r.Member.Name)), StringComparer.OrdinalIgnoreCase),
                nextOffset = page.Length > 0 && skip + page.Length < rows.Length ? (int?)(skip + page.Length) : null,
                declared = page.Where(r => r.Owner is null).Select(r => Member(r.Member)),
                inherited = inherit
                    ? page.Where(r => r.Owner is not null).GroupBy(r => r.Owner)
                        .Select(g => new { declaringType = g.Key, members = g.Select(r => Member(r.Member)) })
                    : null,
                externalBaseTypes = compact ? null : result.ExternalBaseTypes,
            };
        }, cancellationToken);

    private sealed record BindingMetadata(bool DefaultValueKnown,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] object? DefaultValue,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? BindsTwoWayByDefault, string? BindingAdvice);

    [McpServerTool(Name = "get_xaml_example", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Get one real instance of a known control, its xmlns, primary binding property and source location. Supply desired property names to select the closest opening tag.")]
    public Task<string> GetXamlExample(string type, string[]? properties = null, CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var matches = index.ResolveTypes(type);
            if (matches.Count == 0) return new { found = false, suggestions = index.Suggest(type, "Type") };
            if (matches.Count > 1) return new { ambiguous = true, candidates = matches.Select(SymbolViews.Brief) };
            return index.Examples.Describe(index, matches[0], (properties ?? []).Distinct(StringComparer.Ordinal).ToArray());
        }, cancellationToken);
}
