using Grail.MCP.Indexing.CSharp;
using Grail.MCP.Indexing.Models;
using Grail.MCP.Indexing.Relationships;
using Microsoft.CodeAnalysis;
using Grail.MCP.Control;
using Grail.MCP.Tools.CSharp;
using Grail.MCP.Indexing.Refresh;
using Grail.MCP.Indexing.Snapshots;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grail.MCP.Tests;

/// <summary>
/// Exercises real C# bindings, access boundaries and duplicate assembly identities.
/// </summary>
public sealed class RelationshipTests
{
    private const string Source = """
        using System;
        namespace Example;
        public interface IWorker { int Process(int n); }
        public class Worker : IWorker
        {
            public int State { get; set; }
            public virtual int Process(int n) => n + 1;
            public string Process(string s) => s;
        }
        internal class Child : Worker
        {
            public override int Process(int n) => base.Process(n);
            private void Run(Worker worker)
            {
                Func<int, int> callback = worker.Process;
                worker.Process(1);
                worker.Process(2);
                worker.Process("not an integer");
                worker.State = 1;
                worker.State++;
                var x = worker.State;
                worker.Echo();
                Helpers.Echo(worker);
            }
        }
        public class HiddenWorker : IWorker { int IWorker.Process(int n) => n; }
        public static class Helpers
        {
            public static T Echo<T>(this T input) => input;
            public static void Persist(string from, string to) => System.IO.File.Replace(from, to, null);
            public static void Ignore() { var unused = "NeedleSecret"; }
        }
        """;

    /// <summary>
    /// Uses the same analysis as a selected project, independent of MSBuild and the file system.
    /// </summary>
    private static ProjectAnalysis Analyze(string assembly, string source = Source)
    {
        var compilation = TestCompilation.Create((assembly + ".cs", source)).WithAssemblyName(assembly);
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var keys = new SymbolIdentity(new Dictionary<string, string> { [assembly] = $"{assembly}.csproj::{assembly}::" });
        return new RelationshipExtractor(keys, assembly, false, CancellationToken.None).Extract(compilation);
    }

    /// <summary>
    /// Public members of an internal class become visible only with wider scope.
    /// </summary>
    [Fact]
    public void VisibilityIsTransitive()
    {
        var index = new LibraryIndex([Analyze("A")]);
        Assert.Empty(index.ResolveTypes("Child"));
        Assert.Empty(index.ResolveSymbols("Child.Process"));
        var assembly = index.Scoped("internal", null, true);
        Assert.Equal("Internal", Assert.Single(assembly.ResolveSymbols("Child.Process")).EffectiveAccessibility);
        Assert.Empty(assembly.ResolveSymbols("Run"));
        Assert.Single(index.Scoped("all", null, true).ResolveSymbols("Run"));
        Assert.Empty(index.Scoped("all", "Other", true).ResolveSymbols("Worker"));
    }

    /// <summary>
    /// Only invocations of the selected overload are callers. Both extension syntaxes share a target.
    /// </summary>
    [Fact]
    public void CallsAndReferencesAreDistinct()
    {
        var index = new LibraryIndex([Analyze("A")]).Scoped("all", null, true);
        var method = Assert.Single(index.ResolveSymbols("M:Example.Worker.Process(System.Int32)"));
        var uses = index.Incoming(method.Id).ToArray();
        Assert.Equal(2, uses.Count(x => x.Owner.Name == "Run" && x.Site.IsCall));
        Assert.Single(uses, x => x.Site.Kind == "MethodReference");
        Assert.Single(uses, x => x.Site.Kind == "Override");
        var extension = Assert.Single(index.ResolveSymbols("Echo"));
        Assert.Equal(2, index.Incoming(extension.Id).Count(x => x.Site.IsCall));
        var property = Assert.Single(index.ResolveSymbols("State"));
        Assert.Equal(2, index.Incoming(property.Id).Count(x => x.Site.Kind == "Read"));
        Assert.Equal(2, index.Incoming(property.Id).Count(x => x.Site.Kind == "Write"));
        var contract = Assert.Single(index.ResolveSymbols("IWorker.Process"));
        var implementations = index.Incoming(contract.Id).Where(x => x.Site.Kind == "Implementation").ToArray();
        Assert.Contains(implementations, x => x.Owner.FullName == "Example.Worker.Process");
        Assert.Contains(implementations, x => x.Owner.FullName.StartsWith("Example.HiddenWorker."));
    }

    /// <summary>
    /// Identical documentation IDs in two projects remain selectable and never share callers or members.
    /// </summary>
    [Fact]
    public void DuplicateIdsRetainProjectIdentity()
    {
        var index = new LibraryIndex([Analyze("A"), Analyze("B")]).Scoped("all", null, true);
        var types = index.ResolveTypes("T:Example.Worker");
        Assert.Equal(2, types.Count);
        Assert.Equal(2, types.Select(t => t.Id).Distinct().Count());
        Assert.Null(index.ResolveDocumentationLink("T:Example.Worker"));
        Assert.Null(index.ResolveDocumentationLink("Worker"));
        foreach (var type in types)
        {
            Assert.Same(type, Assert.Single(index.ResolveTypes(type.Id)));
            Assert.Equal(type.Id, index.ResolveDocumentationLink(type.Id));
            Assert.All(index.GetTypeMembers(type, true).Declared, m => Assert.Equal(type.Project, m.Project));
            var targets = index.Incoming(type.Id).ToArray();
            Assert.NotEmpty(targets);
            Assert.All(targets, r => Assert.Equal(type.Project, r.Owner.Project));
        }
    }

    /// <summary>
    /// Compares all sites against exact owners and columns, including repeated fluent calls and field initializers.
    /// </summary>
    [Fact]
    public void FluentCallsRetainSeparateSitesAndFieldOwners()
    {
        const string source = """
            public class Pipeline
            {
                public Pipeline Step() => this;
                static Pipeline first = new Pipeline().Step(), second = new Pipeline().Step();
                public void Go() => this.Step().Step();
                public void Maybe(Pipeline p) => p?.Step();
            }
            """;
        var index = new LibraryIndex([Analyze("Pipeline", source)]).Scoped("all", null, true);
        var target = Assert.Single(index.ResolveSymbols("Step"));
        var actual = index.Incoming(target.Id)
            .Select(r => (r.Owner.Name, r.Site.Line, r.Site.Column, r.Site.Kind)).ToArray();
        Assert.Equal(
            [("first", 4, 44, "Invocation"), ("second", 4, 76, "Invocation"),
             ("Go", 5, 30, "Invocation"), ("Go", 5, 37, "Invocation"), ("Maybe", 6, 41, "Invocation")],
            actual);
    }

    /// <summary>
    /// Verifies read and write semantics for null suppression, output and reference arguments.
    /// </summary>
    [Fact]
    public void FieldAccessDistinguishesReadsFromWrites()
    {
        const string source = """
            public class Buffer
            {
                public string Text;
                static void Reset(out string text) => text = "";
                static void Append(ref string text) => text += "!";
                public void Modify()
                {
                    _ = Text!;
                    Reset(out Text);
                    Append(ref Text);
                }
            }
            """;
        var index = new LibraryIndex([Analyze("Buffer", source)]).Scoped("all", null, true);
        var target = Assert.Single(index.ResolveSymbols("Text"));
        Assert.Equal([(8, "Read"), (9, "Write"), (10, "Read"), (10, "Write")],
            index.Incoming(target.Id).Select(r => (r.Site.Line, r.Site.Kind)).ToArray());
    }

    /// <summary>
    /// Supplies an immutable fixture to the production MCP handlers.
    /// </summary>
    private sealed class Fixture(LibraryIndex index) : IIndexSource
    {
        public IndexStatus Status => new(IndexState.Ready, "r1");

        /// <inheritdoc/>
        public Task<IndexSnapshot> GetSnapshotAsync(CancellationToken token) =>
            Task.FromResult(new IndexSnapshot("r1", DateTimeOffset.UnixEpoch, index, 1, 1, 0, 0, TimeSpan.Zero));
    }

    /// <summary>
    /// Exercises disambiguation, per-caller grouping, limits, invalid arguments and revision gates.
    /// </summary>
    [Fact]
    public async Task RelationshipToolsPageAndRespectFilters()
    {
        var index = new LibraryIndex([Analyze("A")]);
        var tools = new LibraryTools(new Fixture(index), new IndexOptions("test", TimeSpan.FromSeconds(1)),
            NullLogger<LibraryTools>.Instance);
        var ambiguous = await tools.FindCallers("Worker.Process");
        Assert.True(ambiguous.StructuredContent!.Value.GetProperty("ambiguous").GetBoolean());
        const string id = "M:Example.Worker.Process(System.Int32)";
        var calls = (await tools.FindCallers(id, scope: "all")).StructuredContent!.Value;
        Assert.Equal(2, calls.GetProperty("totalMatches").GetInt32());
        var run = calls.GetProperty("results").EnumerateArray().Single(r => r.GetProperty("caller").GetString() == "Example.Child.Run");
        Assert.Equal(2, run.GetProperty("invocationCount").GetInt32());
        var page = (await tools.FindUsages(id, scope: "all", kind: "Invocation", limit: 1)).StructuredContent!.Value;
        Assert.Equal(3, page.GetProperty("totalMatches").GetInt32());
        Assert.Equal(1, page.GetProperty("nextOffset").GetInt32());
        var empty = (await tools.FindCallers(id, scope: "public")).StructuredContent!.Value;
        Assert.Equal(0, empty.GetProperty("totalMatches").GetInt32());
        Assert.True((await tools.FindUsages(id, kind: "typo")).IsError);
        Assert.True((await tools.FindImplementations("IWorker", expectedRevision: "r0")).IsError);
        Assert.True((await tools.SearchLibrary("foo", scope: "bad")).IsError);
    }

    /// <summary>
    /// Only a real invocation can supply behavioural evidence. String literals are excluded.
    /// </summary>
    [Fact]
    public void BehaviourSearchExplainsBoundCalls()
    {
        var index = new LibraryIndex([Analyze("A")]);
        var hit = index.Discover("File.Replace", "Method", 10, 0, "intent").Hits.First();
        Assert.Equal("Persist", hit.Symbol.Name);
        Assert.Contains("Invocation: File.Replace", hit.Evidence);
        Assert.Equal("Persist", index.Search("atomic file replacement", "Method", 10).Results.First().Name);
        Assert.Empty(index.Search("NeedleSecret", null, 10).Results);
        Assert.Empty(index.Discover("File.Replace", "Method", 10, 0, "identifier").Hits);
        Assert.Equal("Persist", index.Search("Perssit", "Method", 10).Results.First().Name);
    }
}
