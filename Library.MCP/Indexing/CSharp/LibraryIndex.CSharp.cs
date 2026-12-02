using Library.MCP.DataModels;

namespace Library.MCP.Indexing;

public sealed record NamespaceInfo(string Namespace, int TypeCount);

public sealed record ExtensionMatch(string MatchedOn, LibrarySymbol Method);

public sealed record ExtensionSearchResult(
    LibrarySymbol? Type,
    IReadOnlyList<LibrarySymbol> AmbiguousTypes,
    IReadOnlyList<ExtensionMatch> Matches,
    IReadOnlyList<LibrarySymbol> GenericReceiver)
{
    public string? ExternalType { get; init; }
    public string[]? ExternalCandidates { get; init; }
}

public sealed record InheritedMembers(string DeclaringType, IReadOnlyList<LibrarySymbol> Members);

public sealed record TypeMembersResult(
    LibrarySymbol Type,
    IReadOnlyList<LibrarySymbol> Declared,
    IReadOnlyList<InheritedMembers> Inherited,
    IReadOnlyList<string> ExternalBaseTypes);

public sealed partial class LibraryIndex
{
    private readonly LibrarySymbol[] _symbols;
    private readonly ILookup<string, LibrarySymbol> _byFullName;
    private readonly ILookup<string, LibrarySymbol> _byName;
    private readonly ILookup<string, LibrarySymbol> _typesByFullName;
    private readonly ILookup<string, LibrarySymbol> _membersByTypeId;
    private readonly string[] _extensionReceiverTypes;

    public IReadOnlyList<LibrarySymbol> Symbols => _symbols;

    /// <summary>Distinct receiver keys of the extension methods, without type-parameter receivers, ordered.</summary>
    public IReadOnlyList<string> ExtensionReceiverTypes => _extensionReceiverTypes;

    /// <summary>Tiers: exact type Id, then FullName, then Name. The Id tier separates Foo from Foo&lt;T&gt;, which share a FullName.</summary>
    public IReadOnlyList<LibrarySymbol> ResolveTypes(string typeName)
    {
        var key = typeName.Trim().Replace('+', '.');
        if (_byId.TryGetValue(key, out var exact) && exact.Details is LibrarySymbol { IsType: true } type)
            return [type];

        var normalized = TypeNames.Normalize(key);
        var byFullName = SortById(_byFullName[normalized].Where(s => s.IsType));
        if (byFullName.Count == 0 && normalized.Contains('.'))
            byFullName = SortById(_relativeNames[normalized].Where(s => s.IsType));
        return byFullName.Count > 0 ? byFullName : SortById(_byName[normalized].Where(s => s.IsType));
    }

    public IReadOnlyList<NamespaceInfo> GetNamespaces() =>
        _symbols
            .Where(s => s.IsType)
            .GroupBy(s => s.Namespace, StringComparer.Ordinal)
            .Select(g => new NamespaceInfo(g.Key, g.Count()))
            .OrderBy(n => n.Namespace, StringComparer.Ordinal)
            .ToArray();

    public IReadOnlyList<LibrarySymbol> GetTypesInNamespace(string namespaceName) =>
        _symbols
            .Where(s => s.IsType && s.Namespace.Equals(namespaceName.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToArray();

    public IReadOnlyList<LibrarySymbol> GetDeclaredMembers(string typeId) =>
        _membersByTypeId[typeId]
            .OrderBy(s => s.Kind, StringComparer.Ordinal)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToArray();

    public LibrarySymbol? FindTypeByFullName(string fullName) =>
        _typesByFullName[fullName].OrderBy(s => s.Id, StringComparer.Ordinal).FirstOrDefault();

    public ExtensionSearchResult FindExtensionMethods(string typeName)
    {
        var extensions = _symbols.Where(s => s.IsExtension).ToArray();
        var generic = extensions
            .Where(s => s.IsGenericReceiver)
            .OrderBy(s => s.Name, StringComparer.Ordinal)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToArray();

        var types = ResolveTypes(typeName);
        var constructed = _external.HasCompilations && typeName.IndexOfAny(['[', '?', '<']) >= 0;
        if (types.Count > 1 && !constructed)
            return new ExtensionSearchResult(null, types, [], generic);

        if (types.Count == 1 && !constructed)
        {
            var type = types[0];
            var receiver = _external.HasCompilations ? _external.Resolve(type.Id[2..]) : null;
            var keys = new[] { type.FullName }
                .Concat(type.BaseTypes)
                .Concat(type.Interfaces)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var matches = extensions
                .Where(e => e.ReceiverTypeKey is not null && keys.Contains(e.ReceiverTypeKey))
                .Where(e => receiver?.TypeName is null || _external.Applies(e, receiver))
                .OrderBy(e => keys.IndexOf(e.ReceiverTypeKey!))
                .ThenBy(e => e.Name, StringComparer.Ordinal)
                .ThenBy(e => e.Id, StringComparer.Ordinal)
                .Select(e => new ExtensionMatch(e.ReceiverTypeKey!, e))
                .ToArray();
            return new ExtensionSearchResult(type, [], matches, generic);
        }

        var name = TypeNames.Normalize(typeName);
        var referenced = _external.Resolve(typeName);
        if (referenced.Candidates.Length > 0)
            return new ExtensionSearchResult(null, [], [], generic) { ExternalCandidates = referenced.Candidates };
        if (referenced.TypeName is { } receiverName)
        {
            var applicable = extensions.Where(e => !e.IsGenericReceiver && _external.Applies(e, referenced))
                .OrderBy(e => e.Name, StringComparer.Ordinal).ThenBy(e => e.Id, StringComparer.Ordinal)
                .Select(e => new ExtensionMatch(e.ReceiverTypeKey!, e)).ToArray();
            return new ExtensionSearchResult(null, [], applicable, generic) { ExternalType = receiverName };
        }
        var byName = extensions
            .Where(e => e.ReceiverTypeKey is { } key
                && (key.Equals(name, StringComparison.OrdinalIgnoreCase)
                    || TypeNames.LastSegment(key).Equals(name, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(e => e.Name, StringComparer.Ordinal)
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .Select(e => new ExtensionMatch(e.ReceiverTypeKey!, e))
            .ToArray();
        return new ExtensionSearchResult(null, [], byName, generic);
    }

    public TypeMembersResult GetTypeMembers(LibrarySymbol type, bool includeInherited)
    {
        var declared = GetDeclaredMembers(type.Id);
        var external = type.BaseTypes
            .Concat(type.Interfaces)
            .Distinct(StringComparer.Ordinal)
            .Where(name => FindTypeByFullName(name) is null)
            .ToArray();

        var inherited = new List<InheritedMembers>();
        if (includeInherited)
        {
            var seen = new HashSet<string>(declared.Select(MemberKey), StringComparer.Ordinal);
            var ancestors = type.Kind == LibrarySymbolKinds.Interface ? type.Interfaces : type.BaseTypes;
            foreach (var ancestorName in ancestors)
            {
                var ancestor = FindTypeByFullName(ancestorName);
                if (ancestor is null)
                    continue;

                var members = GetDeclaredMembers(ancestor.Id)
                    .Where(m => m.Kind != LibrarySymbolKinds.Constructor)
                    .Where(m => seen.Add(MemberKey(m)))
                    .ToArray();
                if (members.Length > 0)
                    inherited.Add(new InheritedMembers(ancestor.FullName, members));
            }
        }

        return new TypeMembersResult(type, declared, inherited, external);
    }

    private static IReadOnlyList<LibrarySymbol> PreferTypes(IEnumerable<LibrarySymbol> matches)
    {
        var all = SortById(matches);
        var types = all.Where(s => s.IsType).ToArray();
        return types.Length > 0 ? types : all;
    }

    private static IReadOnlyList<LibrarySymbol> SortById(IEnumerable<LibrarySymbol> symbols) =>
        symbols.OrderBy(s => s.Id, StringComparer.Ordinal).ToArray();

    /// <summary>Kind, name and the parameter part of the Id: an override has the same key as its base member.</summary>
    private static string MemberKey(LibrarySymbol member)
    {
        var paren = member.Id.IndexOf('(');
        return member.Kind + ":" + member.Name + (paren < 0 ? "" : member.Id[paren..]);
    }
}
