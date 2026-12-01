using System.ComponentModel;
using Library.MCP.Indexing;
using ModelContextProtocol.Server;

namespace Library.MCP.Tools;

public sealed partial class LibraryTools
{
    private const string AmbiguousTypeHint = "Several types match. Pass the id of one candidate as typeName.";
    private const string NonLibraryTypeHint =
        "This is not an indexed library type, so only extensions whose receiver is exactly this type are listed. " +
        "Extensions of its base types and interfaces are not found automatically. " +
        "Call find_extension_methods again for each base type or interface of your type that appears in receiverTypes, " +
        "for example IEnumerable<T> for List<T> or string[].";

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
                return new { total = 0, hint = "Unknown namespace. Use list_namespaces to see all namespaces." };

            var skip = Math.Max(offset, 0);
            return new
            {
                total = types.Count,
                offset = skip,
                results = types.Skip(skip).Take(Math.Clamp(limit, 1, 500)).Select(SymbolViews.Brief),
            };
        }, cancellationToken);

    [McpServerTool(Name = "find_extension_methods", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Find library extension methods that you can call on a type. For an indexed library type, the result includes extensions of its base types and interfaces. For other types (string, List<T>, enums), only exact receiver matches are found, and the result lists receiverTypes: all types that have library extensions.")]
    public Task<string> FindExtensionMethods(
        [Description("Type name, for example BaseClass, Example.BaseClass, string or IEnumerable<T>.")] string typeName,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var result = index.FindExtensionMethods(typeName);
            if (result.AmbiguousTypes.Count > 0)
                return new { ambiguous = true, candidates = result.AmbiguousTypes.Select(SymbolViews.Brief), hint = AmbiguousTypeHint };

            var isLibraryType = result.Type is not null;
            return new
            {
                type = result.Type?.FullName ?? TypeNames.Normalize(typeName),
                matches = result.Matches.Select(m => new { matchedOn = m.MatchedOn, method = SymbolViews.Brief(m.Method) }),
                genericReceiver = result.GenericReceiver.Select(SymbolViews.Brief),
                receiverTypes = isLibraryType ? null : index.ExtensionReceiverTypes,
                hint = isLibraryType ? null : NonLibraryTypeHint,
            };
        }, cancellationToken);

    [McpServerTool(Name = "get_type_members", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("List the members of an indexed library type, including members inherited from indexed library base types. Use this before you derive from a library base class.")]
    public Task<string> GetTypeMembers(
        [Description("Type name or full name, for example BaseClass.")] string typeName,
        [Description("Include members inherited from indexed library base types.")] bool includeInherited = true,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var types = index.ResolveTypes(typeName);
            if (types.Count > 1)
                return new { ambiguous = true, candidates = types.Select(SymbolViews.Brief), hint = AmbiguousTypeHint };
            if (types.Count == 0)
                return new { found = false, suggestions = index.Search(typeName, "Type", 5).Results.Select(Brief) };

            var result = index.GetTypeMembers(types[0], includeInherited);
            return new
            {
                type = SymbolViews.Full(result.Type),
                declared = result.Declared.Select(SymbolViews.Member),
                inherited = includeInherited
                    ? result.Inherited.Select(g => new { declaringType = g.DeclaringType, members = g.Members.Select(SymbolViews.Member) })
                    : null,
                externalBaseTypes = result.ExternalBaseTypes,
            };
        }, cancellationToken);
}
