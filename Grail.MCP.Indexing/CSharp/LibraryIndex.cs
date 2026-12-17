using Grail.MCP.Indexing.Models;
using Grail.MCP.Indexing.Relationships;
using Grail.MCP.Indexing.Search;

namespace Grail.MCP.Indexing.CSharp;

/// <summary>
/// Ranked matches with their count before limiting.
/// </summary>
public sealed record SearchResult(int TotalMatches, IReadOnlyList<LibrarySymbol> Results);

/// <summary>
/// Public type count for a namespace.
/// </summary>
public sealed record NamespaceInfo(string Namespace, int TypeCount);

/// <summary>
/// An extension and the receiver type that matched it.
/// </summary>
public sealed record ExtensionMatch(string MatchedOn, LibrarySymbol Method);

/// <summary>
/// Applicable methods, generic candidates and ambiguous receivers.
/// </summary>
public sealed record ExtensionSearchResult(
    LibrarySymbol? Type,
    IReadOnlyList<LibrarySymbol> AmbiguousTypes,
    IReadOnlyList<ExtensionMatch> Matches,
    IReadOnlyList<LibrarySymbol> GenericReceiver);

/// <summary>
/// Members grouped by their declaring ancestor.
/// </summary>
public sealed record InheritedMembers(string DeclaringType, IReadOnlyList<LibrarySymbol> Members);

/// <summary>
/// The declared and inherited API surface of a type.
/// </summary>
public sealed record TypeMembersResult(
    LibrarySymbol Type,
    IReadOnlyList<LibrarySymbol> Declared,
    IReadOnlyList<InheritedMembers> Inherited,
    IReadOnlyList<string> ExternalBaseTypes);

/// <summary>
/// Immutable in-memory index of library symbols.
/// </summary>
public sealed class LibraryIndex
{
    private readonly LibrarySymbol[] _symbols;
    private readonly Dictionary<string, LibrarySymbol> _byId;
    private readonly ILookup<string, LibrarySymbol> _byDocumentation;
    private readonly ILookup<string, LibrarySymbol> _byFullName;
    private readonly ILookup<string, LibrarySymbol> _byName;
    private readonly ILookup<string, LibrarySymbol> _membersByTypeId;
    private readonly SearchIndex _search;
    private readonly RelationshipIndex _relationships;
    private Visibility _scope;
    private string? _project;
    private bool _includeTests = true;
    public int UnresolvedCount { get; }
    public int RelationshipCount => _relationships.Count;
    public int DocumentCount => _symbols.Length;
    public int InternalCount { get; }
    public int PrivateCount { get; }

    /// <summary>
    /// Creates a standalone index from supplied symbols.
    /// </summary>
    public LibraryIndex(IEnumerable<LibrarySymbol> symbols) : this([new ProjectAnalysis(symbols.ToArray(), [], [], 0)]) { }

    /// <summary>
    /// Aggregates the contributions of every selected project for this revision.
    /// </summary>
    internal LibraryIndex(ProjectAnalysis[] projects)
    {
        _symbols = projects.SelectMany(p => p.Symbols).DistinctBy(s => s.Id).ToArray();
        InternalCount = _symbols.Count(s => s.Visibility == Visibility.Internal);
        PrivateCount = _symbols.Count(s => s.Visibility == Visibility.All);
        _byId = _symbols.ToDictionary(s => s.Id);
        _byDocumentation = _symbols.ToLookup(s => s.DocumentationId);
        _byFullName = _symbols.SelectMany(s => new[] { (Name: s.FullName, Symbol: s),
            (Name: s.FullName.StartsWith(s.Namespace + ".", StringComparison.Ordinal)
                ? s.FullName[(s.Namespace.Length + 1)..] : s.FullName, Symbol: s) }.Distinct())
            .ToLookup(x => x.Name, x => x.Symbol, StringComparer.OrdinalIgnoreCase);
        _byName = _symbols.ToLookup(s => s.Name, StringComparer.OrdinalIgnoreCase);
        _membersByTypeId = _symbols.Where(s => !s.IsType && s.ContainingTypeId is not null)
            .ToLookup(s => s.ContainingTypeId!);
        _relationships = new(_byId, projects.SelectMany(p => p.Sites));
        UnresolvedCount = projects.Sum(p => p.Unresolved);
        _search = new(_byId, _relationships, projects.SelectMany(p => p.Evidence).ToDictionary());
    }

    /// <summary>
    /// Derives a request-local filter over immutable lookups, keeping the snapshot shareable.
    /// </summary>
    public LibraryIndex Scoped(string scope, string? project, bool includeTests)
    {
        var view = (LibraryIndex)MemberwiseClone();
        view._scope = scope.ToLowerInvariant() switch
        {
            "public" => Visibility.Public,
            "internal" => Visibility.Internal,
            "all" => Visibility.All,
            _ => throw new ArgumentException("Scope must be public, internal or all.")
        };
        view._project = project;
        view._includeTests = includeTests;
        return view;
    }

    /// <summary>
    /// Applies all three filters before returning results or explanations.
    /// </summary>
    internal bool Visible(LibrarySymbol s) => s.Visibility <= _scope && (_includeTests || !s.IsTest) &&
        (string.IsNullOrWhiteSpace(_project) || s.Project.Equals(_project, StringComparison.OrdinalIgnoreCase)
            || s.Assembly.Equals(_project, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Binds an exact documentation or qualified ID only when it has a single owner.
    /// </summary>
    internal string? ResolveDocumentationLink(string reference)
    {
        if (_byId.ContainsKey(reference)) return reference;
        return _byDocumentation[reference].Take(2).ToArray() is [var one] ? one.Id : null;
    }

    /// <summary>
    /// Resolves a compiler identity without falling back to its name.
    /// </summary>
    internal LibrarySymbol? ById(string id) => _byId.TryGetValue(id, out var symbol) && Visible(symbol) ? symbol : null;

    public IReadOnlyList<LibrarySymbol> Symbols => _symbols.Where(Visible).ToArray();
    public IReadOnlyList<string> ExtensionReceiverTypes => _symbols.Where(Visible)
        .Where(s => s.IsExtension && s.ReceiverTypeKey is not null)
        .Select(s => s.ReceiverTypeKey!).Distinct().Order(StringComparer.Ordinal).ToArray();

    /// <summary>
    /// Gets incoming relationships from callers in the requested scope.
    /// </summary>
    public IEnumerable<(ReferenceSite Site, LibrarySymbol Owner)> Incoming(string id) =>
        _relationships.Incoming(id).Where(r => Visible(r.Owner));

    /// <summary>
    /// Gets visible base or interface member identities.
    /// </summary>
    public IEnumerable<string> Contracts(string id) => _relationships.Contracts(id).Where(Visible).Select(s => s.Id);

    /// <summary>
    /// Provides the same ranking for member suggestions and general discovery.
    /// </summary>
    public SearchResult Search(string query, string? kind, int limit)
    {
        var page = Discover(query, kind, limit, 0, "auto");
        return new(page.TotalMatches, page.Hits.Select(h => h.Symbol).ToArray());
    }

    /// <summary>
    /// Returns scored matches with field-level evidence.
    /// </summary>
    public SearchPage Discover(string query, string? kind, int limit, int offset, string mode) =>
        _search.Find(this, query, kind, limit, offset, mode);

    /// <summary>
    /// Tiers: Id, then FullName, then Name. Tiers 2 and 3 prefer types over members.
    /// </summary>
    public IReadOnlyList<LibrarySymbol> ResolveSymbols(string name)
    {
        var key = name.Trim();
        if (ById(key) is { } exact) return [exact];
        var documented = SortById(_byDocumentation[key].Where(Visible));
        if (documented.Count > 0) return documented;

        var byFullName = PreferTypes(_byFullName[key].Where(Visible));
        return byFullName.Count > 0 ? byFullName : PreferTypes(_byName[key].Where(Visible));
    }

    /// <summary>
    /// Tiers: exact type Id, then FullName, then Name. The Id tier separates Foo from Foo&lt;T&gt;, which share a FullName.
    /// </summary>
    public IReadOnlyList<LibrarySymbol> ResolveTypes(string typeName)
    {
        if (ById(typeName.Trim()) is { IsType: true } exact) return [exact];
        var documented = SortById(_byDocumentation[typeName.Trim()].Where(s => s.IsType && Visible(s)));
        if (documented.Count > 0) return documented;

        var normalized = TypeNames.Normalize(typeName);
        var byFullName = SortById(_byFullName[normalized].Where(s => s.IsType && Visible(s)));
        return byFullName.Count > 0 ? byFullName : SortById(_byName[normalized].Where(s => s.IsType && Visible(s)));
    }

    /// <summary>
    /// Counts public types by namespace.
    /// </summary>
    public IReadOnlyList<NamespaceInfo> GetNamespaces() =>
        _symbols.Where(Visible)
            .Where(s => s.IsType)
            .GroupBy(s => s.Namespace, StringComparer.Ordinal)
            .Select(g => new NamespaceInfo(g.Key, g.Count()))
            .OrderBy(n => n.Namespace, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// Finds public types in one namespace.
    /// </summary>
    public IReadOnlyList<LibrarySymbol> GetTypesInNamespace(string namespaceName) =>
        _symbols.Where(Visible)
            .Where(s => s.IsType && s.Namespace.Equals(namespaceName.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// Lists members declared directly on the requested type.
    /// </summary>
    public IReadOnlyList<LibrarySymbol> GetDeclaredMembers(string typeId) =>
        _membersByTypeId[typeId].Where(Visible)
            .OrderBy(s => s.Kind, StringComparer.Ordinal)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// Resolves a qualified type within this snapshot.
    /// </summary>
    public LibrarySymbol? FindTypeByFullName(string fullName) =>
        _byFullName[fullName].Where(s => s.IsType && s.FullName == fullName && Visible(s)).Take(2).ToArray() is [var one] ? one : null;

    /// <summary>
    /// Matches receiver keys against the indexed type hierarchy.
    /// </summary>
    public ExtensionSearchResult FindExtensionMethods(string typeName)
    {
        var extensions = _symbols.Where(s => s.IsExtension && Visible(s)).ToArray();
        var generic = extensions
            .Where(s => s.IsGenericReceiver)
            .OrderBy(s => s.Name, StringComparer.Ordinal)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToArray();

        var types = ResolveTypes(typeName);
        if (types.Count > 1)
            return new ExtensionSearchResult(null, types, [], generic);

        if (types.Count == 1)
        {
            var type = types[0];
            var keys = new[] { type.FullName }
                .Concat(type.BaseTypes)
                .Concat(type.Interfaces)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var matches = extensions
                .Where(e => e.ReceiverTypeKey is not null && keys.Contains(e.ReceiverTypeKey) &&
                    (e.ReceiverId is null || e.ReceiverId == type.Id || type.AncestorIds.Contains(e.ReceiverId)))
                .OrderBy(e => keys.IndexOf(e.ReceiverTypeKey!))
                .ThenBy(e => e.Name, StringComparer.Ordinal)
                .ThenBy(e => e.Id, StringComparer.Ordinal)
                .Select(e => new ExtensionMatch(e.ReceiverTypeKey!, e))
                .ToArray();
            return new ExtensionSearchResult(type, [], matches, generic);
        }

        var name = TypeNames.Normalize(typeName);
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

    /// <summary>
    /// Collects members and any requested inherited declarations.
    /// </summary>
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
                var ancestor = type.AncestorIds.Count == 0 ? FindTypeByFullName(ancestorName) :
                    type.AncestorIds.Select(ById).FirstOrDefault(a => a?.FullName == ancestorName);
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

    /// <summary>
    /// Tests a declaration against the optional kind filter.
    /// </summary>
    internal static bool MatchesKind(LibrarySymbol symbol, string? kind)
    {
        if (string.IsNullOrWhiteSpace(kind))
            return true;

        return kind.Trim().Equals("Type", StringComparison.OrdinalIgnoreCase)
            ? symbol.IsType
            : symbol.Kind.Equals(kind.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Prefers type declarations when a name also matches members.
    /// </summary>
    private static IReadOnlyList<LibrarySymbol> PreferTypes(IEnumerable<LibrarySymbol> matches)
    {
        var all = SortById(matches);
        var types = all.Where(s => s.IsType).ToArray();
        return types.Length > 0 ? types : all;
    }

    /// <summary>
    /// Orders candidates by documentation identifier.
    /// </summary>
    private static IReadOnlyList<LibrarySymbol> SortById(IEnumerable<LibrarySymbol> symbols) =>
        symbols.OrderBy(s => s.Id, StringComparer.Ordinal).ToArray();

    /// <summary>
    /// Kind, name and the parameter part of the Id: an override has the same key as its base member.
    /// </summary>
    private static string MemberKey(LibrarySymbol member)
    {
        var paren = member.Id.IndexOf('(');
        return member.Kind + ":" + member.Name + (paren < 0 ? "" : member.Id[paren..]);
    }
}
