using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Library.MCP.Tests;

public partial class StdioEndToEndTests
{
    [Fact]
    public async Task Server_ListsToolsAndSearchesTheFixtureLibrary()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var client = await ConnectAsync(Path.Combine("SampleLibrary", "SampleLibrary.csproj"), timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.Equal(
            ["find_extension_methods", "find_usages", "get_namespace", "get_source", "get_symbol", "get_type_members", "get_xaml_example", "list_namespaces", "search_library"],
            tools.Select(t => t.Name).Order(StringComparer.Ordinal));

        var result = await client.CallToolAsync(
            "search_library",
            new Dictionary<string, object?> { ["query"] = "batch" },
            cancellationToken: timeout.Token);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        using var json = JsonDocument.Parse(text);
        Assert.True(json.RootElement.GetProperty("totalMatches").GetInt32() > 0, text);
    }

    [Fact]
    public async Task Server_ResolvesReusableWpfMarkupAndKeepsCSharpNamePrecedence()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var client = await ConnectAsync("ThemeKit.slnx", timeout.Token);
        Task<JsonElement> Call(string tool, Dictionary<string, object?> arguments) => CallAsync(client, tool, arguments, timeout.Token);

        var hits = (await Call("search_library", new() { ["query"] = "AccentButton", ["kind"] = "Style" })).GetProperty("results");
        Assert.Equal(2, hits.GetArrayLength());
        var dark = Assert.Single(hits.EnumerateArray(), h => h.GetProperty("logicalPath").GetString() == "Themes/Dark.xaml");
        var byId = new Dictionary<string, object?> { ["name"] = dark.GetProperty("id").GetString() };
        var details = (await Call("get_symbol", byId)).GetProperty("results")[0];
        Assert.Equal("/ThemeKit;component/Themes/Dark.xaml", details.GetProperty("mergeUri").GetString());
        Assert.Equal("DarkButtons.xaml", Path.GetFileName(details.GetProperty("filePath").GetString()));
        var markup = (await Call("get_source", byId)).GetProperty("source").GetString();
        Assert.StartsWith("<Style ", markup);
        Assert.Contains("ui:ButtonAssist.IsBusy", markup);
        Assert.EndsWith("</Style>", markup);

        var templates = await Call("search_library", new() { ["query"] = "Customer", ["kind"] = "DataTemplate" });
        Assert.Equal("local:Customer", Assert.Single(templates.GetProperty("results").EnumerateArray()).GetProperty("dataType").GetString());
        var implicitStyles = await Call("search_library", new() { ["query"] = "TextBox", ["kind"] = "Style" });
        Assert.False(Assert.Single(implicitStyles.GetProperty("results").EnumerateArray()).TryGetProperty("key", out _));
        var local = await Call("get_symbol", new() { ["name"] = "LocalBrush" });
        Assert.Equal(0, local.GetProperty("totalMatches").GetInt32());

        var view = (await Call("search_library", new() { ["query"] = "CustomersView", ["kind"] = "View" })).GetProperty("results")[0];
        var xaml = await Call("get_source", new() { ["name"] = view.GetProperty("id").GetString() });
        Assert.Contains("<Button ui:ButtonAssist.IsBusy=", xaml.GetProperty("source").GetString());
        var code = await Call("get_source", new() { ["name"] = "CustomersView" });
        Assert.Equal("T:ThemeKit.CustomersView", code.GetProperty("id").GetString());
        Assert.Contains("partial class CustomersView", code.GetProperty("source").GetString());
        var attached = await Call("get_source", new() { ["name"] = "F:ThemeKit.Behaviors.ButtonAssist.IsBusyProperty" });
        Assert.Contains("RegisterAttached", attached.GetProperty("source").GetString());
        var otherProject = await Call("get_symbol", new() { ["name"] = "Batch" });
        Assert.Equal("SampleLibrary", otherProject.GetProperty("results")[0].GetProperty("project").GetString());
    }

    [Fact]
    public async Task Server_ResolvesNestedEnumsNamespacesAndOwnerSpecificMetadata()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var client = await ConnectAsync("ThemeKit.slnx", timeout.Token);
        async Task<JsonElement> Symbol(string name, string? target = null)
        {
            var args = new Dictionary<string, object?> { ["name"] = name };
            if (target is not null) args["targetType"] = target;
            return (await CallAsync(client, "get_symbol", args, timeout.Token)).GetProperty("results")[0];
        }

        var view = await Symbol("xaml:ThemeKit/CustomersView.xaml#view");
        Assert.Equal("ThemeKit", view.GetProperty("clrNamespace").GetString());
        Assert.Equal("ThemeKit", view.GetProperty("assemblyName").GetString());
        Assert.Equal("xmlns:cc=\"clr-namespace:ThemeKit;assembly=ThemeKit\"", view.GetProperty("xmlns").GetString());
        Assert.Equal(view.GetProperty("xmlns").GetString(), (await Symbol("FineGauge")).GetProperty("xmlns").GetString());
        foreach (var alias in new[] { "Gauge.Scale", "Gauge+Scale", "ThemeKit.Gauge+Scale", "T:ThemeKit.Gauge.Scale" })
        {
            var scale = await Symbol(alias);
            Assert.Equal("T:ThemeKit.Gauge.Scale", scale.GetProperty("id").GetString());
            var values = scale.GetProperty("enumMembers").EnumerateArray().ToArray();
            Assert.Equal(["Below", "Next", "Alias", "High"], values.Select(v => v.GetProperty("name").GetString()));
            Assert.Equal([-2L, -1L, -1L, 5000000000L], values.Select(v => v.GetProperty("value").GetInt64()));
        }
        var enumPage = await CallAsync(client, "get_type_members", new() { ["typeName"] = "Gauge+Scale", ["nameContains"] = "High" }, timeout.Token);
        Assert.Contains("5000000000", enumPage.GetProperty("declared")[0].GetProperty("signature").GetString());
        var fullPage = await CallAsync(client, "get_type_members", new() { ["typeName"] = "Gauge.Scale", ["compact"] = false, ["limit"] = 1 }, timeout.Token);
        Assert.Single(fullPage.GetProperty("declared").EnumerateArray());
        Assert.False(fullPage.GetProperty("type").TryGetProperty("enumMembers", out _));
        var source = await CallAsync(client, "get_source", new() { ["name"] = "Gauge+Scale" }, timeout.Token);
        Assert.Contains("enum Scale", source.GetProperty("source").GetString());
        var derived = (await Symbol("FineGauge.Value")).GetProperty("dependencyProperty");
        Assert.Equal(2, derived.GetProperty("defaultValue").GetInt32());
        Assert.True(derived.GetProperty("bindsTwoWayByDefault").GetBoolean());
        Assert.Equal("System.Int32", derived.GetProperty("valueType").GetString());
        Assert.Equal(2, derived.GetProperty("sources").GetArrayLength());
        Assert.Contains("nonnegative", derived.GetProperty("validation").GetProperty("summary").GetString());
        Assert.Contains("100", derived.GetProperty("coercion").GetProperty("summary").GetString());
        var field = (await Symbol("F:ThemeKit.Gauge.ValueProperty", "FineGauge")).GetProperty("dependencyProperty");
        Assert.Equal(derived.GetRawText(), field.GetRawText());
        var external = (await Symbol("FineGauge.DefaultStyleKey")).GetProperty("dependencyProperty");
        Assert.Equal("ThemeKit.FineGauge", external.GetProperty("defaultValue").GetString());
        Assert.Equal(JsonValueKind.Null, external.GetProperty("bindsTwoWayByDefault").ValueKind);
        Assert.False(external.TryGetProperty("bindingAdvice", out _));
        var added = (await Symbol("OtherGauge.Value")).GetProperty("dependencyProperty");
        Assert.Equal(3, added.GetProperty("defaultValue").GetInt32());
        Assert.False(added.GetProperty("bindsTwoWayByDefault").GetBoolean());
        Assert.False(added.TryGetProperty("coercion", out _));
        var attached = (await Symbol("ButtonAssist.IsBusy")).GetProperty("dependencyProperty");
        Assert.False(attached.GetProperty("defaultValue").GetBoolean());
        Assert.Contains("Set Mode=TwoWay", attached.GetProperty("bindingAdvice").GetString());
        var ready = (await Symbol("Gauge.Ready")).GetProperty("dependencyProperty");
        Assert.True(ready.GetProperty("isReadOnly").GetBoolean());
        Assert.Contains("read-only", ready.GetProperty("bindingAdvice").GetString());
        var knownNull = (await Symbol("Gauge.Caption")).GetProperty("dependencyProperty");
        Assert.True(knownNull.GetProperty("defaultValueKnown").GetBoolean());
        Assert.Equal(JsonValueKind.Null, knownNull.GetProperty("defaultValue").ValueKind);
        var dynamic = (await Symbol("Gauge.Dynamic")).GetProperty("dependencyProperty");
        Assert.False(dynamic.GetProperty("defaultValueKnown").GetBoolean());
        Assert.Equal(JsonValueKind.Null, dynamic.GetProperty("bindsTwoWayByDefault").ValueKind);
        Assert.Contains("CreateMetadata", dynamic.GetProperty("defaultValueExpression").GetString());
        Assert.False(dynamic.TryGetProperty("bindingAdvice", out _));
        var samples = (await Symbol("Gauge.Samples")).GetProperty("dependencyProperty");
        Assert.Equal("System.Collections.Generic.List<System.Int32>", samples.GetProperty("valueType").GetString());
        Assert.False(samples.GetProperty("defaultValueKnown").GetBoolean());
        Assert.False(samples.GetProperty("bindsTwoWayByDefault").GetBoolean());
        Assert.Contains("disables data binding", samples.GetProperty("bindingAdvice").GetString());
        Assert.False((await Symbol("SampleLibrary.Batching")).TryGetProperty("xmlns", out _));
    }

    [Fact]
    public async Task Server_ReturnsVerifiedExamplesFromTheSelectedProjects()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var client = await ConnectAsync("ThemeKit.slnx", timeout.Token);
        Task<JsonElement> Usages(string symbol, string language, int limit = 20) =>
            CallAsync(client, "find_usages", new() { ["symbol"] = symbol, ["language"] = language, ["limit"] = limit }, timeout.Token);
        static string Line(JsonElement hit) => File.ReadLines(hit.GetProperty("filePath").GetString()!)
            .ElementAt(hit.GetProperty("line").GetInt32() - 1);

        var values = await Usages("FineGauge.Value", "xaml");
        var hits = values.GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(4, hits.Length);
        Assert.All(hits, h =>
        {
            Assert.Equal("xaml", h.GetProperty("language").GetString());
            Assert.Equal("ThemeKit", h.GetProperty("project").GetString());
            Assert.Contains(Line(h).Trim(), h.GetProperty("snippet").GetString());
        });
        Assert.Contains(hits, h => Line(h).Contains("Property=\"Value\""));
        Assert.Contains(hits, h => Line(h).Contains("ElementName=Reading"));
        Assert.DoesNotContain(hits, h => Line(h).Contains("{Binding Value}\""));
        var limited = await Usages("F:ThemeKit.Gauge.ValueProperty", "xaml", 1);
        Assert.Equal(4, limited.GetProperty("totalMatches").GetInt32());
        Assert.Single(limited.GetProperty("results").EnumerateArray());
        var cs = Assert.Single((await Usages("Gauge.Value", "cs")).GetProperty("results").EnumerateArray());
        Assert.Contains("gauge.Value", Line(cs));
        var typeUsages = (await Usages("FineGauge", "cs")).GetProperty("results").EnumerateArray().ToArray();
        Assert.Contains(typeUsages, h => Line(h).Contains("Reading gauge"));
        var att = (await Usages("ButtonAssist.IsBusy", "xaml")).GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(2, att.Length);
        Assert.Contains(att, h => Path.GetFileName(h.GetProperty("filePath").GetString()) == "DarkButtons.xaml");
        Assert.Empty((await Usages("ButtonAssist.IsBusy", "cs")).GetProperty("results").EnumerateArray());
        Assert.Empty((await Usages("ButtonAssist.SetIsBusy", "xaml")).GetProperty("results").EnumerateArray());
        Assert.Empty((await Usages("ButtonAssist.GetIsBusy", "xaml")).GetProperty("results").EnumerateArray());
        var propElement = Assert.Single((await Usages("Gauge.Caption", "xaml")).GetProperty("results").EnumerateArray());
        Assert.Contains("<kit:Gauge.Caption>", Line(propElement));
        var external = Assert.Single((await Usages("SampleLibrary.Batching", "xaml")).GetProperty("results").EnumerateArray());
        Assert.Contains("x:Type samples:Batching", Line(external));
        var types = (await Usages("Gauge", "xaml")).GetProperty("results").EnumerateArray().ToArray();
        Assert.Contains(types, h => Line(h).TrimStart().StartsWith("theme:Gauge}", StringComparison.Ordinal));
        var loose = Assert.Single((await Usages("OtherGauge", "xaml")).GetProperty("results").EnumerateArray());
        Assert.Equal("Loose.xaml", Path.GetFileName(loose.GetProperty("filePath").GetString()));
        var resource = await CallAsync(client, "get_symbol", new() { ["name"] = "LooseTemplate" }, timeout.Token);
        Assert.Equal(0, resource.GetProperty("totalMatches").GetInt32());
    }

    private static async Task<JsonElement> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments,
        CancellationToken token)
    {
        var result = await client.CallToolAsync(tool, arguments, cancellationToken: token);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        using var json = JsonDocument.Parse(text);
        Assert.False(json.RootElement.TryGetProperty("error", out _), text);
        return json.RootElement.Clone();
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("fts5")]
    public async Task Server_AnswersLookupWorkflowsWithEitherSearchEngine(string engine)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var client = await ConnectAsync("ThemeKit.slnx", timeout.Token, engine);
        Task<JsonElement> Call(string tool, Dictionary<string, object?> args) => CallAsync(client, tool, args, timeout.Token);

        var styles = await Call("search_library", new() { ["query"] = "AccentButton", ["kind"] = "Style" });
        Assert.Contains(styles.GetProperty("results").EnumerateArray(),
            r => r.GetProperty("mergeUri").GetString() == "/ThemeKit;component/Themes/Dark.xaml");
        var extension = await Call("find_extension_methods", new() { ["typeName"] = "System.Collections.Generic.List<int>" });
        Assert.Contains(extension.GetProperty("matches").EnumerateArray(), r =>
            r.GetProperty("method").GetProperty("name").GetString() == "Batch" &&
            r.GetProperty("matchedOn").GetString() == "System.Collections.Generic.IEnumerable");
        foreach (var open in new[] { "IEnumerable<T>", "System.Collections.Generic.IEnumerable`1" })
        {
            var openMatches = await Call("find_extension_methods", new() { ["typeName"] = open });
            Assert.True(openMatches.GetProperty("matches").EnumerateArray()
                .Any(r => r.GetProperty("method").GetProperty("name").GetString() == "Batch"), openMatches.ToString());
        }
        var mixed = await Call("search_library", new() { ["query"] = "alue batch" });
        var mixedNames = mixed.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString()).ToArray();
        Assert.True(mixedNames.Contains("Batch") && mixedNames.Contains("Value"), mixed.ToString());
        var compare = await Call("get_symbol", new() { ["names"] = new[] { "Gauge+Scale", "FineGauge.Vlue", "Batch" } });
        var batch = compare.GetProperty("results");
        Assert.Equal(3, batch.GetArrayLength());
        Assert.Equal(4, batch[0].GetProperty("result").GetProperty("results")[0].GetProperty("enumMembers").GetArrayLength());
        Assert.Contains(batch[1].GetProperty("result").GetProperty("suggestions").EnumerateArray(), s => s.GetProperty("name").GetString() == "Value");
        var method = batch[2].GetProperty("result").GetProperty("results")[0];
        Assert.False(method.TryGetProperty("documentation", out _));
        Assert.False(Path.IsPathRooted(method.GetProperty("filePath").GetString()));

        var members = await Call("get_type_members", new() { ["typeName"] = "FineGauge", ["xamlSettableOnly"] = true,
            ["names"] = new[] { "Value", "Caption", "Ready", "InternalPrecision", "DisplayScale", "ActiveDay" } });
        Assert.Equal(4, members.GetProperty("total").GetInt32());
        Assert.Equal("Value", members.GetProperty("primaryBindingProperty").GetProperty("name").GetString());
        var rows = members.GetProperty("inherited")[0].GetProperty("members");
        var meta = rows.EnumerateArray().Single(r => r.GetProperty("name").GetString() == "Value").GetProperty("dependencyProperty");
        Assert.Equal(2, meta.GetProperty("defaultValue").GetInt32());
        Assert.True(meta.GetProperty("bindsTwoWayByDefault").GetBoolean());
        var enums = members.GetProperty("enumTypes").EnumerateArray().ToArray();
        Assert.Equal(4, enums.Single(e => e.GetProperty("id").GetString() == "T:ThemeKit.Gauge.Scale").GetProperty("enumMembers").GetArrayLength());
        Assert.Contains(enums.Single(e => e.GetProperty("id").GetString() == "T:System.DayOfWeek").GetProperty("enumMembers").EnumerateArray(),
            e => e.GetProperty("name").GetString() == "Friday" && e.GetProperty("value").GetInt32() == 5);
        var attached = await Call("get_type_members", new() { ["typeName"] = "ButtonAssist", ["kind"] = "Property", ["xamlSettableOnly"] = true });
        Assert.Equal("IsBusy", Assert.Single(attached.GetProperty("declared").EnumerateArray()).GetProperty("name").GetString());

        var example = await Call("get_xaml_example", new() { ["type"] = "FineGauge", ["properties"] = new[] { "Value", "Caption" } });
        Assert.Equal("xmlns:kit=\"clr-namespace:ThemeKit;assembly=ThemeKit\"", example.GetProperty("xmlns").GetString());
        Assert.StartsWith("<kit:FineGauge ", example.GetProperty("example").GetProperty("snippet").GetString());
        Assert.Equal("Caption", Assert.Single(example.GetProperty("missingProperties").EnumerateArray()).GetString());
        var source = await Call("get_source", new() { ["name"] = "FineGauge", ["member"] = "IsValueAllowed" });
        Assert.Equal("M:ThemeKit.Gauge.IsValueAllowed(System.Object)", source.GetProperty("id").GetString());
        Assert.Contains("(int)value >= 0", source.GetProperty("source").GetString());
    }

    [Theory]
    [InlineData("fts5")]
    [InlineData("memory")]
    public async Task Server_FindsTheServiceAndItsExactConsumerCallInTwoLookups(string engine)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var client = await ConnectAsync("Ledger.slnx", timeout.Token, engine);
        Task<JsonElement> Call(string tool, Dictionary<string, object?> args) => CallAsync(client, tool, args, timeout.Token);
        var hits = await Call("search_library", new() { ["query"] = "shipment tracking receipt", ["kind"] = "Type", ["limit"] = 1 });
        var type = Assert.Single(hits.GetProperty("results").EnumerateArray());
        Assert.Equal("Journal", type.GetProperty("name").GetString());
        var member = type.GetProperty("matchedMember");
        Assert.Equal("Method", member.GetProperty("kind").GetString());
        Assert.Contains("trackingId", member.GetProperty("signature").GetString());
        var usages = await Call("find_usages", new() { ["symbol"] = member.GetProperty("id").GetString() });
        var hit = Assert.Single(usages.GetProperty("results").EnumerateArray());
        Assert.Equal("LedgerJobs", hit.GetProperty("project").GetString());
        var path = hit.GetProperty("filePath").GetString()!;
        Assert.Equal("ImportRun.cs", Path.GetFileName(path));
        Assert.Equal("journal.Append(shipment);", File.ReadLines(path).ElementAt(hit.GetProperty("line").GetInt32() - 1).Trim());

        var events = await Call("search_library", new() { ["query"] = "recovery durable checkpoint", ["kind"] = "Interface" });
        var recovery = events.GetProperty("results")[0];
        Assert.Equal("IRecoveryFeed", recovery.GetProperty("name").GetString());
        Assert.Equal("Event", recovery.GetProperty("matchedMember").GetProperty("kind").GetString());
        Assert.Equal("E:LedgerKit.ICommitFeed.Sealed", recovery.GetProperty("matchedMember").GetProperty("id").GetString());
        var byEvent = await Call("search_library", new() { ["query"] = "durable checkpoint", ["kind"] = "Event" });
        var notification = Assert.Single(byEvent.GetProperty("results").EnumerateArray());
        Assert.Equal("E:LedgerKit.ICommitFeed.Sealed", notification.GetProperty("id").GetString());
        Assert.Contains("EventHandler", notification.GetProperty("signature").GetString());

        const string genericId = "M:LedgerKit.SequenceChecks.LastConfirmed``1(System.Collections.Generic.IReadOnlyList{``0})";
        var calls = await Call("find_usages", new() { ["symbol"] = genericId, ["language"] = "cs" });
        var source = File.ReadAllLines(path);
        Assert.Equal(["_ = records.LastConfirmed();", "_ = SequenceChecks.LastConfirmed<int>(records);"],
            calls.GetProperty("results").EnumerateArray().Select(r => source[r.GetProperty("line").GetInt32() - 1].Trim()));
        var ambiguous = await Call("find_usages", new() { ["symbol"] = "Journal.Append" });
        Assert.True(ambiguous.GetProperty("ambiguous").GetBoolean());
        var overloads = ambiguous.GetProperty("candidates");
        Assert.Equal(2, overloads.GetArrayLength());
        var note = overloads.EnumerateArray().Single(m => m.GetProperty("signature").GetString()!.Contains("string note"));
        var notes = await Call("find_usages", new() { ["symbol"] = note.GetProperty("id").GetString() });
        var line = Assert.Single(notes.GetProperty("results").EnumerateArray()).GetProperty("line").GetInt32();
        Assert.Equal("journal.Append(\"operator override\");", source[line - 1].Trim());
        var zero = await Call("find_usages", new() { ["symbol"] = "Journal.Rewind" });
        Assert.Empty(zero.GetProperty("results").EnumerateArray());
        var miss = await Call("find_usages", new() { ["symbol"] = "Journal.DoesNotExist" });
        Assert.False(miss.GetProperty("found").GetBoolean());
    }

    private static Task<McpClient> ConnectAsync(string fixturePath, CancellationToken cancellationToken, string engine = "memory", string? notesRoot = null)
    {
        var outputDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var configuration = Path.GetFileName(Path.GetDirectoryName(outputDirectory))!;
        var testsDirectory = Path.GetFullPath(Path.Combine(outputDirectory, "..", "..", ".."));
        var serverDll = Path.GetFullPath(Path.Combine(testsDirectory, "..", "Library.MCP", "bin", configuration, "net10.0", "Library.MCP.dll"));
        var fixture = Path.Combine(testsDirectory, "Fixtures", fixturePath);
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "library-mcp",
            Command = "dotnet",
            Arguments = [serverDll],
            EnvironmentVariables = new Dictionary<string, string?> { ["BASE_LIBRARY_SOLUTION"] = fixture, ["BASE_LIBRARY_SEARCH"] = engine,
                ["BASE_LIBRARY_NOTES"] = notesRoot ?? "" },
        });
        return McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
    }
}
