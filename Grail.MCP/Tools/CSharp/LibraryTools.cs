using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Grail.MCP.Documentation.Indexing;
using Grail.MCP.Documentation.Search;
using Grail.MCP.Indexing.CSharp;
using Grail.MCP.Indexing.Refresh;
using Grail.MCP.Indexing.Snapshots;
using ModelContextProtocol.Protocol;

using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Grail.MCP.Tools.CSharp;

/// <summary>
/// The MCP tools that coding agents call.
/// </summary>
[McpServerToolType]
public sealed partial class LibraryTools(IIndexSource indexSource, IndexOptions options, ILogger<LibraryTools> logger)
{
    private const string SymbolHint = "No symbol found. Use search_library to search by functionality.";
    private const string AmbiguousTypeHint = "Several types match. Pass the id of one candidate as typeName.";
    private const string AmbiguousSymbolHint = "Several symbols match. Pass the id of one candidate as name.";
    private const string NonLibraryTypeHint =
        "This is not an indexed library type, so only extensions whose receiver is exactly this type are listed. " +
        "Extensions of its base types and interfaces are not found automatically. " +
        "Call find_extension_methods again for each base type or interface of your type that appears in receiverTypes, " +
        "for example IEnumerable<T> for List<T> or string[].";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Agents read the output: keep <, > and quotes readable in signatures and documentation.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Search C# by default. Use kind=Documentation, General or Hardware to find Markdown sections and read_context to open them.
    /// </summary>
    [McpServerTool(Name = "search_library", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Search C# by default. Use kind=Documentation, General or Hardware to find Markdown sections and read_context to open them.")]
    public Task<CallToolResult> SearchLibrary(
        [Description("Functionality, name, model, command or error code. Optional for filtered documentation.")] string query = "",
        [Description("Documentation, General, Hardware, or C# kind: Type, Class, Struct, Interface, Enum, Delegate, Method, Constructor, Property, Field, Event or EnumMember.")] string? kind = null,
        [Description("Maximum number of results, 1 to 50.")] int limit = 20,
        [Description("Search mode: auto, identifier for precise names, or intent for behavioural evidence.")] string mode = "auto",
        [Description("Include compact reasons for matches.")] bool explain = true,
        [Description("Skip this many ranked results.")] int offset = 0,
        [Description("Require this index revision. Repeat discovery if the revision has changed.")] string? expectedRevision = null,
        [Description("Visibility: public (API), internal (also assembly-visible), all (including private helpers).")] string scope = "public",
        [Description("Optional project or assembly name.")] string? project = null,
        [Description("Include declarations in test projects.")] bool includeTests = true,
        [Description("Exact hardware manufacturer.")] string? manufacturer = null,
        [Description("Exact hardware model identifier.")] string? model = null,
        [Description("Exact device category.")] string? category = null,
        [Description("Exact communication protocol.")] string? protocol = null,
        [Description("Exact documented firmware version, including leading zeros.")] string? firmware = null,
        CancellationToken cancellationToken = default) =>
        RunSnapshotAsync((index, documentation, _) =>
        {
            if (mode is not ("auto" or "identifier" or "intent"))
                throw new ArgumentException("Mode must be auto, identifier or intent.");
            if (offset < 0) throw new ArgumentException("Offset must be nonnegative.");
            var filter = new DocumentationFilter(Project: project, Manufacturer: manufacturer, Model: model,
                Category: category, Protocol: protocol, Firmware: firmware);
            if (kind?.ToLowerInvariant() is "documentation" or "general" or "hardware")
                return SearchDocuments(documentation, query, kind, filter, limit, offset, explain);
            if (filter.HasHardware) throw new ArgumentException("Use hardware filters with kind=Hardware or Documentation.");
            var page = index.Discover(query, kind, limit, offset, mode);
            return new
            {
                page.TotalMatches, offset,
                nextOffset = offset + page.Hits.Count < page.TotalMatches ? offset + page.Hits.Count : (int?)null,
                results = page.Hits.Select(hit => SymbolViews.Hit(hit, explain)),
                hint = page.TotalMatches == 0 ? "Check index.hasWarnings and try broader terms or scope=all." : null
            };
        }, expectedRevision, scope, project, includeTests, cancellationToken);

    /// <summary>
    /// Get full details of a library symbol: signature, documentation, modifiers, base types and source location.
    /// </summary>
    [McpServerTool(Name = "get_symbol", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Get full details of a library symbol: signature, documentation, modifiers, base types and source location.")]
    public Task<CallToolResult> GetSymbol(
        [Description("Qualified ID, doc-comment ID (for example M:Example.Foo.Run(System.Int32)), full name (Namespace.Type.Member) or simple name.")] string name,
        [Description("Require this index revision. Repeat discovery if the revision has changed.")] string? expectedRevision = null,
        [Description("Visibility: public (API), internal (also assembly-visible), all (including private helpers).")] string scope = "public",
        [Description("Optional project or assembly name.")] string? project = null,
        [Description("Include declarations in test projects.")] bool includeTests = true,
        CancellationToken cancellationToken = default) =>
        RunSnapshotAsync((index, documentation, _) =>
        {
            var matches = index.ResolveSymbols(name);
            if (matches.Count == 0)
                return new { totalMatches = 0, hint = SymbolHint };
            return new
            {
                totalMatches = matches.Count,
                results = matches.Take(20).Select(s => SymbolViews.Full(s, Summary(index, s.Id)) with
                {
                    DocumentationLinks = documentation.ForSymbol(s.Id, s.IsType ? null : s.ContainingTypeId)
                        .Select(doc => new DocumentationSummary(doc.Id, doc.Metadata.Kind, doc.Metadata.Title)).ToArray()
                })
            };
        }, expectedRevision, scope, project, includeTests, cancellationToken);

    /// <summary>
    /// List all namespaces of the indexed library with their number of visible types.
    /// </summary>
    [McpServerTool(Name = "list_namespaces", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("List all namespaces of the indexed library with their number of visible types.")]
    public Task<CallToolResult> ListNamespaces(
        [Description("Require this index revision. Repeat discovery if the revision has changed.")] string? expectedRevision = null,
        [Description("Visibility: public (API), internal (also assembly-visible), all (including private helpers).")] string scope = "public",
        [Description("Optional project or assembly name.")] string? project = null,
        [Description("Include declarations in test projects.")] bool includeTests = true,
        CancellationToken cancellationToken = default) =>
        RunAsync(index => new { namespaces = index.GetNamespaces() }, expectedRevision, scope, project, includeTests, cancellationToken);

    /// <summary>
    /// List the visible types in one library namespace.
    /// </summary>
    [McpServerTool(Name = "get_namespace", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("List the visible types in one library namespace.")]
    public Task<CallToolResult> GetNamespace(
        [Description("Namespace name, for example Example.Library.")] string namespaceName,
        [Description("Number of types to skip.")] int offset = 0,
        [Description("Maximum number of types, 1 to 500.")] int limit = 100,
        [Description("Require this index revision. Repeat discovery if the revision has changed.")] string? expectedRevision = null,
        [Description("Visibility: public (API), internal (also assembly-visible), all (including private helpers).")] string scope = "public",
        [Description("Optional project or assembly name.")] string? project = null,
        [Description("Include declarations in test projects.")] bool includeTests = true,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var types = index.GetTypesInNamespace(namespaceName);
            if (types.Count == 0)
                return new { total = 0, hint = "Unknown namespace. Use list_namespaces to see all namespaces." };

            var skip = Math.Max(offset, 0);
            return new
            {
                total = types.Count,
                offset = skip,
                results = types.Skip(skip).Take(Math.Clamp(limit, 1, 500)).Select(SymbolViews.Brief),
            };
        }, expectedRevision, scope, project, includeTests, cancellationToken);

    /// <summary>
    /// Find library extension methods that you can call on a type. For an indexed library type, the result includes extensions of its base types and interfaces. For other types (string, List<T>, enums), only exact receiver matches are found, and the result lists receiverTypes: all types that have library extensions.
    /// </summary>
    [McpServerTool(Name = "find_extension_methods", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Find library extension methods that you can call on a type. For an indexed library type, the result includes extensions of its base types and interfaces. For other types (string, List<T>, enums), only exact receiver matches are found, and the result lists receiverTypes: all types that have library extensions.")]
    public Task<CallToolResult> FindExtensionMethods(
        [Description("Type name, for example BaseClass, Example.BaseClass, string or IEnumerable<T>.")] string typeName,
        [Description("Require this index revision. Repeat discovery if the revision has changed.")] string? expectedRevision = null,
        [Description("Visibility: public (API), internal (also assembly-visible), all (including private helpers).")] string scope = "public",
        [Description("Optional project or assembly name.")] string? project = null,
        [Description("Include declarations in test projects.")] bool includeTests = true,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var result = index.FindExtensionMethods(typeName);
            if (result.AmbiguousTypes.Count > 0)
                return new { ambiguous = true, candidates = result.AmbiguousTypes.Select(SymbolViews.Brief), hint = AmbiguousTypeHint };

            var isLibraryType = result.Type is not null;
            return new
            {
                type = result.Type?.FullName ?? TypeNames.Normalize(typeName),
                matches = result.Matches.Select(m => new { matchedOn = m.MatchedOn, method = SymbolViews.Brief(m.Method) }),
                genericReceiver = result.GenericReceiver.Select(SymbolViews.Brief),
                receiverTypes = isLibraryType ? null : index.ExtensionReceiverTypes,
                hint = isLibraryType ? null : NonLibraryTypeHint,
            };
        }, expectedRevision, scope, project, includeTests, cancellationToken);

    /// <summary>
    /// List the members of an indexed library type, including members inherited from indexed library base types. Use this before you derive from a library base class.
    /// </summary>
    [McpServerTool(Name = "get_type_members", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("List the members of an indexed library type, including members inherited from indexed library base types. Use this before you derive from a library base class.")]
    public Task<CallToolResult> GetTypeMembers(
        [Description("Type name or full name, for example BaseClass.")] string typeName,
        [Description("Include members inherited from indexed library base types.")] bool includeInherited = true,
        [Description("Require this index revision. Repeat discovery if the revision has changed.")] string? expectedRevision = null,
        [Description("Visibility: public (API), internal (also assembly-visible), all (including private helpers).")] string scope = "public",
        [Description("Optional project or assembly name.")] string? project = null,
        [Description("Include declarations in test projects.")] bool includeTests = true,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var types = index.ResolveTypes(typeName);
            if (types.Count > 1)
                return new { ambiguous = true, candidates = types.Select(SymbolViews.Brief), hint = AmbiguousTypeHint };
            if (types.Count == 0)
                return new { found = false, suggestions = index.Search(typeName, "Type", 5).Results.Select(SymbolViews.Brief) };

            var result = index.GetTypeMembers(types[0], includeInherited);
            return new
            {
                type = SymbolViews.Full(result.Type),
                declared = result.Declared.Select(member => SymbolViews.Member(member, index)),
                inherited = includeInherited
                    ? result.Inherited.Select(g => new { declaringType = g.DeclaringType, members = g.Members.Select(member => SymbolViews.Member(member, index)) })
                    : null,
                externalBaseTypes = result.ExternalBaseTypes,
            };
        }, expectedRevision, scope, project, includeTests, cancellationToken);

    /// <summary>
    /// Get the C# source of a library symbol declaration, including its doc comment. Long declarations are cut at 400 lines.
    /// </summary>
    [McpServerTool(Name = "get_source", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Get the C# source of a library symbol declaration, including its doc comment. Long declarations are cut at 400 lines.")]
    public Task<CallToolResult> GetSource(
        [Description("Qualified ID, doc-comment ID, full name or simple name of the symbol.")] string name,
        [Description("Require this index revision. Repeat discovery if the revision has changed.")] string? expectedRevision = null,
        [Description("Visibility: public (API), internal (also assembly-visible), all (including private helpers).")] string scope = "public",
        [Description("Optional project or assembly name.")] string? project = null,
        [Description("Include declarations in test projects.")] bool includeTests = true,
        CancellationToken cancellationToken = default) =>
        RunSnapshotAsync((index, documentation, _) =>
        {
            var matches = index.ResolveSymbols(name);
            if (matches.Count == 0)
                return new { totalMatches = 0, hint = SymbolHint };
            if (matches.Count > 1)
                return new { ambiguous = true, totalMatches = matches.Count, candidates = matches.Take(20).Select(SymbolViews.Brief), hint = AmbiguousSymbolHint };
            return SourceReader.Read(matches[0]);
        }, expectedRevision, scope, project, includeTests, cancellationToken);

    /// <summary>
    /// Reports progress and last successful publication even if the current build failed.
    /// </summary>
    [McpServerTool(Name = "get_index_status", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Check index revision, freshness, coverage and refresh errors without waiting for a build.")]
    public CallToolResult GetIndexStatus() => Result(indexSource.Status);

    /// <summary>
    /// Pins one publication for the entire operation, including enumeration and serialization.
    /// </summary>
    private Task<CallToolResult> RunAsync(Func<LibraryIndex, object> query, string? expectedRevision,
        string scope, string? project, bool includeTests, CancellationToken cancellationToken) =>
        RunSnapshotAsync((index, _, _) => query(index), expectedRevision, scope, project, includeTests, cancellationToken);

    /// <summary>
    /// Uses the code and documentation indexes from exactly one publication for the entire query.
    /// </summary>
    private async Task<CallToolResult> RunSnapshotAsync(Func<LibraryIndex, DocumentationIndex, string, object> query,
        string? expectedRevision, string scope, string? project, bool includeTests, CancellationToken cancellationToken)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(options.WaitTimeout);
        IndexSnapshot snapshot;
        try
        {
            snapshot = await indexSource.GetSnapshotAsync(wait.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested)
        {
            return Result(new { code = "index_timeout", error = "Index is still building. Retry shortly.",
                index = indexSource.Status }, true);
        }
        catch (Exception ex)
        {
            return Result(new { code = "index_unavailable", error = $"Index unavailable: {ex.Message}",
                hint = "Check get_index_status and retry after recovery.", index = indexSource.Status }, true);
        }

        var metadata = new { snapshot.Revision, indexedAt = snapshot.CreatedAtUtc, state = "Ready", snapshot.HasWarnings };
        if (expectedRevision is not null && expectedRevision != snapshot.Revision)
            return Result(new { code = "revision_mismatch", error = "Index changed. Repeat discovery.",
                index = metadata }, true);
        try
        {
            var response = query(snapshot.Index.Scoped(scope, project, includeTests), snapshot.Documentation, snapshot.Revision);
            var payload = JsonSerializer.SerializeToNode(response, Json)!.AsObject();
            payload["index"] = JsonSerializer.SerializeToNode(metadata, Json);
            return Result(payload, response is ErrorResult);
        }
        catch (ArgumentException ex)
        {
            return Result(new { code = "invalid_argument", error = ex.Message, index = metadata }, true);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "A library tool failed.");
            return Result(new { code = "query_failed", error = ex.Message, index = metadata }, true);
        }
    }

    /// <summary>
    /// Provides equivalent JSON text and structured data for both supported MCP versions.
    /// </summary>
    private static CallToolResult Result(object value, bool error = false)
    {
        var json = JsonSerializer.SerializeToElement(value, Json);
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = json.GetRawText() }],
            StructuredContent = json,
            IsError = error
        };
    }
}
