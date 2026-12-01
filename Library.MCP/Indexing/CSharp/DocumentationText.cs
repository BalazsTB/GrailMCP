using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Library.MCP.Indexing;

/// <summary>Converts doc-comment XML to plain text.</summary>
public static partial class DocumentationText
{
    private static readonly string[] SearchElements = ["summary", "remarks", "param", "returns"];
    private static readonly string[] InlineElements = ["see", "seealso", "paramref", "typeparamref", "c"];

    public static string GetSummary(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return "";

        var root = TryParse(xml);
        if (root is null)
            return CollapseWhitespace(StripTags(xml));

        var summary = root.Descendants("summary").FirstOrDefault();
        return summary is null ? "" : CollapseWhitespace(ToPlainText(summary));
    }

    public static string GetSearchText(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return "";

        var root = TryParse(xml);
        if (root is null)
            return CollapseWhitespace(StripTags(xml)).ToLowerInvariant();

        var parts = root.Descendants()
            .Where(element => SearchElements.Contains(element.Name.LocalName))
            .Select(ToPlainText);

        return CollapseWhitespace(string.Join(" ", parts)).ToLowerInvariant();
    }

    /// <summary>"M:Ns.Type.Run(System.Int32)" becomes "Run"; "T:Ns.List`1" becomes "List".</summary>
    public static string CrefName(string cref)
    {
        var name = cref.Length > 2 && cref[1] == ':' ? cref[2..] : cref;

        var paren = name.IndexOf('(');
        if (paren >= 0)
            name = name[..paren];

        var segments = name.Split('.');
        var last = segments[^1];
        if (last == "#ctor" && segments.Length > 1)
            last = segments[^2];

        var cut = last.IndexOfAny(['`', '{', '<']);
        return cut >= 0 ? last[..cut] : last;
    }

    private static XElement? TryParse(string xml)
    {
        try
        {
            return XElement.Parse("<doc>" + xml + "</doc>");
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static string ToPlainText(XElement element)
    {
        var builder = new StringBuilder();
        foreach (var node in element.Nodes())
            Append(node, builder);
        return builder.ToString();
    }

    private static void Append(XNode node, StringBuilder builder)
    {
        if (node is XText text)
        {
            builder.Append(text.Value);
            return;
        }

        if (node is not XElement element)
            return;

        var name = element.Name.LocalName;
        if (name is "paramref" or "typeparamref")
        {
            builder.Append((string?)element.Attribute("name"));
            return;
        }

        if (name is "see" or "seealso" && !element.Nodes().Any())
        {
            var cref = (string?)element.Attribute("cref");
            builder.Append(cref is not null
                ? CrefName(cref)
                : (string?)element.Attribute("langword") ?? (string?)element.Attribute("href"));
            return;
        }

        var inline = InlineElements.Contains(name);
        if (!inline)
            builder.Append(' ');
        foreach (var child in element.Nodes())
            Append(child, builder);
        if (!inline)
            builder.Append(' ');
    }

    private static string StripTags(string xml) => TagRegex().Replace(xml, " ");

    private static string CollapseWhitespace(string text) => WhitespaceRegex().Replace(text, " ").Trim();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
