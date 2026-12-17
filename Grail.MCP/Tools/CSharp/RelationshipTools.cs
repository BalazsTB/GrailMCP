using System.ComponentModel;
using Grail.MCP.Indexing.CSharp;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Grail.MCP.Tools.CSharp;

/// <summary>
/// Revision-bound relationship queries using the same admission policy as source inspection.
/// </summary>
public sealed partial class LibraryTools
{
    private static readonly string[] Kinds =
        ["Invocation", "Construction", "MethodReference", "Read", "Write", "TypeReference", "Registration",
         "Injection", "Resolution", "Implementation", "Inheritance", "Override"];

    /// <summary>
    /// Find references, calls, reads, writes, test examples and service registrations for a symbol.
    /// </summary>
    [McpServerTool(Name = "find_usages", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Find references, calls, reads, writes, test examples and service registrations for a symbol. Use scope=all to include private call sites.")]
    public Task<CallToolResult> FindUsages(
        [Description("Qualified symbol ID, documentation ID, full or simple name.")] string symbol,
        [Description("Visibility: public (API), internal (also assembly-visible), all (including private helpers).")] string scope = "public",
        [Description("Optional project or assembly name.")] string? project = null,
        [Description("Include declarations in test projects.")] bool includeTests = true,
        [Description("Invocation, Construction, MethodReference, Read, Write, TypeReference, Registration, Injection, Resolution, Implementation, Inheritance or Override.")] string? kind = null,
        int offset = 0, int limit = 10, string? expectedRevision = null, CancellationToken cancellationToken = default) =>
        RunAsync(index => Related(index, symbol, "find_usages", kind, scope, project, includeTests, offset, limit),
            expectedRevision, scope, null, true, cancellationToken);

    /// <summary>
    /// Group direct invocations or construction sites by caller, with a representative location.
    /// </summary>
    [McpServerTool(Name = "find_callers", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Group direct invocations or construction sites by caller, with a representative location. Use scope=all to include private call sites.")]
    public Task<CallToolResult> FindCallers(
        [Description("Qualified symbol ID, documentation ID, full or simple name.")] string symbol,
        [Description("Visibility: public (API), internal (also assembly-visible), all (including private helpers).")] string scope = "public",
        [Description("Optional project or assembly name.")] string? project = null,
        [Description("Include declarations in test projects.")] bool includeTests = true,
        int offset = 0, int limit = 10, string? expectedRevision = null, CancellationToken cancellationToken = default) =>
        RunAsync(index => Related(index, symbol, "find_callers", null, scope, project, includeTests, offset, limit),
            expectedRevision, scope, null, true, cancellationToken);

    /// <summary>
    /// Find interface implementations, derived types and overriding members.
    /// </summary>
    [McpServerTool(Name = "find_implementations", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Find interface implementations, derived types and overriding members. Use scope=all to include private call sites.")]
    public Task<CallToolResult> FindImplementations(
        [Description("Qualified symbol ID, documentation ID, full or simple name.")] string symbol,
        [Description("Visibility: public (API), internal (also assembly-visible), all (including private helpers).")] string scope = "public",
        [Description("Optional project or assembly name.")] string? project = null,
        [Description("Include declarations in test projects.")] bool includeTests = true,
        int offset = 0, int limit = 10, string? expectedRevision = null, CancellationToken cancellationToken = default) =>
        RunAsync(index => Related(index, symbol, "find_implementations", null, scope, project, includeTests, offset, limit),
            expectedRevision, scope, null, true, cancellationToken);

    /// <summary>
    /// Selects a unique target before applying the project and test filters to the locations.
    /// </summary>
    private static object Related(LibraryIndex index, string symbol, string tool, string? kind, string scope,
        string? project, bool includeTests, int offset, int limit)
    {
        if (offset < 0) throw new ArgumentException("Offset must be nonnegative.");
        if (kind is not null && !Kinds.Contains(kind, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Unknown relationship kind. Choose " + string.Join(", ", Kinds));
        var matches = index.ResolveSymbols(symbol);
        if (matches.Count == 0)
            return new { totalMatches = 0, hint = "Check the target name, index warnings and visibility scope." };
        if (matches.Count > 1)
            return new { ambiguous = true, totalMatches = matches.Count, candidates = matches.Take(20).Select(SymbolViews.Brief),
                hint = "Select one candidate by its qualified id." };

        var target = matches[0];
        var locations = index.Scoped(scope, project, includeTests).Incoming(target.Id);
        var callers = tool == "find_callers";
        var filtered = locations.Where(item => tool switch
        {
            "find_callers" => item.Site.IsCall,
            "find_implementations" => item.Site.IsImplementation,
            _ => kind is null || item.Site.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase)
        });
        var rows = callers
            ? filtered.GroupBy(item => item.Owner.Id).Select(g => (Item: g.First(), Count: g.Count())).ToArray()
            : filtered.Select(item => (Item: item, Count: 1)).ToArray();
        var take = Math.Clamp(limit, 1, 50);
        var results = rows.Skip(offset).Take(take).Select(row =>
        {
            var (site, owner) = row.Item;
            return new
            {
                id = owner.Id, name = owner.FullName, owner.Project, owner.IsTest,
                caller = callers ? owner.FullName : null, invocationCount = callers ? row.Count : (int?)null,
                relationship = site.Kind, file = site.File, site.Line, site.Column, snippet = site.Snippet(),
                confidence = site.Inferred ? "Inferred" : "Verified"
            };
        });
        return new
        {
            target = SymbolViews.Brief(target), totalMatches = rows.Length, results, offset,
            nextOffset = (long)offset + take < rows.Length ? offset + take : (int?)null,
            unresolvedCallsInSnapshot = index.UnresolvedCount,
            coverage = "Static C# bindings. Dynamic dispatch, reflection and runtime service mappings may be incomplete."
        };
    }

    /// <summary>
    /// Counts only visible locations, keeping metadata queries consistent with discovery scope.
    /// </summary>
    private static object Summary(LibraryIndex index, string id)
    {
        var sites = index.Incoming(id).ToArray();
        return new
        {
            referenceCount = sites.Length,
            callerCount = sites.Where(r => r.Site.IsCall).Select(r => r.Owner.Id).Distinct().Count(),
            implementationCount = sites.Count(r => r.Site.IsImplementation),
            testUsageCount = sites.Count(r => r.Owner.IsTest),
            tools = new[] { "find_usages", "find_callers", "find_implementations" }
        };
    }
}
