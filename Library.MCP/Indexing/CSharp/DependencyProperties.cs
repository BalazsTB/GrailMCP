using System.Text.Json.Serialization;
using Library.MCP.DataModels;

namespace Library.MCP.Indexing;

internal sealed record EvidenceLocation(string FilePath, int Line, string Expression, string? Project = null);
internal sealed record CallbackInfo(string Expression, string? Method, string? Summary, string FilePath, int Line,
    string? Status = null, string? Project = null);
internal sealed record DefaultFact(bool Known, object? Value, string? Expression = null);
internal sealed record MetadataValues(DefaultFact? Default = null, bool? TwoWay = false,
    bool? NotBindable = false, CallbackInfo? Coerce = null, bool UnknownMerge = false)
{
    internal MetadataValues Merge(MetadataValues local) => local.UnknownMerge ? local : new(local.Default ?? Default,
        TwoWay | local.TwoWay, NotBindable | local.NotBindable, local.Coerce ?? Coerce);
}

internal sealed record Registration(string? Name, SymbolIdentity? Owner, string? ValueType,
    bool? ReadOnly, bool Attached, DefaultFact TypeDefault, MetadataValues Metadata,
    CallbackInfo? Validate, EvidenceLocation Source);
internal sealed record MetadataChange(SymbolIdentity Field, SymbolIdentity Owner, MetadataValues Values, EvidenceLocation Source);
internal sealed record ReferencedProperty(SymbolIdentity Field, string FieldName, string? WrapperName);

// Collected across all selected compilations before resolving field aliases and owner overrides.
internal sealed class WpfEvidence
{
    internal Dictionary<SymbolIdentity, Registration> Registrations { get; } = [];
    internal Dictionary<SymbolIdentity, SymbolIdentity> Aliases { get; } = [];
    internal List<MetadataChange> Changes { get; } = [];
    internal Dictionary<SymbolIdentity, ReferencedProperty> ReferencedFields { get; } = [];
    internal HashSet<(SymbolIdentity Owner, string Name, SymbolIdentity Member)> Names { get; } = [];
}

internal sealed record DependencyPropertyDetails(
    string? Name, string TargetType, string? RegisteredOwner, string? ValueType, bool? IsReadOnly,
    bool DefaultValueKnown, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] object? DefaultValue,
    string? DefaultValueExpression,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? BindsTwoWayByDefault,
    string? BindingAdvice, CallbackInfo? Coercion, CallbackInfo? Validation,
    IReadOnlyList<EvidenceLocation> Sources);

internal sealed class DependencyProperties
{
    private readonly WpfEvidence _evidence;
    private readonly Dictionary<SymbolIdentity, SymbolIdentity> _canonical = [];
    private readonly ILookup<SymbolIdentity, MetadataChange> _changes;
    private readonly ILookup<(SymbolIdentity Owner, string Name), LibrarySymbol> _byName;
    private readonly HashSet<SymbolIdentity> _properties;
    private readonly ILookup<SymbolIdentity, ReferencedProperty> _externalOverrides;

    internal DependencyProperties(WpfEvidence evidence, IReadOnlyDictionary<SymbolIdentity, LibrarySymbol> symbols)
    {
        _evidence = evidence;
        foreach (var alias in evidence.Aliases.Keys)
        {
            var field = alias;
            var seen = new HashSet<SymbolIdentity>();
            while (evidence.Aliases.TryGetValue(field, out var next) && seen.Add(field))
                field = next;
            _canonical[alias] = field;
        }
        _changes = evidence.Changes.ToLookup(change => Canonical(change.Field));
        _properties = evidence.Registrations.Keys.Concat(_changes.Select(g => g.Key)).ToHashSet();
        _externalOverrides = evidence.Changes.Where(c => !symbols.ContainsKey(c.Field) && evidence.ReferencedFields.ContainsKey(c.Field))
            .ToLookup(c => c.Owner, c => evidence.ReferencedFields[c.Field]);
        _byName = evidence.Names.Where(n => symbols.ContainsKey(n.Member))
            .ToLookup(n => (n.Owner, n.Name), n => symbols[n.Member]);
    }

    internal SymbolIdentity Canonical(SymbolIdentity symbol) => _canonical.GetValueOrDefault(symbol, symbol);
    internal bool Contains(SymbolIdentity symbol) => _properties.Contains(Canonical(symbol));
    internal bool IsReadOnly(SymbolIdentity member) => _evidence.Registrations.GetValueOrDefault(Canonical(member))?.ReadOnly == true;
    internal bool IsAttached(SymbolIdentity member) => _evidence.Registrations.GetValueOrDefault(Canonical(member))?.Attached == true;

    internal IEnumerable<ReferencedProperty> ExternalOverrides(LibrarySymbol target, string name) =>
        target.BaseTypeIdentities.Prepend(target.Identity).SelectMany(t => _externalOverrides[t])
            .DistinctBy(p => p.Field)
            .Where(p => name == p.Field.Id || name == p.FieldName || name == p.WrapperName);

    internal IReadOnlyList<LibrarySymbol> Named(SymbolIdentity owner, string name)
    {
        var members = _byName[(owner, name)];
        return members.GroupBy(m => Canonical(m.Identity)).Select(group => group
            .OrderBy(m => m.Kind switch { "Property" => 0, "Field" => 1, _ => 2 })
            .ThenBy(m => m.Id, StringComparer.Ordinal).First()).ToArray();
    }

    internal DependencyPropertyDetails? Describe(SymbolIdentity member, LibrarySymbol target)
    {
        var field = Canonical(member);
        if (!_properties.Contains(field))
            return null;
        _evidence.Registrations.TryGetValue(field, out var registration);
        var lineage = target.BaseTypeIdentities.Reverse().Append(target.Identity).ToArray();
        var sources = new List<EvidenceLocation>();
        var changes = _changes[field].ToLookup(c => c.Owner);
        if (registration is { Attached: false, Owner: { } registeringType } && !lineage.Contains(registeringType)
            && !lineage.Any(changes.Contains))
            return null;
        MetadataValues values;
        if (registration is null)
            values = new(null, null, null);
        else
        {
            sources.Add(registration.Source);
            // Register applies framework flags to its owner. RegisterAttached supplies shared metadata.
            var registered = registration.Metadata;
            values = new(registered.Default ?? registration.TypeDefault);
            if (registration.Attached)
                values = values.Merge(registered);
        }
        foreach (var owner in lineage)
        {
            if (registration is { Attached: false } && registration.Owner == owner)
                values = values.Merge(registration.Metadata);
            foreach (var change in changes[owner])
            {
                values = values.Merge(change.Values);
                sources.Add(change.Source);
            }
        }
        string? advice = (registration?.ReadOnly, values.NotBindable, values.TwoWay) switch
        {
            (true, _, _) => "This read-only property cannot be a two-way binding target.",
            (_, true, _) => "The target metadata disables data binding.",
            (false, false, true) => "Mode=TwoWay can be omitted for two-way updates.",
            (false, false, false) => "Set Mode=TwoWay for two-way updates.",
            _ => null,
        };
        return new(registration?.Name ?? _evidence.ReferencedFields.GetValueOrDefault(field)?.WrapperName, target.FullName, registration?.Owner?.Id[2..],
            registration?.ValueType, registration?.ReadOnly, values.Default?.Known == true,
            values.Default?.Value, values.Default?.Expression, values.TwoWay, advice, values.Coerce,
            registration?.Validate, sources);
    }
}
