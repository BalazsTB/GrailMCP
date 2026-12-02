using System.Xml;
using Library.MCP.DataModels;

namespace Library.MCP.Indexing;

public static class XamlExtractor
{
    internal const string Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    internal const string Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    private sealed record Element(
        string Kind, string Name, string Selector, string ElementType, int Start,
        string? ClassName = null, string? Key = null, string? TargetType = null, string? DataType = null);

    internal static async Task<(IReadOnlyList<LibraryEntry> Entries, XamlDocument Document)> ReadAsync(string assembly, XamlFile file,
        CancellationToken cancellationToken)
    {
        using var stream = File.OpenRead(file.FilePath);
        // Read the XML encoding before taking the verbatim snapshot. A declaration can specify
        // a legacy encoding, and UTF-16 XML need not have a byte order mark.
        using var header = new XmlTextReader(stream) { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        header.Read();
        stream.Position = 0;
        using var reader = new StreamReader(stream, header.Encoding ?? System.Text.Encoding.UTF8);
        var document = new XamlDocument(await reader.ReadToEndAsync(cancellationToken));
        return (file.UsageOnly ? [] : Extract(assembly, file, document, cancellationToken), document);
    }

    public static IReadOnlyList<LibraryEntry> Extract(string assembly, XamlFile file, string text,
        CancellationToken cancellationToken = default) => Extract(assembly, file, new XamlDocument(text), cancellationToken);

    private static IReadOnlyList<LibraryEntry> Extract(string assembly, XamlFile file, XamlDocument document,
        CancellationToken cancellationToken)
    {
        var text = document.Text;
        var path = file.LogicalPath.Replace('\\', '/');
        var escapedPath = string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
        var escapedAssembly = Uri.EscapeDataString(assembly);
        var fileId = $"xaml:{escapedAssembly}/{escapedPath}#";
        var mergeUri = $"/{escapedAssembly};component/{escapedPath}";
        var entries = new List<LibraryEntry>();
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var position = (IXmlLineInfo)reader;
        Element? root = null, child = null;

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.Depth > 1 || reader.NodeType is not (XmlNodeType.Element or XmlNodeType.EndElement))
                continue;

            var nameOffset = document.LineStart(position.LineNumber) + position.LinePosition - 1;
            if (reader.NodeType == XmlNodeType.Element)
            {
                // XmlReader reports the first character of the name, after '<'.
                if (reader.Depth == 0)
                    root = ReadRoot(reader, path, nameOffset - 1);
                else
                    child = root?.Kind == "ResourceDictionary" ? ReadResource(reader, nameOffset - 1) : null;

                if (!reader.IsEmptyElement)
                    continue;
            }

            var element = reader.Depth == 0 ? root : child;
            if (element is null)
                continue;

            var end = EndOfTag(text, nameOffset);
            var location = new SourceSpan(file.FilePath, document.LineAt(element.Start), document.LineAt(end - 1));
            var dictionary = root?.Kind == "ResourceDictionary";
            var details = new XamlDetails(path, element.ElementType, element.ClassName, element.Key,
                element.TargetType, element.DataType, reader.Depth == 1 ? fileId + "dictionary" : null,
                dictionary ? mergeUri : null, document, element.Start, end);
            entries.Add(new(fileId + element.Selector, "Xaml", element.Kind, element.Name, assembly, location, details));
        }
        return entries;
    }

    private static Element? ReadRoot(XmlReader reader, string path, int start)
    {
        var className = reader.GetAttribute("Class", Xaml);
        var fileName = Path.GetFileNameWithoutExtension(path);
        if (reader.NamespaceURI == Wpf && reader.LocalName == "ResourceDictionary")
            return new("ResourceDictionary", fileName, "dictionary", reader.Name, start, className);

        if (reader.GetAttribute("ClassModifier", Xaml) is { } modifier
            && !modifier.Equals("public", StringComparison.OrdinalIgnoreCase))
            return null;
        if (reader.NamespaceURI == Wpf && reader.LocalName == "Application")
            return null;
        if (className is null && !(reader.NamespaceURI == Wpf && reader.LocalName is "UserControl" or "Window" or "Page" or "NavigationWindow"))
            return null;

        return new("View", className?.Split('.').Last() ?? fileName, "view", reader.Name, start, className);
    }

    private static Element? ReadResource(XmlReader reader, int start)
    {
        var kind = reader.NamespaceURI == Wpf ? reader.LocalName switch
        {
            "Style" => "Style",
            "DataTemplate" or "HierarchicalDataTemplate" => "DataTemplate",
            "ControlTemplate" => "ControlTemplate",
            _ => "Resource",
        } : "Resource";
        var key = reader.GetAttribute("Key", Xaml);
        var target = ReadType(reader, "TargetType");
        var data = ReadType(reader, "DataType");
        string name, selector;
        if (key is not null)
        {
            name = key;
            selector = "key=" + Uri.EscapeDataString(key);
        }
        else if (kind == "Style" && target is { } style)
        {
            name = style.Name;
            selector = "style=" + Uri.EscapeDataString(style.Identity);
        }
        else if (kind == "DataTemplate" && data is { } template)
        {
            name = template.Name;
            selector = "template=" + Uri.EscapeDataString(template.Identity);
        }
        else
        {
            return null;
        }
        return new(kind, name, selector, reader.Name, start, Key: key, TargetType: target?.Name, DataType: data?.Name);
    }

    // Resolve type names while the reader is on the element, including its local namespace declarations.
    private static (string Name, string Identity)? ReadType(XmlReader reader, string attribute)
    {
        var name = reader.GetAttribute(attribute)?.Trim();
        if (string.IsNullOrEmpty(name))
            return null;
        if (name.StartsWith('{') && name.EndsWith('}'))
        {
            var extension = name[1..^1].Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (extension.Length != 2 || ExpandName(reader, extension[0]) != $"{{{Xaml}}}Type")
                return (name, name);
            name = extension[1].Trim();
            if (name.StartsWith("TypeName=", StringComparison.Ordinal))
                name = name["TypeName=".Length..].Trim();
        }
        return (name, ExpandName(reader, name));
    }

    private static string ExpandName(XmlReader reader, string name)
    {
        var colon = name.IndexOf(':');
        var ns = reader.LookupNamespace(colon < 0 ? "" : name[..colon]);
        return ns is null ? name : $"{{{ns}}}{name[(colon + 1)..]}";
    }

    // A quoted attribute may itself contain '>' or '/>'. Preserve the original spelling and line endings.
    internal static int EndOfTag(string text, int offset)
    {
        for (var i = offset; i < text.Length; i++)
        {
            if (text[i] == '>')
                return i + 1;
            if (text[i] is '\'' or '"')
            {
                i = text.IndexOf(text[i], i + 1);
                if (i < 0)
                    break;
            }
        }
        throw new XmlException("Missing end of XAML tag.");
    }
}
