using System.Security;
using System.Xml;
using System.Xml.Linq;
using Library.MCP.DataModels;

namespace Library.MCP.Indexing;

internal sealed record XamlInstance(SymbolIdentity Type, string Project, string File, int Line, string Tag,
    string Prefix, IReadOnlyDictionary<string, string> Namespaces, HashSet<string> Attributes, string[] Bindings)
{
    internal static XamlInstance From(SymbolIdentity id, UsageDocument document, XamlDocument snapshot,
        XElement element, string[] bindings)
    {
        var location = (IXmlLineInfo)element;
        var start = snapshot.LineStart(location.LineNumber) + location.LinePosition - 2;
        var tag = snapshot.Text[start..XamlExtractor.EndOfTag(snapshot.Text, start)];
        var colon = tag.IndexOfAny([':', ' ', '\t', '\r', '\n', '/', '>'], 1);
        var prefix = colon > 0 && tag[colon] == ':' ? tag[1..colon] : "";
        var namespaces = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var a in element.AncestorsAndSelf().SelectMany(e => e.Attributes().Where(a => a.IsNamespaceDeclaration)))
        {
            var value = a.Value;
            if (value.StartsWith("clr-namespace:", StringComparison.Ordinal) && !value.Contains(';'))
                value += ";assembly=" + document.Project;
            namespaces.TryAdd(a.Name.LocalName == "xmlns" ? "" : a.Name.LocalName, value);
        }
        return new(id, document.Project, document.FilePath, location.LineNumber, tag, prefix, namespaces,
            element.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => a.Name.Namespace == XNamespace.None || a.Name.LocalName.Contains('.')
                ? a.Name.LocalName : element.GetPrefixOfNamespace(a.Name.Namespace) + ":" + a.Name.LocalName).ToHashSet(StringComparer.Ordinal),
            bindings);
    }
}

internal sealed record BindingProperty(string Name, string Basis, string Project, string? FilePath, int? Line,
    int? Instances = null, int? Files = null);

internal sealed class XamlExamples(IEnumerable<XamlInstance> instances)
{
    private readonly ILookup<SymbolIdentity, XamlInstance> _byType = instances.OrderBy(i => i.Project, StringComparer.Ordinal)
        .ThenBy(i => i.File, StringComparer.Ordinal).ThenBy(i => i.Line).ToLookup(i => i.Type);

    internal BindingProperty? Primary(LibraryIndex index, LibrarySymbol type)
    {
        var lineage = type.BaseTypes.Select(index.FindTypeByFullName).OfType<LibrarySymbol>().Prepend(type).ToArray();
        var declared = lineage.FirstOrDefault(t => t.DefaultBindingProperty is not null);
        if (declared?.DefaultBindingProperty is { } name && lineage.SelectMany(t => index.GetDeclaredMembers(t.Id))
            .Any(m => m.Name == name && m.HasPublicSetter))
            return new(name, "DefaultBindingPropertyAttribute", declared.Project,
                declared.FilePath is null ? null : index.RelativePath(declared.Project, declared.FilePath), declared.StartLine);

        var ranked = _byType[type.Identity].SelectMany(i => i.Bindings.Select(b => (Name: b, Instance: i)))
            .GroupBy(b => b.Name, StringComparer.Ordinal).OrderByDescending(g => g.Count()).Take(2).ToArray();
        if (ranked.Length == 0 || ranked.Length == 2 && ranked[0].Count() == ranked[1].Count()) return null;
        var lead = ranked[0];
        var files = lead.Select(b => b.Instance.File).Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Count();
        if (files < 2) return null;
        var first = lead.First().Instance;
        return new(lead.Key, "observed bindings", first.Project, index.RelativePath(first.Project, first.File),
            first.Line, lead.Count(), files);
    }

    internal object Describe(LibraryIndex index, LibrarySymbol type, string[] requested)
    {
        var primary = Primary(index, type);
        var example = _byType[type.Identity].OrderByDescending(i => requested.Count(i.Attributes.Contains))
            .ThenByDescending(i => primary is not null && i.Bindings.Contains(primary.Name))
            .ThenBy(i => i.Tag.Length).FirstOrDefault();
        string Declaration(string prefix, string uri) =>
            (prefix.Length == 0 ? "xmlns" : "xmlns:" + prefix) + "=\"" + SecurityElement.Escape(uri) + "\"";
        var xmlns = example is not null && example.Namespaces.TryGetValue(example.Prefix, out var uri)
            ? Declaration(example.Prefix, uri) : type.IsWpfType ? Declaration("cc", $"clr-namespace:{type.Namespace};assembly={type.Project}") : null;
        return new
        {
            type.Id, type.FullName, clrNamespace = type.Namespace, assemblyName = type.Project, xmlns,
            primaryBindingProperty = primary,
            example = example is null ? null : new
            {
                snippet = example.Tag, example.Project, filePath = index.RelativePath(example.Project, example.File), example.Line,
                namespaceDeclarations = example.Namespaces.Where(p => p.Key.Length == 0 || p.Key == example.Prefix ||
                    example.Tag.Contains(p.Key + ":", StringComparison.Ordinal))
                    .Select(p => Declaration(p.Key, p.Value)),
            },
            missingProperties = requested.Where(p => example?.Attributes.Contains(p) != true),
        };
    }
}
