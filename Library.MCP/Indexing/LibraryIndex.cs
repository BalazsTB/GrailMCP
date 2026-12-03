using Library.MCP.DataModels;

namespace Library.MCP.Indexing;

public sealed record SearchResult(int TotalMatches, IReadOnlyList<LibraryEntry> Results);

/// <summary>The immutable startup index. C# relationship queries use only Roslyn symbols.</summary>
public sealed partial class LibraryIndex : IDisposable
{
    private readonly Dictionary<string, LibraryEntry> _byId;
    private readonly ILookup<string, LibraryEntry> _xamlByName;
    private readonly ILookup<string, LibrarySymbol> _relativeNames;
    private readonly DependencyProperties _properties;
    private readonly UsageIndex _usages;
    private readonly Dictionary<string, LibrarySymbol[]> _searchMembers;
    private readonly SearchDocument[] _search;
    private readonly SqliteCatalogSearch? _sqlite;
    private readonly IReadOnlyDictionary<string, string> _projectRoots;
    private readonly ILookup<string, string> _fileProjects;
    private readonly ExternalReceivers _external;
    internal XamlExamples Examples { get; }
    internal ContextCatalog Context { get; }
    internal ContextSymbolLinks ContextLinks { get; }
    internal ContextSearch ContextSearch { get; }
    public IReadOnlyList<LibraryEntry> Entries { get; }

    public LibraryIndex(IEnumerable<LibrarySymbol> symbols, IEnumerable<LibraryEntry>? xaml = null)
        : this(symbols, xaml, new DependencyProperties(new(), new Dictionary<SymbolIdentity, LibrarySymbol>()), []) { }

    internal LibraryIndex(IEnumerable<LibrarySymbol> symbols, IEnumerable<LibraryEntry>? xaml,
        DependencyProperties properties, IEnumerable<UsageLocation> usages, IReadOnlyList<LoadedProject>? projects = null,
        IReadOnlyList<XamlInstance>? instances = null, bool useSqlite = false, ContextCatalog? context = null,
        Action<string>? warn = null)
    {
        _symbols = symbols.DistinctBy(s => s.Id, StringComparer.Ordinal).ToArray();
        _byFullName = _symbols.ToLookup(s => s.FullName, StringComparer.OrdinalIgnoreCase);
        _byName = _symbols.ToLookup(s => s.Name, StringComparer.OrdinalIgnoreCase);
        _relativeNames = _symbols.ToLookup(s => s.Namespace.Length == 0 ? s.FullName : s.FullName[(s.Namespace.Length + 1)..],
            StringComparer.OrdinalIgnoreCase);
        _properties = properties;
        _projectRoots = (projects ?? []).Where(p => p.DirectoryPath is not null)
            .ToDictionary(p => p.AssemblyName, p => p.DirectoryPath!);
        _fileProjects = (projects ?? []).SelectMany(p => p.Compilation?.SyntaxTrees.Select(t => (t.FilePath, p.AssemblyName)) ?? [])
            .ToLookup(x => x.FilePath, x => x.AssemblyName, StringComparer.OrdinalIgnoreCase);
        _external = new(projects ?? []);
        Examples = new(instances ?? []);
        _usages = new(usages, properties);
        _typesByFullName = _symbols.Where(s => s.IsType).ToLookup(s => s.FullName, StringComparer.Ordinal);
        _membersByTypeId = _symbols.Where(s => !s.IsType && s.ContainingTypeId is not null)
            .ToLookup(s => s.ContainingTypeId!, StringComparer.Ordinal);
        _declarations = _symbols.SelectMany(s => s.SourceMembers).DistinctBy(d => d.Id).ToDictionary(d => d.Id);
        _extensionReceiverTypes = _symbols.Where(s => s.IsExtension && s.ReceiverTypeKey is not null)
            .Select(s => s.ReceiverTypeKey!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        var resources = (xaml ?? []).DistinctBy(e => e.Id, StringComparer.Ordinal).OrderBy(e => e.Id, StringComparer.Ordinal).ToArray();
        Entries = _symbols.Select(LibraryEntry.FromCSharp).Concat(resources).ToArray();
        _byId = Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        _xamlByName = resources.SelectMany(e => XamlNames(e).Distinct(StringComparer.Ordinal)
                .Select(name => (name, entry: e)))
            .ToLookup(pair => pair.name, pair => pair.entry, StringComparer.Ordinal);
        _searchMembers = _symbols.Where(s => s.IsType).ToDictionary(s => s.Id, PublicSearchMembers);
        _search = Entries.Select(BuildSearchDocument).ToArray();
        Context = context ?? ContextCatalog.Empty;
        ContextLinks = new(Context.Notes, _symbols, warn);
        _sqlite = useSqlite ? new(_search) : null;
        try
        {
            ContextSearch = new(Context.Notes, _sqlite);
        }
        catch
        {
            _sqlite?.Dispose();
            throw;
        }
    }

    internal string RelativePath(string project, string path) =>
        _projectRoots.TryGetValue(project, out var root) && Path.IsPathFullyQualified(path)
            ? Path.GetRelativePath(root, path).Replace('\\', '/') : path;

    internal string? Obsolete(LibraryEntry entry) => entry.Details switch
    {
        LibrarySymbol { ObsoleteMessage: { } message } => message,
        LibrarySymbol { ContainingTypeId: { } owner } => (_byId.GetValueOrDefault(owner)?.Details as LibrarySymbol)?.ObsoleteMessage,
        XamlDetails => ViewClass(entry)?.ObsoleteMessage,
        _ => null,
    };

    private LibrarySymbol[] PublicSearchMembers(LibrarySymbol type)
    {
        var members = GetTypeMembers(type, includeInherited: true);
        return members.Declared.Concat(members.Inherited.SelectMany(group => group.Members))
            .Where(m => m.Accessibility == "Public" && m.Kind is "Method" or "Property" or "Event").ToArray();
    }

    private SearchDocument BuildSearchDocument(LibraryEntry entry)
    {
        string signature, documentation, members = "";
        if (entry.Details is LibrarySymbol symbol)
        {
            signature = symbol.Signature;
            documentation = symbol.Summary + " " + symbol.SearchText;
            if (symbol.IsType)
            {
                // A word contributes once to the owner, even across many similar overloads.
                var evidence = string.Join(' ', _searchMembers[symbol.Id].Select(m => $"{m.Name} {m.Summary} {m.SearchText}"));
                members = string.Join(' ', SearchScorer.GetTerms(evidence));
            }
        }
        else
        {
            var xaml = (XamlDetails)entry.Details;
            signature = xaml.Signature;
            documentation = $"{xaml.LogicalPath} {xaml.ClassName} {xaml.Key}";
        }
        return new(entry, SearchScorer.ExpandIdentifiers(entry.Name), SearchScorer.ExpandIdentifiers(signature),
            SearchScorer.ExpandIdentifiers(documentation), members, Obsolete(entry));
    }

    public void Dispose() => _sqlite?.Dispose();

    private static IEnumerable<string> XamlNames(LibraryEntry entry)
    {
        yield return entry.Name;
        var details = (XamlDetails)entry.Details;
        if (details.DictionaryId is null)
            yield return details.LogicalPath;
        if (details.ClassName is not null)
            yield return details.ClassName;
    }

    public IReadOnlyList<LibraryEntry> ResolveSymbols(string name) => ResolveSymbols(name, forUsages: false);

    internal IReadOnlyList<LibraryEntry> ResolveSymbols(string name, bool forUsages)
    {
        var key = name.Trim();
        if (_byId.TryGetValue(key, out var exact))
            return [exact];

        var normalized = key.Replace('+', '.');
        if (normalized != key && _byId.TryGetValue(normalized, out var nestedId) && nestedId.Details is LibrarySymbol)
            return [nestedId];
        if (normalized.Contains('<') || normalized.Contains('`') || normalized.StartsWith("global::", StringComparison.Ordinal))
            normalized = TypeNames.Normalize(normalized);
        IReadOnlyList<LibrarySymbol> SelectMatches(IEnumerable<LibrarySymbol> candidates) =>
            forUsages ? SortById(candidates.Where(SupportsUsages)) : PreferTypes(candidates);
        var csharp = SelectMatches(_byFullName[normalized]);
        if (csharp.Count == 0 && normalized.Contains('.'))
            csharp = SelectMatches(_relativeNames[normalized]);
        if (csharp.Count == 0)
            csharp = SelectMatches(_byName[normalized]);
        if ((csharp.Count == 0 || forUsages) && QualifiedMember(normalized) is { } member)
            csharp = SelectMatches(csharp.Concat(member.Owners.SelectMany(owner => ResolveMember(owner, member.Name))).DistinctBy(s => s.Id));
        return csharp.Count > 0 ? csharp.Select(s => _byId[s.Id]).ToArray() : _xamlByName[key].ToArray();
    }

    private (IReadOnlyList<LibrarySymbol> Owners, string Name)? QualifiedMember(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot < 1 || name.Contains(':') ? null : (ResolveTypes(name[..dot]), name[(dot + 1)..]);
    }

    private IReadOnlyList<LibrarySymbol> ResolveMember(LibrarySymbol owner, string name)
    {
        if (owner.Kind == LibrarySymbolKinds.Interface && !_membersByTypeId[owner.Id].Any(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return GetTypeMembers(owner, includeInherited: true).Inherited.SelectMany(g => g.Members)
                .Where(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var type in new[] { owner }.Concat(owner.BaseTypes.Select(FindTypeByFullName).OfType<LibrarySymbol>()))
        {
            var matches = _membersByTypeId[type.Id].Where(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 0) return matches;
            var attached = _properties.Named(type.Identity, name);
            if (attached.Count != 0) return attached;
        }
        return [];
    }

    internal LibrarySymbol? ViewClass(LibraryEntry entry) =>
        entry is { Kind: "View", Details: XamlDetails { ClassName: { } name } }
            ? _typesByFullName[name].FirstOrDefault(t => t.Project == entry.Project) : null;

    internal IReadOnlyList<LibrarySymbol> QueryOwners(string name) => QualifiedMember(TypeNames.Normalize(name))?.Owners ?? [];

    internal DependencyPropertyDetails? DependencyProperty(LibrarySymbol member, LibrarySymbol? target)
    {
        if (target is null && member.ContainingTypeId is { } ownerId && _byId.TryGetValue(ownerId, out var owner))
            target = owner.Details as LibrarySymbol;
        return target is null ? null : _properties.Describe(member.Identity, target);
    }

    internal object[] ExternalOverrides(string name, LibrarySymbol target, bool compact)
    {
        var qualified = QualifiedMember(TypeNames.Normalize(name));
        var member = qualified?.Name ?? name;
        var targetLineage = target.BaseTypeIdentities.Prepend(target.Identity);
        var ownerMatches = qualified is null || qualified.Value.Owners.Any(o => targetLineage.Contains(o.Identity));
        return _properties.ExternalOverrides(target, member)
            .Where(p => ownerMatches || p.Field.Id[2..] == name || p.Field.Id[2..] == name + "Property").Select(p => (object)new
        {
            id = p.Field.Id, kind = "Field", name = p.FieldName, project = p.Field.Assembly,
            dependencyProperty = compact ? RelativeEvidence(_properties.Describe(p.Field, target), target.Project)
                : _properties.Describe(p.Field, target),
        }).ToArray();
    }

    internal bool IsDependencyProperty(LibrarySymbol symbol) => _properties.Contains(symbol.Identity);
    internal bool IsAttachedSetter(LibrarySymbol symbol) => symbol.AttachedPropertyName is not null &&
        (symbol.HasAttachedGetter || _properties.IsAttached(symbol.Identity));
    internal bool IsXamlSettable(LibrarySymbol member) => (member.HasPublicSetter || IsAttachedSetter(member))
        && !_properties.IsReadOnly(member.Identity);

    internal DependencyPropertyDetails? RelativeEvidence(DependencyPropertyDetails? details, string project)
    {
        if (details is null) return null;
        string Owner(string path) => _fileProjects[path].Contains(project) ? project : _fileProjects[path].FirstOrDefault() ?? project;
        CallbackInfo? Local(CallbackInfo? c) => c is null ? null : c with { Project = Owner(c.FilePath), FilePath = RelativePath(Owner(c.FilePath), c.FilePath) };
        return details with { Coercion = Local(details.Coercion), Validation = Local(details.Validation),
            Sources = details.Sources.Select(s => s with { Project = Owner(s.FilePath), FilePath = RelativePath(Owner(s.FilePath), s.FilePath) }).ToArray() };
    }
    internal bool SupportsUsages(LibrarySymbol symbol) => symbol.IsType || symbol.Kind is "Property" or "Method" || IsDependencyProperty(symbol);
    internal object FindUsages(LibrarySymbol symbol, string query, string? language, int limit)
    {
        // An attached property can be exposed only through accessors when its backing field is private.
        var attachedName = symbol.Kind == "Method" && IsDependencyProperty(symbol) && QualifiedMember(query) is { } member
            && !member.Name.Equals(symbol.Name, StringComparison.OrdinalIgnoreCase);
        var id = symbol.Kind == "Method" && !attachedName ? symbol.Identity : _properties.Canonical(symbol.Identity);
        return _usages.Find(id, language, limit, ContextLinks.For(symbol));
    }

    public SearchResult Search(string query, string? kind, int limit, string? project = null)
    {
        var filter = kind?.Trim();
        var projectName = project?.Trim();
        bool Accept(LibraryEntry e) => (string.IsNullOrEmpty(projectName) || e.Project.Equals(projectName, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrEmpty(filter)
            || e.Kind.Equals(filter, StringComparison.OrdinalIgnoreCase)
                || (filter.Equals("Type", StringComparison.OrdinalIgnoreCase) && e.Details is LibrarySymbol { IsType: true }));
        var key = query.Trim();
        if (_byId.TryGetValue(key, out var exact) && Accept(exact))
            return new(1, [exact]);
        var terms = SearchScorer.GetTerms(key);
        IEnumerable<(SearchDocument Document, double Score)> Weighted() =>
            _search.Select(d => (Document: d, Score: d.Score(terms)))
                .Where(x => x.Score > 0 || x.Document.Entry.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
        IEnumerable<(SearchDocument Document, double Score)> ranked = _sqlite is null || !SqliteCatalogSearch.CanRank(terms) ? Weighted() :
            _sqlite.Rank(terms).Select(h => (_search[h.Row], h.Score));
        var candidates = ranked.Where(x => Accept(x.Document.Entry)).ToArray();
        if (_sqlite is not null && candidates.Length == 0)
            candidates = Weighted().Where(x => Accept(x.Document.Entry)).ToArray();
        LibraryEntry Group(LibraryEntry entry) => string.IsNullOrEmpty(filter) && entry.Details is LibrarySymbol
            { Kind: "Constructor", ContainingTypeId: { } owner } ? _byId.GetValueOrDefault(owner, entry) : entry;
        var matches = candidates.Select(x => (Entry: Group(x.Document.Entry), Exact: x.Document.Entry.Name.Equals(key,
                x.Document.Entry.Details is XamlDetails ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase),
            Current: x.Document.Obsolete is null, Coverage: x.Document.Coverage(terms), x.Score))
            .OrderByDescending(x => x.Exact).ThenByDescending(x => x.Coverage)
            .ThenByDescending(x => x.Current).ThenByDescending(x => x.Score)
            .ThenBy(x => x.Entry.Details is LibrarySymbol { IsType: true } ? 0 : 1)
            .ThenBy(x => x.Entry.Name.Length)
            .ThenBy(x => x.Entry.Id, StringComparer.Ordinal)
            .Select(x => x.Entry)
            .DistinctBy(e => e.Id)
            .ToArray();
        return new(matches.Length, matches.Take(Math.Clamp(limit, 1, 50)).ToArray());
    }

    internal LibrarySymbol? MatchingMember(LibrarySymbol type, IReadOnlyList<string> terms)
    {
        if (!type.IsType) return null;
        var useful = terms.Where(t => !type.Signature.Contains(t, StringComparison.OrdinalIgnoreCase)
            && !type.Summary.Contains(t, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (useful.Length == 0) return null;
        return _searchMembers[type.Id]
            .Select(m => (Member: m, Score: useful.Sum(t => m.Name.Contains(t, StringComparison.OrdinalIgnoreCase) ? 2 :
                m.Summary.Contains(t, StringComparison.OrdinalIgnoreCase) || m.SearchText.Contains(t, StringComparison.OrdinalIgnoreCase) ? 1 : 0)))
            .Where(x => x.Score > 0).OrderByDescending(x => x.Score).ThenBy(x => x.Member.Id, StringComparer.Ordinal)
            .Select(x => x.Member).FirstOrDefault();
    }

}
