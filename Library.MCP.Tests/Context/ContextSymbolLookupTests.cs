using System.Text.Json;
using Library.MCP.Indexing;
using Library.MCP.Tools;
using Microsoft.Extensions.Logging.Abstractions;

namespace Library.MCP.Tests;

public sealed class ContextSymbolLookupTests
{
    [Fact]
    public async Task AllCodeLookupsPreferExactLinksAndInheritDeclaringTypeNotes()
    {
        var root = Directory.CreateTempSubdirectory();
        var options = new IndexOptions(Path.Combine(root.FullName, "fixture.slnx"), TimeSpan.FromSeconds(30),
            NoteRoots: [root.FullName]);
        var provider = new IndexProvider(options, (_, _) => Task.FromResult<IReadOnlyList<LoadedProject>>(
            [new("Kit", TestCompilation.Create(("Log.cs", "namespace Kit; public class Log { public void Append() {} }")), [])]),
            NullLogger<IndexProvider>.Instance);
        try
        {
            var notes = new (string Name, string Id)[]
            {
                ("a-type-pattern", "T:Kit.*"), ("b-method-pattern", "M:Kit.Log.Append*"),
                ("c-type", "T:Kit.Log"), ("d-method", "M:Kit.Log.Append"), ("e-broken", "T:Kit.Missing")
            };
            foreach (var (name, id) in notes)
                await File.WriteAllTextAsync(Path.Combine(root.FullName, name + ".md"),
                    $"---\nsymbols:\n  - {id}\n---\n# {name}\n\nSome guidance.");
            await provider.StartAsync(default);
            var tools = new LibraryTools(provider, options, NullLogger<LibraryTools>.Instance);

            static string[] Links(JsonElement hit) => hit.GetProperty("context").EnumerateArray()
                .Select(c => Assert.IsType<string>(c.GetProperty("id").GetString())).ToArray();
            string[] memberLinks = ["d-method", "c-type", "b-method-pattern"];
            foreach (var detail in new[] { "compact", "full" })
            {
                using var result = JsonDocument.Parse(await tools.GetSymbol(names: ["M:Kit.Log.Append", "T:Kit.Log"], detail: detail));
                var batch = result.RootElement.GetProperty("results");
                Assert.Equal(memberLinks, Links(batch[0].GetProperty("result").GetProperty("results")[0]));
                Assert.Equal(["c-type", "a-type-pattern"], Links(batch[1].GetProperty("result").GetProperty("results")[0]));
            }
            using var usages = JsonDocument.Parse(await tools.FindUsages("M:Kit.Log.Append"));
            Assert.Equal(memberLinks, Links(usages.RootElement));
            using var members = JsonDocument.Parse(await tools.GetTypeMembers("T:Kit.Log"));
            Assert.Equal(["c-type", "a-type-pattern"], Links(members.RootElement));
        }
        finally
        {
            await provider.StopAsync(default);
            root.Delete(true);
        }
    }
}
