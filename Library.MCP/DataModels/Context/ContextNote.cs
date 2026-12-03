namespace Library.MCP.DataModels;

public sealed record ContextSymbolReference(string Value, int Line);
public sealed record ContextSection(string Id, string Heading, string Body);
public sealed record ContextReadSection(string Id, string Heading, string Markdown);

/// <summary>Metadata and searchable section rows in the startup snapshot.</summary>
public sealed record ContextNote(string Id, string FilePath, string Title, string Description,
    IReadOnlyList<string> Aliases, IReadOnlyList<string> Projects,
    IReadOnlyList<ContextSymbolReference> SymbolReferences, IReadOnlyList<ContextSection> Sections,
    DateTimeOffset LastModified)
{
    public string Uri => "grail://context/" + string.Join('/', Id.Split('/').Select(System.Uri.EscapeDataString));
}

/// <summary>The current contents of an eligible note, parsed from disk.</summary>
public sealed record ContextRead(ContextNote Note, string Markdown, IReadOnlyList<ContextReadSection> Sections,
    IReadOnlyList<string> RelatedIds);
