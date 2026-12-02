using System.Xml;
using System.Xml.Linq;
using Library.MCP.DataModels;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Library.MCP.Indexing;

internal sealed class XamlUsageReader
{
    private readonly Compilation _compilation;
    private readonly IReadOnlyDictionary<SymbolIdentity, LibrarySymbol> _symbols;
    private readonly DependencyProperties _properties;
    private readonly Dictionary<string, IAssemblySymbol> _assemblies;
    private readonly ILookup<string, (IAssemblySymbol Assembly, string Namespace)> _mappings;
    private readonly Dictionary<(string Uri, string Name), INamedTypeSymbol?> _types = [];
    private static readonly XNamespace Wpf = XamlExtractor.Wpf;
    private static readonly XNamespace Xaml = XamlExtractor.Xaml;

    internal XamlUsageReader(Compilation compilation, IReadOnlyDictionary<SymbolIdentity, LibrarySymbol> symbols,
        DependencyProperties properties)
    {
        _compilation = compilation;
        _symbols = symbols;
        _properties = properties;
        _assemblies = compilation.SourceModule.ReferencedAssemblySymbols.Prepend(compilation.Assembly)
            .DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        var mappings = new List<(string Uri, IAssemblySymbol Assembly, string Namespace)>();
        foreach (var assembly in _assemblies.Values)
        foreach (var attr in assembly.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() != "System.Windows.Markup.XmlnsDefinitionAttribute"
                || attr.ConstructorArguments.Length != 2 || attr.ConstructorArguments[0].Value is not string uri
                || attr.ConstructorArguments[1].Value is not string ns)
                continue;
            var target = attr.NamedArguments.FirstOrDefault(a => a.Key == "AssemblyName").Value.Value as string;
            if (_assemblies.TryGetValue(target ?? assembly.Name, out var defining))
                mappings.Add((uri, defining, ns));
        }
        _mappings = mappings.ToLookup(m => m.Uri, m => (m.Assembly, m.Namespace), StringComparer.Ordinal);
    }

    internal IReadOnlyList<UsageLocation> Read(XamlFile file, XamlDocument snapshot, CancellationToken token,
        List<XamlInstance>? instances = null)
    {
        using var reader = XmlReader.Create(new StringReader(snapshot.Text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var root = XDocument.Load(reader, LoadOptions.SetLineInfo).Root!;
        var document = new UsageDocument(_compilation.Assembly.Name, "xaml", file.FilePath, SourceText.From(snapshot.Text));
        var hits = new List<UsageLocation>();

        void Hit(SymbolIdentity? symbol, XObject node, string? valueToken = null)
        {
            if (symbol is not { } id || !_symbols.ContainsKey(id)) return;
            var line = (IXmlLineInfo)node;
            var offset = snapshot.LineStart(line.LineNumber) + line.LinePosition - 1;
            if (node is XAttribute && !string.IsNullOrEmpty(valueToken))
                offset = ValueOffset(snapshot.Text, offset, valueToken);
            hits.Add(new(id, document, offset));
        }

        INamedTypeSymbol? ElementType(XElement element)
        {
            if (element == root && element.Attribute(Xaml + "Class") is { } xClass
                && _compilation.Assembly.GetTypeByMetadataName(xClass.Value) is { } backing)
                return backing;
            return Resolve(element.Name.NamespaceName, element.Name.LocalName);
        }

        string? RuntimeName(XElement element)
        {
            if (element.Attribute(Xaml + "Name") is { } xName) return xName.Value;
            if (element.Attribute("Name") is not { } name) return null;
            for (var type = ElementType(element); type is not null; type = type.BaseType)
            {
                var attribute = type.GetAttributes().FirstOrDefault(a =>
                    a.AttributeClass?.ToDisplayString() == "System.Windows.Markup.RuntimeNamePropertyAttribute");
                if (attribute is not null)
                    return attribute.ConstructorArguments.FirstOrDefault().Value as string == "Name" ? name.Value : null;
            }
            return null;
        }

        var named = root.DescendantsAndSelf().Select(e => (Element: e, Name: RuntimeName(e)))
            .Where(n => n.Name is not null).ToLookup(n => (Scope(n.Element), n.Name), n => n.Element);

        INamedTypeSymbol? NamedType(XElement element, string? name)
        {
            var matches = named[(Scope(element), name)].Take(2).ToArray();
            return matches.Length == 1 ? ElementType(matches[0]) : null;
        }

        INamedTypeSymbol? TargetOf(XElement element, bool templateOnly = false)
        {
            var style = element.AncestorsAndSelf().FirstOrDefault(e => IsTemplate(e)
                || (!templateOnly && e.Name == Wpf + "Style"));
            return style is null ? null : TypeValue(style, (string?)style.Attribute("TargetType"));
        }

        void Member(XElement element, string name, INamedTypeSymbol? owner, XObject node)
        {
            var dot = name.LastIndexOf('.');
            if (dot >= 0)
            {
                owner = QNameType(element, name[..dot]);
                Hit(SymbolExtractor.Identity(owner), node, name[..dot]);
                name = name[(dot + 1)..];
            }
            Hit(Property(owner, name).Id, node, name);
        }

        void Extension(XElement element, MarkupExtension markup, XAttribute attribute, INamedTypeSymbol? self)
        {
            var name = QName(element, markup.Name);
            if (name == (Xaml.NamespaceName, "Type"))
            {
                var typeName = markup.Get("TypeName") ?? markup.Get(null);
                Hit(SymbolExtractor.Identity(QNameType(element, typeName)), attribute, typeName);
            }
            if (name == (Wpf.NamespaceName, "TemplateBinding") && (markup.Get("Property") ?? markup.Get(null)) is { } property)
                Member(element, property, TargetOf(element, true), attribute);
            if (name == (Wpf.NamespaceName, "Binding"))
            {
                var relative = MarkupExtension.Parse(markup.Get("RelativeSource"));
                var mode = relative is not null && QName(element, relative.Name) == (Wpf.NamespaceName, "RelativeSource")
                    ? relative.Get("Mode") ?? relative.Get(null) : null;
                var source = mode switch
                {
                    "Self" => self,
                    "TemplatedParent" => TargetOf(element, true),
                    _ => NamedType(element, markup.Get("ElementName")),
                };
                var path = markup.Get("Path") ?? markup.Get(null);
                if (source is not null && path is not null)
                {
                    foreach (var segment in path.Split('.'))
                    {
                        var match = Property(source, segment);
                        Hit(match.Id, attribute, segment);
                        source = match.ValueType;
                        if (source is null) break;
                    }
                }
            }
            foreach (var arg in markup.Arguments)
                if (MarkupExtension.Parse(arg.Value) is { } nested)
                    Extension(element, nested, attribute, self);
        }

        foreach (var element in root.DescendantsAndSelf())
        {
            token.ThrowIfCancellationRequested();
            var self = ElementType(element);
            var dot = element.Name.LocalName.LastIndexOf('.');
            if (dot >= 0)
            {
                var owner = Resolve(element.Name.NamespaceName, element.Name.LocalName[..dot]);
                Hit(SymbolExtractor.Identity(owner), element);
                Hit(Property(owner, element.Name.LocalName[(dot + 1)..]).Id, element);
            }
            else
            {
                var elementId = SymbolExtractor.Identity(Resolve(element.Name.NamespaceName, element.Name.LocalName));
                Hit(elementId, element);
                if (instances is not null && elementId is { } id && _symbols.ContainsKey(id)
                    && element.Attribute(Xaml + "Class") is null)
                {
                    var bindings = element.Attributes().Where(a => a.Name.Namespace == XNamespace.None
                        && MarkupExtension.Parse(a.Value) is { } markup && QName(element, markup.Name) == (Wpf.NamespaceName, "Binding")
                        && Property(self, a.Name.LocalName).Id is { } prop && _symbols.GetValueOrDefault(prop)?.HasPublicSetter == true)
                        .Select(a => a.Name.LocalName).ToArray();
                    instances.Add(XamlInstance.From(id, document, snapshot, element, bindings));
                }
            }
            foreach (var attribute in element.Attributes())
            {
                if (attribute.IsNamespaceDeclaration) continue;
                if (attribute.Name.Namespace == Xaml)
                {
                    if (attribute.Name.LocalName == "Key" && MarkupExtension.Parse(attribute.Value) is { } key)
                        Extension(element, key, attribute, self);
                    continue;
                }
                var local = attribute.Name.LocalName;
                var split = local.LastIndexOf('.');
                if (split >= 0)
                {
                    var ns = attribute.Name.Namespace == XNamespace.None ? element.GetDefaultNamespace() : attribute.Name.Namespace;
                    var owner = Resolve(ns.NamespaceName, local[..split]);
                    Hit(SymbolExtractor.Identity(owner), attribute);
                    Hit(Property(owner, local[(split + 1)..]).Id, attribute);
                }
                else if (attribute.Name.Namespace == XNamespace.None)
                    Hit(Property(self, local).Id, attribute);
                if (attribute.Name.Namespace != XNamespace.None && split < 0) continue;
                if (element.Name.Namespace == Wpf && local == "Property"
                    && element.Name.LocalName is "Setter" or "Trigger" or "Condition")
                {
                    var targetName = (string?)element.Attribute("TargetName") ?? (string?)element.Attribute("SourceName");
                    Member(element, attribute.Value.Trim(), targetName is null ? TargetOf(element) : NamedType(element, targetName), attribute);
                }
                if (MarkupExtension.Parse(attribute.Value) is { } markup)
                    Extension(element, markup, attribute, self);
                else if (element.Name.Namespace == Wpf && (local == "TargetType" && (IsTemplate(element) || element.Name.LocalName == "Style")
                    || local == "DataType" && IsTemplate(element)))
                    Hit(SymbolExtractor.Identity(QNameType(element, attribute.Value)), attribute, attribute.Value.Trim());
            }
        }
        return hits;
    }

    private (SymbolIdentity? Id, INamedTypeSymbol? ValueType) Property(INamedTypeSymbol? type, string name)
    {
        for (; type is not null; type = type.BaseType)
        {
            var members = type.GetMembers(name);
            if (members.Length != 0)
            {
                var property = members.OfType<IPropertySymbol>().FirstOrDefault(p => !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public);
                return (SymbolExtractor.Identity(property), property?.Type as INamedTypeSymbol);
            }
            if (SymbolExtractor.Identity(type) is { } owner && _properties.Named(owner, name) is [var attached])
                return (attached.Identity, null);
        }
        return default;
    }

    private static bool IsTemplate(XElement e) => e.Name.Namespace == Wpf
        && e.Name.LocalName is "ControlTemplate" or "DataTemplate" or "HierarchicalDataTemplate" or "ItemsPanelTemplate";
    private static XElement Scope(XElement e) => e.AncestorsAndSelf().First(a => a.Parent is null || IsTemplate(a)
        || a.Name == Wpf + "Style" || a.Name == Wpf + "ResourceDictionary" || a.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal));

    private INamedTypeSymbol? TypeValue(XElement element, string? value)
    {
        var markup = MarkupExtension.Parse(value);
        if (markup is null) return QNameType(element, value);
        return QName(element, markup.Name) == (Xaml.NamespaceName, "Type") ? QNameType(element, markup.Get("TypeName") ?? markup.Get(null)) : null;
    }

    private static (string Uri, string Name)? QName(XElement scope, string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        var colon = text.IndexOf(':');
        var local = text[(colon + 1)..];
        if (colon == 0 || local.Length == 0 || local.Any(c => !(char.IsLetterOrDigit(c) || c is '_' or '.' or '+' or '-'))) return null;
        var ns = colon < 0 ? scope.GetDefaultNamespace() : scope.GetNamespaceOfPrefix(text[..colon]);
        return ns is null ? null : (ns.NamespaceName, local);
    }

    private INamedTypeSymbol? QNameType(XElement scope, string? value)
    {
        var name = QName(scope, value);
        return name is { } q ? Resolve(q.Uri, q.Name) : null;
    }

    // XML normalizes whitespace and entities in attribute values. Retain the attribute's location
    // when its decoded token has no literal spelling in the original snapshot.
    private static int ValueOffset(string text, int attribute, string token)
    {
        var equals = text.IndexOf('=', attribute);
        var quote = equals + 1;
        while (char.IsWhiteSpace(text[quote])) quote++;
        var end = text.IndexOf(text[quote], quote + 1);
        var match = text.IndexOf(token, quote + 1, end - quote - 1, StringComparison.Ordinal);
        return match < 0 ? attribute : match;
    }

    private INamedTypeSymbol? Resolve(string uri, string name)
    {
        if (_types.TryGetValue((uri, name), out var cached)) return cached;
        IEnumerable<(IAssemblySymbol Assembly, string Namespace)> mappings;
        if (uri.StartsWith("clr-namespace:", StringComparison.Ordinal))
        {
            var parts = uri["clr-namespace:".Length..].Split(';');
            var assembly = parts.Length == 1 || parts is [_, "assembly="] ? _compilation.Assembly
                : parts is [_, var token] && token.StartsWith("assembly=", StringComparison.Ordinal)
                    ? _assemblies.GetValueOrDefault(token["assembly=".Length..].Split(',')[0].Trim()) : null;
            mappings = assembly is null ? [] : [(assembly, parts[0])];
        }
        else mappings = _mappings[uri];
        var types = mappings.Select(m => m.Assembly.GetTypeByMetadataName(m.Namespace.Length == 0 ? name : m.Namespace + "." + name))
            .OfType<INamedTypeSymbol>().Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).Take(2).ToArray();
        return _types[(uri, name)] = types.Length == 1 ? types[0] : null;
    }
}
