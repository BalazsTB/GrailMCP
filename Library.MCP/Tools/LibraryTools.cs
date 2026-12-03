using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.MCP.DataModels;
using Library.MCP.Indexing;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Library.MCP.Tools;

/// <summary>The MCP tools that coding agents call.</summary>
[McpServerToolType]
public sealed partial class LibraryTools(IIndexSource indexSource, IndexOptions options, ILogger<LibraryTools> logger)
{
    private const string SymbolHint = "Use a suggested ID with its indicated tool, or use search_library to search by functionality.";
    private const string AmbiguousSymbolHint = "Several symbols match. Pass the id of one candidate as name.";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Agents read the output: keep <, > and quotes readable in signatures and documentation.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [McpServerTool(Name = "search_library", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Discover APIs and XAML resources by functionality. Type hits can include a method ID for find_usages. With configured notes, use kind Context to find Markdown sections and pass their id and section to read_context.")]
    public async Task<CallToolResult> SearchLibraryTool(
        [Description("Functionality, symbol or view name, resource key, target/data type, or dictionary path.")] string query,
        [Description("Optional kind filter: Type, Class, Struct, Interface, Enum, Delegate, Method, Constructor, Property, Field, Event, EnumMember, View, ResourceDictionary, Style, DataTemplate, ControlTemplate, Resource, or Context.")] string? kind = null,
        [Description("Maximum number of results, 1 to 50.")] int limit = 20,
        CancellationToken cancellationToken = default,
        [Description("Optional project name. Context notes match their projects front matter.")] string? project = null,
        McpServer? server = null)
    {
        var links = new List<ResourceLinkBlock>();
        var text = await RunAsync(index =>
        {
            if (string.Equals(kind?.Trim(), "Context", StringComparison.OrdinalIgnoreCase))
                return SearchContext(index, query, project, limit, links);
            var result = index.Search(query, kind, limit, project);
            var terms = SearchScorer.GetTerms(query);
            return new { totalMatches = result.TotalMatches, results = result.Results.Select(e => Brief(e, index, terms)),
                suggestions = result.TotalMatches == 0 && string.IsNullOrWhiteSpace(project) ? index.Suggest(query, kind) : null };
        }, cancellationToken);
        // Resource links first appeared in the June 2025 protocol. Older clients use the URI in the text.
        if (server?.NegotiatedProtocolVersion is "2024-11-05" or "2025-03-26") links.Clear();
        return new() { Content = [new TextContentBlock { Text = text }, .. links] };
    }

    public async Task<string> SearchLibrary(string query, string? kind = null, int limit = 20,
        CancellationToken cancellationToken = default, string? project = null)
    {
        var result = await SearchLibraryTool(query, kind, limit, cancellationToken, project);
        return ((TextContentBlock)result.Content[0]).Text;
    }

    [McpServerTool(Name = "get_symbol", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Look up a known symbol or compare up to 20 names in one call. Includes enum values, xmlns and source-backed binding defaults. Request full detail for raw documentation and base types.")]
    public Task<string> GetSymbol(
        [Description("A C# ID or name, Outer.Inner or Outer+Inner, Type.Property, a XAML ID, view name, or resource key. Supply either name or names.")] string? name = null,
        [Description("Optional indexed target type for effective dependency-property metadata, for example a derived control.")] string? targetType = null,
        CancellationToken cancellationToken = default,
        [Description("One to 20 names or IDs, in the desired result order.")] string[]? names = null,
        [Description("compact or full.")] string detail = "compact") =>
        RunAsync(index =>
        {
            if ((name is null) == (names is null) || names is { Length: < 1 or > 20 })
                return new ErrorResult("Supply either one name or a list of 1 to 20 names.");
            if (detail is not ("compact" or "full")) return new ErrorResult("detail must be compact or full.");
            if (names is null) return LookupSymbol(index, name!, targetType, detail);
            return new { results = names.Select(n => new { name = n, result = LookupSymbol(index, n, targetType, detail) }) };
        }, cancellationToken);

    private static object LookupSymbol(LibraryIndex index, string? name, string? targetType, string detail)
    {
        if (string.IsNullOrWhiteSpace(name)) return new ErrorResult("A symbol name is required.");
        var matches = index.ResolveSymbols(name);
        var owners = targetType is null ? index.QueryOwners(name) : index.ResolveTypes(targetType);
        if (targetType is not null && owners.Count == 0)
            return new { found = false, hint = "Unknown targetType. Use an indexed type name or type ID.", suggestions = index.Suggest(targetType, "Type") };
        var property = matches is [{ Details: LibrarySymbol single }] && index.IsDependencyProperty(single) ? single : null;
        if (owners.Count > 1 && (targetType is not null || matches.Count == 0 || property is not null))
            return new { ambiguous = true, candidates = owners.Select(SymbolViews.Brief), hint = "Pass a candidate ID as targetType." };
        var target = owners.Count == 1 ? owners[0] : null;
        if (matches.Count == 0)
        {
            if (target is not null && index.ExternalOverrides(name, target, detail == "compact") is { Length: > 0 } overrides)
                return new { totalMatches = overrides.Length, results = overrides };
            return new { totalMatches = 0, hint = SymbolHint, suggestions = index.Suggest(name, owner: target) };
        }
        if (targetType is not null && property is not null && index.DependencyProperty(property, target) is null)
            return new ErrorResult("The requested targetType is outside the indexed owners of this dependency property.");
        object View(LibraryEntry entry)
        {
            if (entry.Details is not LibrarySymbol symbol)
                return XamlViews.Full(entry, index.ViewClass(entry), detail == "compact" && entry.SourceSpan is { } span
                    ? index.RelativePath(entry.Project, span.FilePath) : null);
            var metadata = index.DependencyProperty(symbol, target);
            return detail == "full" ? SymbolViews.Full(symbol) with { DependencyProperty = metadata, Context = index.ContextLinks.For(symbol) }
                : SymbolViews.Compact(symbol, index, metadata);
        }
        return new { totalMatches = matches.Count, ambiguous = matches.Count > 1 ? (bool?)true : null, results = matches.Take(20).Select(View) };
    }

    [McpServerTool(Name = "find_usages", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Find verified C# method calls (including extensions), or XAML and C# uses of a type or property, in the indexed projects. Pass an exact overload ID when known. Returns snippets with file and one-based line. An empty results list means there are no indexed uses for the selection.")]
    public Task<string> FindUsages(
        [Description("An indexed type, property, attached Owner.Property, method name, or exact symbol ID.")] string symbol,
        [Description("Optional language: xaml or cs. Omit to search both.")] string? language = null,
        [Description("Maximum examples, 1 to 20.")] int limit = 5,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var filter = language?.Trim().ToLowerInvariant();
            if (filter is not (null or "xaml" or "cs"))
                return new ErrorResult("language must be xaml or cs. Omit it to search both.");
            var matches = index.ResolveSymbols(symbol, forUsages: true).Select(e => e.Details as LibrarySymbol ?? index.ViewClass(e))
                .OfType<LibrarySymbol>().Where(index.SupportsUsages).DistinctBy(s => s.Id).ToArray();
            if (matches.Length == 0)
                return new { found = false, totalMatches = 0, hint = "No indexed type, property or method matched. Use search_library to find its ID.", suggestions = index.Suggest(symbol) };
            if (matches.Length > 1)
                return new { ambiguous = true, candidates = matches.Take(20).Select(SymbolViews.Brief), hint = "Pass a candidate ID as symbol." };
            return index.FindUsages(matches[0], symbol.Trim(), filter, limit);
        }, cancellationToken);

    [McpServerTool(Name = "get_source", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Read source directly when the type or member name is known. To identify an unknown private method on a known type, request that type here first. Supply member for a specific declaration. Large types return an outline with member IDs and line ranges.")]
    public Task<string> GetSource(
        [Description("A C# doc-comment ID, full or simple name, a XAML ID from search_library, a view name, or a case-sensitive resource key.")] string name,
        CancellationToken cancellationToken = default,
        [Description("Optional declared member name or exact member ID.")] string? member = null,
        [Description("Inclusive one-based startLine and endLine within the selected part.")] SourceRange? range = null,
        [Description("One-based declaration part from the outline.")] int? part = null,
        [Description("auto, outline or text.")] string mode = "auto",
        [Description("Continuation offset supplied in next.")] int cursor = 0) =>
        RunAsync(index =>
        {
            var matches = index.ResolveSymbols(name);
            if (member is not null || matches.Count == 0)
            {
                var owners = index.ResolveTypes(name);
                var declarations = member is null ? index.ResolveSource(name) :
                    owners.SelectMany(t => index.SourceMembersNamed(t, member)).DistinctBy(d => d.Id).ToArray();
                if (declarations.Length == 1)
                    return SourcePages.Read(null, declarations[0], mode, part, range, cursor);
                if (declarations.Length > 1)
                    return SourcePages.Candidates(declarations, d => index.SourceSuggestion(d), AmbiguousSymbolHint);
                return new { totalMatches = 0, hint = SymbolHint, suggestions = index.Suggest(member ?? name, owner: owners.FirstOrDefault()) };
            }
            if (matches.Count > 1)
                return SourcePages.Candidates(matches, e => Brief(e, index), AmbiguousSymbolHint);
            var entry = matches[0];
            return SourcePages.Read(entry, (entry.Details as LibrarySymbol)?.Declaration, mode, part, range, cursor);
        }, cancellationToken, PageBudget.MaxBytes);

    private static object Brief(LibraryEntry entry, LibraryIndex index, IReadOnlyList<string>? terms = null)
    {
        if (entry.Details is not LibrarySymbol symbol) return XamlViews.Brief(entry, index.Obsolete(entry));
        var member = terms is null ? null : index.MatchingMember(symbol, terms);
        return SymbolViews.Brief(symbol) with { Obsolete = index.Obsolete(entry),
            MatchedMember = member is null ? null : new { member.Id, member.Kind, member.Signature } };
    }

    private async Task<string> RunAsync(Func<LibraryIndex, object> query, CancellationToken cancellationToken, int? maxBytes = null)
    {
        LibraryIndex index;
        Task<LibraryIndex>? indexTask = null;
        try
        {
            indexTask = indexSource.GetIndexAsync(cancellationToken);
            index = await indexTask.WaitAsync(options.WaitTimeout, cancellationToken);
        }
        // A build that itself failed with a TimeoutException is unavailable, not still building.
        catch (TimeoutException) when (indexTask is not { IsFaulted: true })
        {
            return Serialize(new ErrorResult("Index is still building. Retry shortly."));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Serialize(new ErrorResult($"Index unavailable: {ex.Message}"));
        }

        try
        {
            var response = Serialize(query(index));
            return maxBytes is { } limit && System.Text.Encoding.UTF8.GetByteCount(response) > limit
                ? Serialize(new ErrorResult("The source result metadata exceeds the page budget. Select a specific member or part."))
                : response;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "A library tool failed.");
            return Serialize(new ErrorResult(ex.Message));
        }
    }

    internal static string Serialize(object value) => JsonSerializer.Serialize(value, Json);
    internal static int ByteSize(object value) => JsonSerializer.SerializeToUtf8Bytes(value, Json).Length;
}
