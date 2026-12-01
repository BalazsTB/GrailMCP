using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.MCP.DataModels;
using Library.MCP.Indexing;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Library.MCP.Tools;

/// <summary>The MCP tools that coding agents call.</summary>
[McpServerToolType]
public sealed partial class LibraryTools(IIndexSource indexSource, IndexOptions options, ILogger<LibraryTools> logger)
{
    private const string SymbolHint = "No symbol found. Use search_library to search by functionality.";
    private const string AmbiguousSymbolHint = "Several symbols match. Pass the id of one candidate as name.";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Agents read the output: keep <, > and quotes readable in signatures and documentation.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [McpServerTool(Name = "search_library", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Search the library for existing C# APIs and reusable WPF views, dictionaries and resources.")]
    public Task<string> SearchLibrary(
        [Description("Functionality, symbol or view name, resource key, target/data type, or dictionary path.")] string query,
        [Description("Optional kind filter: Type, Class, Struct, Interface, Enum, Delegate, Method, Constructor, Property, Field, Event, EnumMember, View, ResourceDictionary, Style, DataTemplate, ControlTemplate, or Resource.")] string? kind = null,
        [Description("Maximum number of results, 1 to 50.")] int limit = 20,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var result = index.Search(query, kind, limit);
            return new { totalMatches = result.TotalMatches, results = result.Results.Select(Brief) };
        }, cancellationToken);

    [McpServerTool(Name = "get_symbol", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Get C# declaration details or WPF resource details including its dictionary merge URI and source location.")]
    public Task<string> GetSymbol(
        [Description("A C# doc-comment ID, full or simple name, a XAML ID from search_library, a view name, or a case-sensitive resource key.")] string name,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var matches = index.ResolveSymbols(name);
            if (matches.Count == 0)
                return new { totalMatches = 0, hint = SymbolHint };
            return new { totalMatches = matches.Count, results = matches.Take(20).Select(Full) };
        }, cancellationToken);

    [McpServerTool(Name = "get_source", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Get a C# declaration including its doc comment, or the original XAML element for a WPF view or resource. Returns up to 400 lines.")]
    public Task<string> GetSource(
        [Description("A C# doc-comment ID, full or simple name, a XAML ID from search_library, a view name, or a case-sensitive resource key.")] string name,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var matches = index.ResolveSymbols(name);
            if (matches.Count == 0)
                return new { totalMatches = 0, hint = SymbolHint };
            if (matches.Count > 1)
                return new { ambiguous = true, totalMatches = matches.Count, candidates = matches.Take(20).Select(Brief), hint = AmbiguousSymbolHint };
            var entry = matches[0];
            return entry.Details is LibrarySymbol symbol ? SourceReader.Read(symbol) : XamlViews.Source(entry);
        }, cancellationToken);

    private static object Brief(LibraryEntry entry) =>
        entry.Details is LibrarySymbol symbol ? SymbolViews.Brief(symbol) : XamlViews.Brief(entry);

    private static object Full(LibraryEntry entry) =>
        entry.Details is LibrarySymbol symbol ? SymbolViews.Full(symbol) : XamlViews.Full(entry);

    private async Task<string> RunAsync(Func<LibraryIndex, object> query, CancellationToken cancellationToken)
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
            return Serialize(query(index));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "A library tool failed.");
            return Serialize(new ErrorResult(ex.Message));
        }
    }

    private static string Serialize(object value) => JsonSerializer.Serialize(value, Json);
}
