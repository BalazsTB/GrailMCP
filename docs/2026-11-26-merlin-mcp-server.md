# Merlin MCP Server Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build `Merlin.MCP`, a local stdio MCP server that indexes the public API of the Merlin base library (`Labman.Merlin`) with Roslyn and gives coding agents 7 tools to search and inspect it.

**Architecture:** At startup, a hosted `IndexProvider` starts a background task. The task opens the configured `.csproj`/`.sln`/`.slnx` with `MSBuildWorkspace` (`SolutionLoader`) and converts each `Compilation` into immutable `LibrarySymbol` records (`SymbolExtractor`). It then builds an in-memory `LibraryIndex`. `LibraryTools` exposes 7 MCP tools. Each tool waits for the index (maximum 120 s) and returns compact JSON. Logs go to stderr. stdout carries only the MCP protocol.

**Tech Stack:** .NET 10 (`net10.0`), ModelContextProtocol 2.4.0, Microsoft.Extensions.Hosting 11.0.0, Microsoft.CodeAnalysis.CSharp.Workspaces 5.12.0, Microsoft.CodeAnalysis.Workspaces.MSBuild 5.12.0, xUnit 2.9.3.

**Spec:** `docs\superpowers\specs\2026-11-26-merlin-mcp-server-design.md`

## Global Constraints

- Repository root: `C:\Users\bbodi\source\repos\MerlinMCPServer`. Run every command from this folder in PowerShell.
- This folder is **not** a git repository, and the user declined `git init`. There are no commit steps.
- Copy every code block **verbatim**. All code in this plan was compiled and tested before the plan was written: 103 tests pass, and an acceptance run against `Labman.Merlin64.csproj` succeeded.
- Target framework `net10.0` for all projects. `ImplicitUsings` and `Nullable` are enabled.
- Package versions (exact): `ModelContextProtocol` 2.4.0, `Microsoft.Extensions.Hosting` 11.0.0, `Microsoft.CodeAnalysis.CSharp.Workspaces` 5.12.0, `Microsoft.CodeAnalysis.Workspaces.MSBuild` 5.12.0, `Microsoft.NET.Test.Sdk` 18.11.0, `xunit` 2.9.3, `xunit.runner.visualstudio` 3.1.4.
- Do **not** use `Microsoft.Build.Locator` or call `MSBuildLocator.RegisterDefaults()`. Roslyn 5.x runs MSBuild out of process (BuildHost).
- Configuration: the environment variable `BASE_LIBRARY_SOLUTION` only. The value is the path of a `.csproj`, `.sln` or `.slnx` file.
- Indexed symbols: public types, plus their public, protected and protected internal members. Protected members of sealed types are excluded.
- All logging goes to stderr (`LogToStandardErrorThreshold = LogLevel.Trace`).
- JSON output: `JsonSerializerDefaults.Web` (camelCase), `JsonIgnoreCondition.WhenWritingNull`, `JavaScriptEncoder.UnsafeRelaxedJsonEscaping`.
- Namespaces: `Merlin.MCP.DataModels`, `Merlin.MCP.Indexing`, `Merlin.MCP.Tools`, `Merlin.MCP.Configuration`. Tests: `Merlin.MCP.Tests`.
- The test project is the sibling folder `Merlin.MCP.Tests\`. It must not be inside `Merlin.MCP\`, because SDK globbing would compile it into the server.
- Publish framework-dependent, **not** single-file. `MSBuildWorkspace` needs its `BuildHost-*` folders next to the DLL.
- A build error is the expected "red" state when a test refers to a type that does not exist yet.

---

## File Structure

| File | Responsibility | Task |
|---|---|---|
| `Merlin.MCP\Merlin.MCP.csproj` | Server project. Remove the Locator package and the empty `Folder` item. | 1 |
| `Merlin.MCP\Merlin.MCP.slnx` | Solution with the server and the test project. | 1 |
| `Merlin.MCP\Program.cs` | Temporary stub (Task 1). Final host: config check, logging, DI, MCP server (Task 6). | 1, 6 |
| `Merlin.MCP\DataModels\LibrarySymbol.cs` | `LibrarySymbol` record and `LibrarySymbolKinds` constants. | 1 |
| `Merlin.MCP\Indexing\DocumentationText.cs` | Doc-comment XML to plain summary and search text. | 1 |
| `Merlin.MCP\Indexing\SymbolExtractor.cs` | `Compilation` to `LibrarySymbol` records (inclusion rules, signature, spans). | 2 |
| `Merlin.MCP\Indexing\TypeNames.cs` | Normalizes type names that agents pass (`string`, `List<int>`, `global::`). | 3 |
| `Merlin.MCP\Indexing\SearchScorer.cs` | Query terms and keyword score. | 3 |
| `Merlin.MCP\Indexing\LibraryIndex.cs` | Immutable lookups: search, resolve, namespaces, extensions, members. | 3 |
| `Merlin.MCP\Indexing\SolutionLoader.cs` | `MSBuildWorkspace` load, project selection, forced doc parsing. | 4 |
| `Merlin.MCP\Indexing\IndexProvider.cs` | `IIndexSource`, `IndexOptions`, background build as `IHostedService`. | 4 |
| `Merlin.MCP\Tools\SymbolViews.cs` | JSON view records (brief, member, full, error). | 5 |
| `Merlin.MCP\Tools\SourceReader.cs` | Reads declaration source for `get_source`. | 5 |
| `Merlin.MCP\Tools\LibraryTools.cs` | The 7 MCP tools. | 5 |
| `Merlin.MCP\Configuration\ConfigValidator.cs` | Validates `BASE_LIBRARY_SOLUTION`. | 6 |
| `README.md` | Publish and client configuration. | 6 |
| `Merlin.MCP.Tests\Merlin.MCP.Tests.csproj` | xUnit test project. | 1, 4 |
| `Merlin.MCP.Tests\TestCompilation.cs` | Helper: in-memory compilations. | 2 |
| `Merlin.MCP.Tests\TestSymbols.cs` | Helper: `LibrarySymbol` test values. | 3 |
| `Merlin.MCP.Tests\Fixtures\SampleLibrary.slnx`, `Fixtures\SampleLibrary\*` | Small real project for the loader and end-to-end tests. | 4 |
| `Merlin.MCP.Tests\*Tests.cs` | One test class per component. | 1–6 |

---

### Task 1: Project setup, data model and documentation text

**Files:**
- Modify: `Merlin.MCP\Merlin.MCP.csproj` (replace the whole file)
- Modify: `Merlin.MCP\Merlin.MCP.slnx` (replace the whole file)
- Modify: `Merlin.MCP\Program.cs` (replace with a temporary stub)
- Create: `Merlin.MCP\DataModels\LibrarySymbol.cs`
- Create: `Merlin.MCP\Indexing\DocumentationText.cs`
- Create: `Merlin.MCP.Tests\Merlin.MCP.Tests.csproj`
- Test: `Merlin.MCP.Tests\DocumentationTextTests.cs`

**Interfaces:**
- Consumes: nothing.
- Produces:
  - `Merlin.MCP.DataModels.LibrarySymbol`: a `sealed record` with these positional parameters, in this order: `string Id, string Name, string FullName, string Namespace, string Kind, string Accessibility, string Signature, string Summary, string Documentation, string SearchText, string? ContainingTypeId, bool IsStatic, bool IsAbstract, bool IsVirtual, bool IsOverride, bool IsSealed, string? ObsoleteMessage, string Project, string? FilePath, int? StartLine, int? EndLine, IReadOnlyList<string> OtherFilePaths, IReadOnlyList<string> BaseTypes, IReadOnlyList<string> Interfaces, bool IsExtension, string? ReceiverTypeKey, bool IsGenericReceiver`. It also has the property `bool IsType`.
  - `Merlin.MCP.DataModels.LibrarySymbolKinds`: string constants `Class`, `Struct`, `Interface`, `Enum`, `Delegate`, `Method`, `Constructor`, `Property`, `Field`, `Event`, `EnumMember`, and `static bool IsTypeKind(string kind)`.
  - `Merlin.MCP.Indexing.DocumentationText`: `static string GetSummary(string? xml)`, `static string GetSearchText(string? xml)` (lowercase), `static string CrefName(string cref)`.

- [ ] **Step 1: Replace the server project file**

Remove the `Microsoft.Build.Locator` package and the empty `Folder` item. Replace the content of `Merlin.MCP\Merlin.MCP.csproj` with:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.CodeAnalysis.CSharp.Workspaces" Version="5.12.0" />
    <PackageReference Include="Microsoft.CodeAnalysis.Workspaces.MSBuild" Version="5.12.0" />
    <PackageReference Include="Microsoft.Extensions.Hosting" Version="11.0.0" />
    <PackageReference Include="ModelContextProtocol" Version="2.4.0" />
  </ItemGroup>

</Project>
```

- [ ] **Step 2: Replace `Program.cs` with a temporary stub**

The current `Program.cs` refers to types that do not exist, so the project does not compile. Task 6 replaces this stub with the real host. Replace the content of `Merlin.MCP\Program.cs` with:

```csharp
// Temporary entry point. Task 6 replaces it with the MCP host.
Console.Error.WriteLine("Merlin.MCP is not implemented yet.");
return 1;
```

- [ ] **Step 3: Create the test project**

Create `Merlin.MCP.Tests\Merlin.MCP.Tests.csproj`. Task 4 adds a reference to a fixture project. The `Fixtures\**` removal keeps fixture source files out of the test assembly.

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
  </PropertyGroup>

  <ItemGroup>
    <Compile Remove="Fixtures\**" />
    <None Remove="Fixtures\**" />
  </ItemGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.CodeAnalysis.Workspaces.MSBuild" Version="5.12.0" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.11.0" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\Merlin.MCP\Merlin.MCP.csproj" />
  </ItemGroup>

  <ItemGroup>
    <Using Include="Xunit" />
  </ItemGroup>

</Project>
```

- [ ] **Step 4: Add the test project to the solution**

Replace the content of `Merlin.MCP\Merlin.MCP.slnx` with:

```xml
<Solution>
  <Project Path="Merlin.MCP.csproj" />
  <Project Path="../Merlin.MCP.Tests/Merlin.MCP.Tests.csproj" />
</Solution>
```

- [ ] **Step 5: Create the data model**

This is a plain record with no behavior of its own. The extractor and index tests cover it. Create `Merlin.MCP\DataModels\LibrarySymbol.cs`:

```csharp
namespace Merlin.MCP.DataModels;

/// <summary>One public symbol of the indexed library.</summary>
public sealed record LibrarySymbol(
    string Id,
    string Name,
    string FullName,
    string Namespace,
    string Kind,
    string Accessibility,
    string Signature,
    string Summary,
    string Documentation,
    string SearchText,
    string? ContainingTypeId,
    bool IsStatic,
    bool IsAbstract,
    bool IsVirtual,
    bool IsOverride,
    bool IsSealed,
    string? ObsoleteMessage,
    string Project,
    string? FilePath,
    int? StartLine,
    int? EndLine,
    IReadOnlyList<string> OtherFilePaths,
    IReadOnlyList<string> BaseTypes,
    IReadOnlyList<string> Interfaces,
    bool IsExtension,
    string? ReceiverTypeKey,
    bool IsGenericReceiver)
{
    public bool IsType => LibrarySymbolKinds.IsTypeKind(Kind);
}

/// <summary>The values of <see cref="LibrarySymbol.Kind"/>.</summary>
public static class LibrarySymbolKinds
{
    public const string Class = "Class";
    public const string Struct = "Struct";
    public const string Interface = "Interface";
    public const string Enum = "Enum";
    public const string Delegate = "Delegate";
    public const string Method = "Method";
    public const string Constructor = "Constructor";
    public const string Property = "Property";
    public const string Field = "Field";
    public const string Event = "Event";
    public const string EnumMember = "EnumMember";

    public static bool IsTypeKind(string kind) =>
        kind is Class or Struct or Interface or Enum or Delegate;
}
```

- [ ] **Step 6: Write the failing documentation-text tests**

Create `Merlin.MCP.Tests\DocumentationTextTests.cs`:

```csharp
using Merlin.MCP.Indexing;

namespace Merlin.MCP.Tests;

public class DocumentationTextTests
{
    [Fact]
    public void GetSummary_ReturnsCollapsedSummaryText()
    {
        const string xml = """
            <member name="M:Ns.Batch">
              <summary>
                Splits a collection
                into batches.
              </summary>
              <remarks>Not part of the summary.</remarks>
            </member>
            """;

        Assert.Equal("Splits a collection into batches.", DocumentationText.GetSummary(xml));
    }

    [Fact]
    public void GetSummary_ReplacesInlineReferencesWithNames()
    {
        const string xml =
            "<summary>Calls <see cref=\"M:Ns.Widget.Run(System.Int32)\"/> with <paramref name=\"count\"/>, " +
            "returns <see langword=\"null\"/> or <c>Items</c> of <see cref=\"T:System.Collections.Generic.List`1\"/>.</summary>";

        Assert.Equal("Calls Run with count, returns null or Items of List.", DocumentationText.GetSummary(xml));
    }

    [Fact]
    public void GetSummary_UsesInnerTextOfSeeWithContent()
    {
        const string xml = "<summary>See <see href=\"https://example.com\">the manual</see>.</summary>";

        Assert.Equal("See the manual.", DocumentationText.GetSummary(xml));
    }

    [Fact]
    public void GetSummary_StripsTagsFromMalformedXml()
    {
        Assert.Equal("Broken text", DocumentationText.GetSummary("<summary>Broken <b>text</summary>"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<member name=\"M:Ns.Run\"></member>")]
    public void GetSummary_ReturnsEmptyWhenThereIsNoSummary(string? xml)
    {
        Assert.Equal("", DocumentationText.GetSummary(xml));
    }

    [Fact]
    public void GetSearchText_CombinesSummaryRemarksParamsAndReturnsInLowercase()
    {
        const string xml =
            "<summary>Splits</summary><remarks>Bulk Database</remarks><param name=\"size\">Batch Size</param>" +
            "<returns>The Batches</returns><example>IGNORED</example>";

        Assert.Equal("splits bulk database batch size the batches", DocumentationText.GetSearchText(xml));
    }

    [Theory]
    [InlineData("M:Ns.Widget.Run(System.Int32)", "Run")]
    [InlineData("T:System.Collections.Generic.List`1", "List")]
    [InlineData("M:Ns.Widget.#ctor", "Widget")]
    [InlineData("P:Ns.Widget.Title", "Title")]
    [InlineData("Widget", "Widget")]
    public void CrefName_ReturnsTheSimpleName(string cref, string expected)
    {
        Assert.Equal(expected, DocumentationText.CrefName(cref));
    }
}
```

- [ ] **Step 7: Run the tests to verify that they fail**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~DocumentationTextTests"`

Expected: the build fails with `error CS0234` (namespace `Merlin.MCP.Indexing` does not exist) or `error CS0103` (`DocumentationText` does not exist).

- [ ] **Step 8: Implement `DocumentationText`**

Create `Merlin.MCP\Indexing\DocumentationText.cs`:

```csharp
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Merlin.MCP.Indexing;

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
```

- [ ] **Step 9: Run the tests to verify that they pass**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~DocumentationTextTests"`

Expected: `Passed!` with `Failed: 0` and `Passed: 13` (the runner pads the numbers with spaces).

- [ ] **Step 10: Run the full suite**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx`

Expected: `Passed: 13`, with no build warnings.

---

### Task 2: Symbol extraction

**Files:**
- Create: `Merlin.MCP\Indexing\SymbolExtractor.cs`
- Create: `Merlin.MCP.Tests\TestCompilation.cs` (test helper)
- Test: `Merlin.MCP.Tests\SymbolExtractorTests.cs`

**Interfaces:**
- Consumes: `LibrarySymbol`, `LibrarySymbolKinds` and `DocumentationText` (Task 1).
- Produces:
  - `Merlin.MCP.Indexing.SymbolExtractor.Extract(Compilation compilation) : IReadOnlyList<LibrarySymbol>`. `Project` is the compilation's `AssemblyName`. The spec sections 5.1–5.4 define inclusion, signature, documentation and span.
  - Test helper `Merlin.MCP.Tests.TestCompilation`:
    - `Create(params (string Path, string Code)[] files) : Compilation`. This is an in-memory compilation named `TestLibrary` with `DocumentationMode.Parse`.
    - `Extract(params (string Path, string Code)[] files) : IReadOnlyList<LibrarySymbol>`.
    - `LineOf(string code, string text) : int`, which returns a 1-based line number.

- [ ] **Step 1: Create the compilation test helper**

Create `Merlin.MCP.Tests\TestCompilation.cs`:

```csharp
using Merlin.MCP.DataModels;
using Merlin.MCP.Indexing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Merlin.MCP.Tests;

/// <summary>Builds in-memory compilations for extractor tests.</summary>
internal static class TestCompilation
{
    private static readonly MetadataReference[] References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path =>
            {
                var name = Path.GetFileNameWithoutExtension(path);
                return name.StartsWith("System", StringComparison.Ordinal) || name is "mscorlib" or "netstandard";
            })
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();

    /// <param name="files">Pairs of file path and source code.</param>
    public static Compilation Create(params (string Path, string Code)[] files)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest, DocumentationMode.Parse);
        var trees = files.Select(f => CSharpSyntaxTree.ParseText(f.Code, parseOptions, f.Path));
        return CSharpCompilation.Create(
            "TestLibrary",
            trees,
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    public static IReadOnlyList<LibrarySymbol> Extract(params (string Path, string Code)[] files) =>
        SymbolExtractor.Extract(Create(files));

    /// <summary>1-based number of the first line that contains <paramref name="text"/>.</summary>
    public static int LineOf(string code, string text)
    {
        var lines = code.Replace("\r\n", "\n").Split('\n');
        var index = Array.FindIndex(lines, line => line.Contains(text, StringComparison.Ordinal));
        if (index < 0)
            throw new ArgumentException($"Text not found: {text}");
        return index + 1;
    }
}
```

- [ ] **Step 2: Write the failing extractor tests**

Create `Merlin.MCP.Tests\SymbolExtractorTests.cs`:

```csharp
using Merlin.MCP.DataModels;

namespace Merlin.MCP.Tests;

public class SymbolExtractorTests
{
    private const string WidgetsCode = """
        using System;
        using System.CodeDom.Compiler;
        using System.Collections.Generic;

        namespace Sample.Widgets
        {
            public abstract class WidgetBase
            {
                public abstract void Draw();
            }

            /// <summary>A widget that runs work.</summary>
            /// <remarks>Used by the bulk processor.</remarks>
            public class Widget : WidgetBase, IDisposable
            {
                public Widget() { }

                /// <summary>Runs the widget.</summary>
                /// <param name="count">How many times.</param>
                public void Run(int count = 1) { }

                protected virtual void OnRun() { }
                protected internal int Counter;
                internal void Hidden() { }
                private void Secret() { }
                public string Title { get; set; } = "";
                public event EventHandler? Changed;

                [Obsolete("Use Run instead.")]
                public void Start() { }

                [Obsolete]
                public void Stop() { }

                public static Widget operator +(Widget a, Widget b) => a;
                public override void Draw() { }
                public void Dispose() { }

                public class Nested { }
                private class PrivateNested { }
            } // Widget end

            public sealed class Locked
            {
                protected void Guarded() { }
                public void Open() { }
            }

            internal class InternalType
            {
                public void Visible() { }
            }

            [GeneratedCode("tool", "1.0")]
            public class GeneratedType { }

            public enum Mode { Off, On }

            public static class WidgetExtensions
            {
                /// <summary>Splits items into batches.</summary>
                public static IEnumerable<IReadOnlyList<T>> Batch<T>(this IEnumerable<T> source, int size) => throw new NotImplementedException();
                public static void Reset(this Widget widget) { }
                public static T Clone<T>(this T value) where T : class => value;
                public static int Sum(this int[] values) => 0;
            }
        }

        public class GlobalThing { }
        """;

    private const string ShellCode = """
        namespace Sample.Ui
        {
            /// <summary>The main shell.</summary>
            public partial class Shell
            {
                public void Show() { }
            }
        }
        """;

    private const string ShellPart2Code = """
        namespace Sample.Ui
        {
            public partial class Shell
            {
                public void Hide() { }
            }
        }
        """;

    private const string GeneratedCode = """
        namespace Sample.Ui
        {
            public partial class Shell
            {
                public void FromXaml() { }
            }

            public class GeneratedOnly { }
        }
        """;

    private static readonly IReadOnlyList<LibrarySymbol> Symbols = TestCompilation.Extract(
        ("Widgets.cs", WidgetsCode),
        ("Window.g.cs", GeneratedCode),
        ("Shell.cs", ShellCode),
        ("Shell.Part2.cs", ShellPart2Code));

    private static LibrarySymbol Get(string id) => Assert.Single(Symbols, s => s.Id == id);

    [Fact]
    public void Extract_IncludesPublicProtectedAndProtectedInternalMembers()
    {
        var members = Symbols
            .Where(s => s.ContainingTypeId == "T:Sample.Widgets.Widget" && !s.IsType)
            .Select(s => s.Id)
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            [
                "E:Sample.Widgets.Widget.Changed",
                "F:Sample.Widgets.Widget.Counter",
                "M:Sample.Widgets.Widget.#ctor",
                "M:Sample.Widgets.Widget.Dispose",
                "M:Sample.Widgets.Widget.Draw",
                "M:Sample.Widgets.Widget.OnRun",
                "M:Sample.Widgets.Widget.Run(System.Int32)",
                "M:Sample.Widgets.Widget.Start",
                "M:Sample.Widgets.Widget.Stop",
                "P:Sample.Widgets.Widget.Title",
            ],
            members);
    }

    [Theory]
    [InlineData("T:Sample.Widgets.InternalType")]
    [InlineData("M:Sample.Widgets.InternalType.Visible")]
    [InlineData("T:Sample.Widgets.Widget.PrivateNested")]
    [InlineData("T:Sample.Widgets.GeneratedType")]
    [InlineData("M:Sample.Widgets.Locked.Guarded")]
    [InlineData("M:Sample.Ui.Shell.FromXaml")]
    [InlineData("T:Sample.Ui.GeneratedOnly")]
    public void Extract_ExcludesHiddenAndGeneratedSymbols(string id)
    {
        Assert.DoesNotContain(Symbols, s => s.Id == id);
    }

    [Fact]
    public void Extract_IncludesNestedTypesEnumMembersAndGlobalTypes()
    {
        var nested = Get("T:Sample.Widgets.Widget.Nested");
        Assert.Equal("Sample.Widgets.Widget.Nested", nested.FullName);
        Assert.Equal("T:Sample.Widgets.Widget", nested.ContainingTypeId);

        Assert.Equal(LibrarySymbolKinds.EnumMember, Get("F:Sample.Widgets.Mode.On").Kind);
        Assert.Equal(LibrarySymbolKinds.Enum, Get("T:Sample.Widgets.Mode").Kind);
        Assert.Equal("", Get("T:GlobalThing").Namespace);
        Get("M:Sample.Widgets.Locked.Open");
    }

    [Fact]
    public void Extract_SetsNamesKindsAndAccessibility()
    {
        var constructor = Get("M:Sample.Widgets.Widget.#ctor");
        Assert.Equal("Widget", constructor.Name);
        Assert.Equal("Sample.Widgets.Widget.Widget", constructor.FullName);
        Assert.Equal(LibrarySymbolKinds.Constructor, constructor.Kind);

        var run = Get("M:Sample.Widgets.Widget.Run(System.Int32)");
        Assert.Equal("Run", run.Name);
        Assert.Equal("Sample.Widgets.Widget.Run", run.FullName);
        Assert.Equal("Sample.Widgets", run.Namespace);
        Assert.Equal(LibrarySymbolKinds.Method, run.Kind);
        Assert.Equal("Public", run.Accessibility);
        Assert.Equal("TestLibrary", run.Project);

        Assert.Equal("ProtectedInternal", Get("F:Sample.Widgets.Widget.Counter").Accessibility);
        Assert.Equal(LibrarySymbolKinds.Field, Get("F:Sample.Widgets.Widget.Counter").Kind);
        Assert.Equal("Protected", Get("M:Sample.Widgets.Widget.OnRun").Accessibility);
        Assert.Equal(LibrarySymbolKinds.Property, Get("P:Sample.Widgets.Widget.Title").Kind);
        Assert.Equal(LibrarySymbolKinds.Event, Get("E:Sample.Widgets.Widget.Changed").Kind);
        Assert.Equal(LibrarySymbolKinds.Class, Get("T:Sample.Widgets.Widget").Kind);
    }

    [Fact]
    public void Extract_SetsModifiers()
    {
        Assert.True(Get("M:Sample.Widgets.Widget.OnRun").IsVirtual);
        Assert.True(Get("M:Sample.Widgets.Widget.Draw").IsOverride);
        Assert.True(Get("M:Sample.Widgets.WidgetBase.Draw").IsAbstract);
        Assert.True(Get("T:Sample.Widgets.Locked").IsSealed);
        Assert.True(Get("T:Sample.Widgets.WidgetExtensions").IsStatic);
        Assert.False(Get("M:Sample.Widgets.Widget.Run(System.Int32)").IsStatic);
    }

    [Fact]
    public void Extract_CreatesReadableSignatures()
    {
        Assert.Contains("Run(int count = 1)", Get("M:Sample.Widgets.Widget.Run(System.Int32)").Signature);
        Assert.Contains("class Widget", Get("T:Sample.Widgets.Widget").Signature);
        Assert.Contains(
            "Batch<T>(this IEnumerable<T> source, int size)",
            Get("M:Sample.Widgets.WidgetExtensions.Batch``1(System.Collections.Generic.IEnumerable{``0},System.Int32)").Signature);
        Assert.Contains("where T : class", Get("M:Sample.Widgets.WidgetExtensions.Clone``1(``0)").Signature);
    }

    [Fact]
    public void Extract_ReadsDocumentation()
    {
        var widget = Get("T:Sample.Widgets.Widget");
        Assert.Equal("A widget that runs work.", widget.Summary);
        Assert.Contains("<remarks>Used by the bulk processor.</remarks>", widget.Documentation);
        Assert.Contains("used by the bulk processor.", widget.SearchText);

        var run = Get("M:Sample.Widgets.Widget.Run(System.Int32)");
        Assert.Equal("Runs the widget.", run.Summary);
        Assert.Contains("how many times.", run.SearchText);
        Assert.Equal("", Get("M:Sample.Widgets.Widget.OnRun").Summary);
    }

    [Fact]
    public void Extract_ReadsObsoleteMessages()
    {
        Assert.Equal("Use Run instead.", Get("M:Sample.Widgets.Widget.Start").ObsoleteMessage);
        Assert.Equal("", Get("M:Sample.Widgets.Widget.Stop").ObsoleteMessage);
        Assert.Null(Get("M:Sample.Widgets.Widget.Run(System.Int32)").ObsoleteMessage);
    }

    [Fact]
    public void Extract_ListsBaseTypesAndInterfaces()
    {
        var widget = Get("T:Sample.Widgets.Widget");

        Assert.Equal(["Sample.Widgets.WidgetBase", "System.Object"], widget.BaseTypes);
        Assert.Equal(["System.IDisposable"], widget.Interfaces);
        Assert.Empty(Get("M:Sample.Widgets.Widget.Run(System.Int32)").BaseTypes);
    }

    [Fact]
    public void Extract_DescribesExtensionMethodReceivers()
    {
        var batch = Get("M:Sample.Widgets.WidgetExtensions.Batch``1(System.Collections.Generic.IEnumerable{``0},System.Int32)");
        Assert.True(batch.IsExtension);
        Assert.Equal("System.Collections.Generic.IEnumerable", batch.ReceiverTypeKey);
        Assert.False(batch.IsGenericReceiver);

        Assert.Equal("Sample.Widgets.Widget", Get("M:Sample.Widgets.WidgetExtensions.Reset(Sample.Widgets.Widget)").ReceiverTypeKey);
        Assert.Equal("System.Int32", Get("M:Sample.Widgets.WidgetExtensions.Sum(System.Int32[])").ReceiverTypeKey);

        var clone = Get("M:Sample.Widgets.WidgetExtensions.Clone``1(``0)");
        Assert.True(clone.IsExtension);
        Assert.Null(clone.ReceiverTypeKey);
        Assert.True(clone.IsGenericReceiver);

        var run = Get("M:Sample.Widgets.Widget.Run(System.Int32)");
        Assert.False(run.IsExtension);
        Assert.False(run.IsGenericReceiver);
    }

    [Fact]
    public void Extract_DeclarationSpanStartsAtDocCommentOrAttribute()
    {
        var run = Get("M:Sample.Widgets.Widget.Run(System.Int32)");
        Assert.Equal("Widgets.cs", run.FilePath);
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "<summary>Runs the widget."), run.StartLine);
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "public void Run("), run.EndLine);

        var start = Get("M:Sample.Widgets.Widget.Start");
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "[Obsolete(\"Use Run instead.\")]"), start.StartLine);
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "public void Start()"), start.EndLine);

        var counter = Get("F:Sample.Widgets.Widget.Counter");
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "protected internal int Counter"), counter.StartLine);
        Assert.Equal(counter.StartLine, counter.EndLine);

        var widget = Get("T:Sample.Widgets.Widget");
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "<summary>A widget that runs work."), widget.StartLine);
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "} // Widget end"), widget.EndLine);
    }

    [Fact]
    public void Extract_UsesFirstNonGeneratedFileForPartialTypes()
    {
        var shell = Get("T:Sample.Ui.Shell");

        Assert.Equal("Shell.cs", shell.FilePath);
        Assert.Equal(["Shell.Part2.cs"], shell.OtherFilePaths);
        Assert.Equal("The main shell.", shell.Summary);
        Assert.Equal("Shell.Part2.cs", Get("M:Sample.Ui.Shell.Hide").FilePath);
        Assert.Empty(Get("M:Sample.Ui.Shell.Show").OtherFilePaths);
    }
}
```

- [ ] **Step 3: Run the tests to verify that they fail**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~SymbolExtractorTests"`

Expected: the build fails with `error CS0103: The name 'SymbolExtractor' does not exist in the current context`.

- [ ] **Step 4: Implement `SymbolExtractor`**

Create `Merlin.MCP\Indexing\SymbolExtractor.cs`:

```csharp
using Merlin.MCP.DataModels;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Merlin.MCP.Indexing;

/// <summary>Converts the public API of one compilation into <see cref="LibrarySymbol"/> records.</summary>
public static class SymbolExtractor
{
    private static readonly SymbolDisplayFormat FullNameFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.None);

    private static readonly SymbolDisplayFormat SignatureFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters
            | SymbolDisplayGenericsOptions.IncludeTypeConstraints
            | SymbolDisplayGenericsOptions.IncludeVariance,
        memberOptions: SymbolDisplayMemberOptions.IncludeAccessibility
            | SymbolDisplayMemberOptions.IncludeModifiers
            | SymbolDisplayMemberOptions.IncludeType
            | SymbolDisplayMemberOptions.IncludeParameters
            | SymbolDisplayMemberOptions.IncludeContainingType
            | SymbolDisplayMemberOptions.IncludeConstantValue
            | SymbolDisplayMemberOptions.IncludeRef,
        kindOptions: SymbolDisplayKindOptions.IncludeTypeKeyword,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType
            | SymbolDisplayParameterOptions.IncludeName
            | SymbolDisplayParameterOptions.IncludeDefaultValue
            | SymbolDisplayParameterOptions.IncludeParamsRefOut
            | SymbolDisplayParameterOptions.IncludeExtensionThis,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    public static IReadOnlyList<LibrarySymbol> Extract(Compilation compilation)
    {
        var symbols = new List<LibrarySymbol>();
        VisitNamespace(compilation.Assembly.GlobalNamespace, compilation.AssemblyName ?? "", symbols);
        return symbols;
    }

    private static void VisitNamespace(INamespaceSymbol ns, string project, List<LibrarySymbol> symbols)
    {
        foreach (var child in ns.GetNamespaceMembers())
            VisitNamespace(child, project, symbols);

        foreach (var type in ns.GetTypeMembers())
            VisitType(type, project, symbols);
    }

    private static void VisitType(INamedTypeSymbol type, string project, List<LibrarySymbol> symbols)
    {
        if (type.DeclaredAccessibility != Accessibility.Public || type.IsImplicitlyDeclared || !IsIndexable(type))
            return;

        symbols.Add(Create(type, project));

        foreach (var member in type.GetMembers())
        {
            if (member is INamedTypeSymbol nested)
                VisitType(nested, project, symbols);
            else if (IsIncludedMember(member, type) && IsIndexable(member))
                symbols.Add(Create(member, project));
        }
    }

    private static bool IsIncludedMember(ISymbol member, INamedTypeSymbol type)
    {
        if (member.IsImplicitlyDeclared)
            return false;

        var visible = member.DeclaredAccessibility switch
        {
            Accessibility.Public => true,
            Accessibility.Protected or Accessibility.ProtectedOrInternal => !type.IsSealed,
            _ => false,
        };

        return visible && member switch
        {
            IMethodSymbol method => method.MethodKind is MethodKind.Ordinary or MethodKind.Constructor,
            IPropertySymbol or IFieldSymbol or IEventSymbol => true,
            _ => false,
        };
    }

    private static bool IsIndexable(ISymbol symbol) =>
        !symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute")
        && SourceReferences(symbol).Any();

    private static IEnumerable<SyntaxReference> SourceReferences(ISymbol symbol) =>
        symbol.DeclaringSyntaxReferences.Where(r => !IsGeneratedPath(r.SyntaxTree.FilePath));

    private static bool IsGeneratedPath(string path) =>
        path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase);

    private static LibrarySymbol Create(ISymbol symbol, string project)
    {
        var references = SourceReferences(symbol).ToList();
        var node = DeclarationNode(references[0].GetSyntax());
        var (startLine, endLine) = GetLines(node);
        var filePath = node.SyntaxTree.FilePath;
        var otherFiles = references.Skip(1)
            .Select(r => r.SyntaxTree.FilePath)
            .Where(p => !string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var xml = symbol.GetDocumentationCommentXml() ?? "";
        var type = symbol as INamedTypeSymbol;
        var method = symbol as IMethodSymbol;
        var receiver = method is { IsExtensionMethod: true } ? method.Parameters[0].Type : null;
        var receiverKey = receiver is null ? null : GetTypeKey(receiver);
        var name = method?.MethodKind == MethodKind.Constructor ? symbol.ContainingType.Name : symbol.Name;
        var fullName = type is not null
            ? type.ToDisplayString(FullNameFormat)
            : symbol.ContainingType.ToDisplayString(FullNameFormat) + "." + name;

        return new LibrarySymbol(
            Id: symbol.GetDocumentationCommentId() ?? symbol.ToDisplayString(),
            Name: name,
            FullName: fullName,
            Namespace: symbol.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : "",
            Kind: GetKind(symbol),
            Accessibility: symbol.DeclaredAccessibility == Accessibility.ProtectedOrInternal
                ? "ProtectedInternal"
                : symbol.DeclaredAccessibility.ToString(),
            Signature: symbol.ToDisplayString(SignatureFormat),
            Summary: DocumentationText.GetSummary(xml),
            Documentation: xml,
            SearchText: DocumentationText.GetSearchText(xml),
            ContainingTypeId: symbol.ContainingType?.GetDocumentationCommentId(),
            IsStatic: symbol.IsStatic,
            IsAbstract: symbol.IsAbstract,
            IsVirtual: symbol.IsVirtual,
            IsOverride: symbol.IsOverride,
            IsSealed: symbol.IsSealed,
            ObsoleteMessage: GetObsoleteMessage(symbol),
            Project: project,
            FilePath: filePath,
            StartLine: startLine,
            EndLine: endLine,
            OtherFilePaths: otherFiles,
            BaseTypes: type is null ? [] : GetBaseTypes(type),
            Interfaces: type is null
                ? []
                : type.AllInterfaces.Select(i => i.OriginalDefinition.ToDisplayString(FullNameFormat)).Distinct().ToArray(),
            IsExtension: receiver is not null,
            ReceiverTypeKey: receiverKey,
            IsGenericReceiver: receiver is not null && receiverKey is null);
    }

    private static SyntaxNode DeclarationNode(SyntaxNode node) =>
        node is VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax field } ? field : node;

    private static (int Start, int End) GetLines(SyntaxNode node)
    {
        var start = node.SpanStart;
        var docComment = node.GetLeadingTrivia().FirstOrDefault(t =>
            t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
            || t.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia));
        if (docComment.RawKind != 0)
            start = docComment.SpanStart;

        var lines = node.SyntaxTree.GetLineSpan(TextSpan.FromBounds(start, node.Span.End));
        return (lines.StartLinePosition.Line + 1, lines.EndLinePosition.Line + 1);
    }

    private static string GetKind(ISymbol symbol) => symbol switch
    {
        INamedTypeSymbol { TypeKind: TypeKind.Struct } => LibrarySymbolKinds.Struct,
        INamedTypeSymbol { TypeKind: TypeKind.Interface } => LibrarySymbolKinds.Interface,
        INamedTypeSymbol { TypeKind: TypeKind.Enum } => LibrarySymbolKinds.Enum,
        INamedTypeSymbol { TypeKind: TypeKind.Delegate } => LibrarySymbolKinds.Delegate,
        INamedTypeSymbol => LibrarySymbolKinds.Class,
        IMethodSymbol { MethodKind: MethodKind.Constructor } => LibrarySymbolKinds.Constructor,
        IMethodSymbol => LibrarySymbolKinds.Method,
        IPropertySymbol => LibrarySymbolKinds.Property,
        IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } => LibrarySymbolKinds.EnumMember,
        IFieldSymbol => LibrarySymbolKinds.Field,
        IEventSymbol => LibrarySymbolKinds.Event,
        _ => symbol.Kind.ToString(),
    };

    private static string? GetObsoleteMessage(ISymbol symbol)
    {
        var attribute = symbol.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute");
        if (attribute is null)
            return null;

        return attribute.ConstructorArguments.Length > 0
            ? attribute.ConstructorArguments[0].Value as string ?? ""
            : "";
    }

    private static string[] GetBaseTypes(INamedTypeSymbol type)
    {
        var result = new List<string>();
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            result.Add(current.OriginalDefinition.ToDisplayString(FullNameFormat));
        return result.ToArray();
    }

    private static string? GetTypeKey(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => null,
        IArrayTypeSymbol array => GetTypeKey(array.ElementType),
        _ => type.OriginalDefinition.ToDisplayString(FullNameFormat),
    };
}
```

- [ ] **Step 5: Run the tests to verify that they pass**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~SymbolExtractorTests"`

Expected: `Passed!` with `Failed: 0` and `Passed: 18` (the runner pads the numbers with spaces).

- [ ] **Step 6: Run the full suite**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx`

Expected: `Passed: 31`, with no build warnings.

---

### Task 3: Search and the in-memory index

**Files:**
- Create: `Merlin.MCP\Indexing\TypeNames.cs`
- Create: `Merlin.MCP\Indexing\SearchScorer.cs`
- Create: `Merlin.MCP\Indexing\LibraryIndex.cs`
- Create: `Merlin.MCP.Tests\TestSymbols.cs` (test helper)
- Test: `Merlin.MCP.Tests\TypeNamesTests.cs`, `Merlin.MCP.Tests\SearchScorerTests.cs`, `Merlin.MCP.Tests\LibraryIndexTests.cs`

**Interfaces:**
- Consumes: `LibrarySymbol`, `LibrarySymbolKinds` (Task 1); `TestCompilation` (Task 2).
- Produces:
  - `TypeNames.Normalize(string typeName) : string` and `TypeNames.LastSegment(string name) : string`.
  - `SearchScorer.GetTerms(string query) : IReadOnlyList<string>` and `SearchScorer.Score(LibrarySymbol symbol, IReadOnlyList<string> terms, string query) : double`.
  - Records:
    - `SearchResult(int TotalMatches, IReadOnlyList<LibrarySymbol> Results)`
    - `NamespaceInfo(string Namespace, int TypeCount)`
    - `ExtensionMatch(string MatchedOn, LibrarySymbol Method)`
    - `ExtensionSearchResult(LibrarySymbol? Type, IReadOnlyList<LibrarySymbol> AmbiguousTypes, IReadOnlyList<ExtensionMatch> Matches, IReadOnlyList<LibrarySymbol> GenericReceiver)`
    - `InheritedMembers(string DeclaringType, IReadOnlyList<LibrarySymbol> Members)`
    - `TypeMembersResult(LibrarySymbol Type, IReadOnlyList<LibrarySymbol> Declared, IReadOnlyList<InheritedMembers> Inherited, IReadOnlyList<string> ExternalBaseTypes)`
  - `LibraryIndex(IEnumerable<LibrarySymbol> symbols)` (removes duplicate `Id`s). Members:
    - `IReadOnlyList<LibrarySymbol> Symbols`
    - `Search(string query, string? kind, int limit) : SearchResult`
    - `ResolveSymbols(string name) : IReadOnlyList<LibrarySymbol>`
    - `ResolveTypes(string typeName) : IReadOnlyList<LibrarySymbol>`
    - `GetNamespaces() : IReadOnlyList<NamespaceInfo>`
    - `GetTypesInNamespace(string namespaceName) : IReadOnlyList<LibrarySymbol>`
    - `GetDeclaredMembers(string typeId) : IReadOnlyList<LibrarySymbol>`
    - `FindTypeByFullName(string fullName) : LibrarySymbol?`
    - `FindExtensionMethods(string typeName) : ExtensionSearchResult`
    - `GetTypeMembers(LibrarySymbol type, bool includeInherited) : TypeMembersResult`
  - Test helper `TestSymbols`:
    - `Type(string fullName, string kind = LibrarySymbolKinds.Class) : LibrarySymbol`
    - `Member(LibrarySymbol type, string name, string kind = LibrarySymbolKinds.Method, string parameters = "") : LibrarySymbol`

- [ ] **Step 1: Write the failing type-name tests**

Create `Merlin.MCP.Tests\TypeNamesTests.cs`:

```csharp
using Merlin.MCP.Indexing;

namespace Merlin.MCP.Tests;

public class TypeNamesTests
{
    [Theory]
    [InlineData("BaseClass", "BaseClass")]
    [InlineData("  Labman.Merlin.BaseClass  ", "Labman.Merlin.BaseClass")]
    [InlineData("global::System.Collections.Generic.List<int>", "System.Collections.Generic.List")]
    [InlineData("IEnumerable<T>", "IEnumerable")]
    [InlineData("System.Collections.Generic.List`1", "System.Collections.Generic.List")]
    [InlineData("string", "System.String")]
    [InlineData("int?", "System.Int32")]
    [InlineData("byte[]", "System.Byte")]
    public void Normalize_ReturnsTheLookupName(string input, string expected)
    {
        Assert.Equal(expected, TypeNames.Normalize(input));
    }

    [Theory]
    [InlineData("System.Collections.Generic.IEnumerable", "IEnumerable")]
    [InlineData("Widget", "Widget")]
    public void LastSegment_ReturnsTheTextAfterTheLastDot(string input, string expected)
    {
        Assert.Equal(expected, TypeNames.LastSegment(input));
    }
}
```

- [ ] **Step 2: Run the tests to verify that they fail**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~TypeNamesTests"`

Expected: the build fails with `error CS0103: The name 'TypeNames' does not exist in the current context`.

- [ ] **Step 3: Implement `TypeNames`**

Create `Merlin.MCP\Indexing\TypeNames.cs`:

```csharp
namespace Merlin.MCP.Indexing;

/// <summary>Normalizes type names that agents pass to the tools.</summary>
public static class TypeNames
{
    private static readonly Dictionary<string, string> Keywords = new(StringComparer.Ordinal)
    {
        ["bool"] = "System.Boolean",
        ["byte"] = "System.Byte",
        ["sbyte"] = "System.SByte",
        ["char"] = "System.Char",
        ["decimal"] = "System.Decimal",
        ["double"] = "System.Double",
        ["float"] = "System.Single",
        ["int"] = "System.Int32",
        ["uint"] = "System.UInt32",
        ["long"] = "System.Int64",
        ["ulong"] = "System.UInt64",
        ["short"] = "System.Int16",
        ["ushort"] = "System.UInt16",
        ["nint"] = "System.IntPtr",
        ["nuint"] = "System.UIntPtr",
        ["object"] = "System.Object",
        ["string"] = "System.String",
    };

    /// <summary>"global::System.Collections.Generic.List&lt;int&gt;" becomes "System.Collections.Generic.List"; "int?" becomes "System.Int32".</summary>
    public static string Normalize(string typeName)
    {
        var name = typeName.Trim();
        if (name.StartsWith("global::", StringComparison.Ordinal))
            name = name["global::".Length..];

        var cut = name.IndexOfAny(['<', '`', '[']);
        if (cut >= 0)
            name = name[..cut];

        name = name.TrimEnd('?').Trim();
        return Keywords.TryGetValue(name, out var mapped) ? mapped : name;
    }

    public static string LastSegment(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot < 0 ? name : name[(dot + 1)..];
    }
}
```

- [ ] **Step 4: Run the tests to verify that they pass**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~TypeNamesTests"`

Expected: `Passed!` with `Failed: 0` and `Passed: 10` (the runner pads the numbers with spaces).

- [ ] **Step 5: Create the symbol test helper**

Create `Merlin.MCP.Tests\TestSymbols.cs`:

```csharp
using Merlin.MCP.DataModels;

namespace Merlin.MCP.Tests;

/// <summary>Builds <see cref="LibrarySymbol"/> values for index and tool tests. Change fields with "with".</summary>
internal static class TestSymbols
{
    public static LibrarySymbol Type(string fullName, string kind = LibrarySymbolKinds.Class)
    {
        var dot = fullName.LastIndexOf('.');
        var name = dot < 0 ? fullName : fullName[(dot + 1)..];
        var ns = dot < 0 ? "" : fullName[..dot];
        return new LibrarySymbol(
            Id: "T:" + fullName,
            Name: name,
            FullName: fullName,
            Namespace: ns,
            Kind: kind,
            Accessibility: "Public",
            Signature: $"public {kind.ToLowerInvariant()} {name}",
            Summary: "",
            Documentation: "",
            SearchText: "",
            ContainingTypeId: null,
            IsStatic: false,
            IsAbstract: false,
            IsVirtual: false,
            IsOverride: false,
            IsSealed: false,
            ObsoleteMessage: null,
            Project: "TestLibrary",
            FilePath: null,
            StartLine: null,
            EndLine: null,
            OtherFilePaths: [],
            BaseTypes: [],
            Interfaces: [],
            IsExtension: false,
            ReceiverTypeKey: null,
            IsGenericReceiver: false);
    }

    /// <param name="parameters">Doc-comment parameter list for methods, for example "(System.Int32)".</param>
    public static LibrarySymbol Member(LibrarySymbol type, string name, string kind = LibrarySymbolKinds.Method, string parameters = "")
    {
        var prefix = kind switch
        {
            LibrarySymbolKinds.Method or LibrarySymbolKinds.Constructor => "M:",
            LibrarySymbolKinds.Property => "P:",
            LibrarySymbolKinds.Event => "E:",
            _ => "F:",
        };
        var idName = kind == LibrarySymbolKinds.Constructor ? "#ctor" : name;
        return Type(type.FullName + "." + name, kind) with
        {
            Id = prefix + type.FullName + "." + idName + parameters,
            Name = name,
            Namespace = type.Namespace,
            Signature = $"public void {type.Name}.{name}{parameters}",
            ContainingTypeId = type.Id,
        };
    }
}
```

- [ ] **Step 6: Write the failing scorer tests**

Create `Merlin.MCP.Tests\SearchScorerTests.cs`:

```csharp
using Merlin.MCP.Indexing;

namespace Merlin.MCP.Tests;

public class SearchScorerTests
{
    [Fact]
    public void GetTerms_SplitsWordsAndPascalCaseParts()
    {
        Assert.Equal(["batchitems", "batch", "items", "for", "db"], SearchScorer.GetTerms("BatchItems for a DB"));
    }

    [Fact]
    public void GetTerms_SplitsAcronymsAndNumbers()
    {
        Assert.Equal(["xmlhttp2request", "xml", "http", "request"], SearchScorer.GetTerms("XMLHttp2Request"));
    }

    [Fact]
    public void Score_AddsNameSignatureDocumentationAndExactNameWeights()
    {
        var batch = TestSymbols.Type("Sample.Batch") with
        {
            Signature = "public static IEnumerable<T> Batch<T>(this IEnumerable<T> source)",
            SearchText = "splits a collection into batches",
        };

        Assert.Equal(19, SearchScorer.Score(batch, SearchScorer.GetTerms("batch"), "batch"));
    }

    [Fact]
    public void Score_MatchesDocumentationOnly()
    {
        var batch = TestSymbols.Type("Sample.Batch") with { SearchText = "useful for bulk database operations" };

        Assert.Equal(2, SearchScorer.Score(batch, SearchScorer.GetTerms("bulk database"), "bulk database"));
    }

    [Fact]
    public void Score_HalvesObsoleteSymbols()
    {
        var batch = TestSymbols.Type("Sample.Batch") with { Signature = "x", ObsoleteMessage = "" };

        Assert.Equal(7.5, SearchScorer.Score(batch, SearchScorer.GetTerms("batch"), "batch"));
    }

    [Fact]
    public void Score_ReturnsZeroWithoutMatches()
    {
        Assert.Equal(0, SearchScorer.Score(TestSymbols.Type("Sample.Batch"), SearchScorer.GetTerms("printer"), "printer"));
    }
}
```

- [ ] **Step 7: Run the tests to verify that they fail**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~SearchScorerTests"`

Expected: the build fails with `error CS0103: The name 'SearchScorer' does not exist in the current context`.

- [ ] **Step 8: Implement `SearchScorer`**

Create `Merlin.MCP\Indexing\SearchScorer.cs`:

```csharp
using System.Text.RegularExpressions;
using Merlin.MCP.DataModels;

namespace Merlin.MCP.Indexing;

/// <summary>Keyword scoring for search_library.</summary>
public static partial class SearchScorer
{
    public static IReadOnlyList<string> GetTerms(string query)
    {
        var terms = new List<string>();
        foreach (Match word in WordRegex().Matches(query))
        {
            terms.Add(word.Value.ToLowerInvariant());
            foreach (Match part in PartRegex().Matches(word.Value))
                terms.Add(part.Value.ToLowerInvariant());
        }

        return terms.Where(t => t.Length >= 2).Distinct().ToArray();
    }

    public static double Score(LibrarySymbol symbol, IReadOnlyList<string> terms, string query)
    {
        double score = 0;
        foreach (var term in terms)
        {
            if (symbol.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
                score += 5;
            if (symbol.Signature.Contains(term, StringComparison.OrdinalIgnoreCase))
                score += 3;
            if (symbol.SearchText.Contains(term, StringComparison.Ordinal))
                score += 1;
        }

        if (symbol.Name.Equals(query.Trim(), StringComparison.OrdinalIgnoreCase))
            score += 10;

        if (symbol.ObsoleteMessage is not null)
            score *= 0.5;

        return score;
    }

    [GeneratedRegex(@"\w+")]
    private static partial Regex WordRegex();

    [GeneratedRegex("[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+")]
    private static partial Regex PartRegex();
}
```

- [ ] **Step 9: Run the tests to verify that they pass**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~SearchScorerTests"`

Expected: `Passed!` with `Failed: 0` and `Passed: 6` (the runner pads the numbers with spaces).

- [ ] **Step 10: Write the failing index tests**

Create `Merlin.MCP.Tests\LibraryIndexTests.cs`:

```csharp
using Merlin.MCP.DataModels;
using Merlin.MCP.Indexing;

namespace Merlin.MCP.Tests;

public class LibraryIndexTests
{
    private static readonly LibrarySymbol BaseForm = TestSymbols.Type("Lib.Ui.BaseForm") with
    {
        BaseTypes = ["System.Object"],
        Interfaces = ["System.IDisposable"],
    };

    private static readonly LibrarySymbol MainForm = TestSymbols.Type("Lib.Ui.MainForm") with
    {
        BaseTypes = ["Lib.Ui.BaseForm", "System.Object"],
        Interfaces = ["System.IDisposable"],
    };

    private static readonly LibrarySymbol UiItem = TestSymbols.Type("Lib.Ui.Item");
    private static readonly LibrarySymbol DataItem = TestSymbols.Type("Lib.Data.Item");
    private static readonly LibrarySymbol Repository = TestSymbols.Type("Lib.IRepository", LibrarySymbolKinds.Interface);

    private static readonly LibrarySymbol UserRepository = TestSymbols.Type("Lib.IUserRepository", LibrarySymbolKinds.Interface) with
    {
        Interfaces = ["Lib.IRepository"],
    };

    private static readonly LibrarySymbol Extensions = TestSymbols.Type("Lib.Extensions") with { IsStatic = true };

    private static readonly LibraryIndex Index = new(
    [
        BaseForm,
        TestSymbols.Member(BaseForm, "BaseForm", LibrarySymbolKinds.Constructor),
        TestSymbols.Member(BaseForm, "Close"),
        TestSymbols.Member(BaseForm, "OnLoad") with { IsVirtual = true },
        TestSymbols.Member(BaseForm, "Title", LibrarySymbolKinds.Property),
        MainForm,
        TestSymbols.Member(MainForm, "MainForm", LibrarySymbolKinds.Constructor),
        TestSymbols.Member(MainForm, "OnLoad") with { IsOverride = true },
        TestSymbols.Member(MainForm, "Run", parameters: "(System.Int32)"),
        UiItem,
        DataItem,
        Repository,
        TestSymbols.Member(Repository, "Save"),
        UserRepository,
        TestSymbols.Member(UserRepository, "Find"),
        Extensions,
        Extension("Activate", "Lib.Ui.MainForm"),
        Extension("Refresh", "Lib.Ui.BaseForm"),
        Extension("Dump", "System.Object"),
        Extension("SafeDispose", "System.IDisposable"),
        Extension("Batch", "System.Collections.Generic.IEnumerable"),
        Extension("Truncate", "System.String"),
        TestSymbols.Member(Extensions, "Clone", parameters: "``1(``0)") with { IsExtension = true, IsGenericReceiver = true },
    ]);

    private static LibrarySymbol Extension(string name, string receiverTypeKey) =>
        TestSymbols.Member(Extensions, name, parameters: $"({receiverTypeKey})") with
        {
            IsStatic = true,
            IsExtension = true,
            ReceiverTypeKey = receiverTypeKey,
        };

    private static string[] Names(IEnumerable<LibrarySymbol> symbols) => symbols.Select(s => s.Name).ToArray();

    [Fact]
    public void Constructor_KeepsTheFirstSymbolOfEachId()
    {
        var index = new LibraryIndex([UiItem, UiItem with { Summary = "duplicate" }]);

        Assert.Equal("", Assert.Single(index.Symbols).Summary);
    }

    [Fact]
    public void Search_OrdersByScoreThenTypesThenNameLength()
    {
        var result = SearchIndex().Search("print", null, 20);

        Assert.Equal(4, result.TotalMatches);
        Assert.Equal(["Print", "Printer", "PrintJob", "PrintAll"], Names(result.Results));
    }

    [Theory]
    [InlineData("Type", new[] { "Printer", "PrintJob" })]
    [InlineData("method", new[] { "Print", "PrintAll" })]
    [InlineData("Class", new[] { "Printer", "PrintJob" })]
    public void Search_FiltersByKind(string kind, string[] expected)
    {
        Assert.Equal(expected, Names(SearchIndex().Search("print", kind, 20).Results));
    }

    [Fact]
    public void Search_ClampsTheLimitButCountsAllMatches()
    {
        var result = SearchIndex().Search("print", null, 0);

        Assert.Equal(4, result.TotalMatches);
        Assert.Single(result.Results);
    }

    [Fact]
    public void ResolveSymbols_PrefersIdThenFullNameThenName()
    {
        Assert.Equal("Run", Assert.Single(Index.ResolveSymbols("M:Lib.Ui.MainForm.Run(System.Int32)")).Name);
        Assert.Equal("Run", Assert.Single(Index.ResolveSymbols("lib.ui.mainform.run")).Name);
        Assert.Equal(
            ["M:Lib.Ui.BaseForm.OnLoad", "M:Lib.Ui.MainForm.OnLoad"],
            Index.ResolveSymbols("OnLoad").Select(s => s.Id));
        Assert.Empty(Index.ResolveSymbols("Unknown"));
    }

    [Fact]
    public void ResolveSymbols_ReturnsOnlyTypesWhenATypeMatches()
    {
        Assert.Equal("T:Lib.Ui.MainForm", Assert.Single(Index.ResolveSymbols("MainForm")).Id);
        Assert.Equal("T:Lib.Ui.MainForm", Assert.Single(Index.ResolveSymbols("  Lib.Ui.MainForm  ")).Id);
    }

    [Fact]
    public void ResolveTypes_ReturnsTypesOnly()
    {
        Assert.Equal(["T:Lib.Data.Item", "T:Lib.Ui.Item"], Index.ResolveTypes("Item").Select(s => s.Id));
        Assert.Equal("T:Lib.Ui.Item", Assert.Single(Index.ResolveTypes("Lib.Ui.Item")).Id);
        Assert.Equal("T:Lib.Ui.MainForm", Assert.Single(Index.ResolveTypes("mainform")).Id);
        Assert.Empty(Index.ResolveTypes("Close"));
    }

    [Fact]
    public void ResolveTypes_AcceptsAnExactTypeIdForTypesThatShareAFullName()
    {
        var plain = TestSymbols.Type("Lib.Result");
        var generic = TestSymbols.Type("Lib.Result") with { Id = "T:Lib.Result`1" };
        var index = new LibraryIndex([plain, generic, TestSymbols.Member(plain, "Close")]);

        Assert.Equal(2, index.ResolveTypes("Lib.Result").Count);
        Assert.Same(generic, Assert.Single(index.ResolveTypes(" T:Lib.Result`1 ")));
        Assert.Same(plain, Assert.Single(index.ResolveTypes("T:Lib.Result")));
        Assert.Empty(index.ResolveTypes("M:Lib.Result.Close"));
    }

    [Fact]
    public void GetNamespaces_CountsTypesPerNamespace()
    {
        Assert.Equal(
            [new NamespaceInfo("Lib", 3), new NamespaceInfo("Lib.Data", 1), new NamespaceInfo("Lib.Ui", 3)],
            Index.GetNamespaces());
    }

    [Fact]
    public void GetTypesInNamespace_IgnoresCaseAndOrdersByName()
    {
        Assert.Equal(["BaseForm", "Item", "MainForm"], Names(Index.GetTypesInNamespace("lib.ui")));
        Assert.Empty(Index.GetTypesInNamespace("Lib.Missing"));
    }

    [Fact]
    public void GetDeclaredMembers_OrdersByKindThenName()
    {
        Assert.Equal(["BaseForm", "Close", "OnLoad", "Title"], Names(Index.GetDeclaredMembers("T:Lib.Ui.BaseForm")));
    }

    [Fact]
    public void FindExtensionMethods_MatchesTheTypeItsBaseTypesAndInterfaces()
    {
        var result = Index.FindExtensionMethods("MainForm");

        Assert.Equal(MainForm, result.Type);
        Assert.Equal(
            ["Lib.Ui.MainForm:Activate", "Lib.Ui.BaseForm:Refresh", "System.Object:Dump", "System.IDisposable:SafeDispose"],
            result.Matches.Select(m => m.MatchedOn + ":" + m.Method.Name));
        Assert.Equal(["Clone"], Names(result.GenericReceiver));
    }

    [Theory]
    [InlineData("IEnumerable<T>", "Batch")]
    [InlineData("System.Collections.Generic.IEnumerable`1", "Batch")]
    [InlineData("string", "Truncate")]
    public void FindExtensionMethods_MatchesExternalTypesByName(string typeName, string expected)
    {
        var result = Index.FindExtensionMethods(typeName);

        Assert.Null(result.Type);
        Assert.Equal(expected, Assert.Single(result.Matches).Method.Name);
    }

    [Fact]
    public void FindExtensionMethods_ReturnsAmbiguousTypes()
    {
        var result = Index.FindExtensionMethods("Item");

        Assert.Equal(2, result.AmbiguousTypes.Count);
        Assert.Empty(result.Matches);
    }

    [Fact]
    public void GetTypeMembers_AddsInheritedLibraryMembersWithoutConstructorsOrOverriddenMembers()
    {
        var result = Index.GetTypeMembers(MainForm, includeInherited: true);

        Assert.Equal(["MainForm", "OnLoad", "Run"], Names(result.Declared));
        var inherited = Assert.Single(result.Inherited);
        Assert.Equal("Lib.Ui.BaseForm", inherited.DeclaringType);
        Assert.Equal(["Close", "Title"], Names(inherited.Members));
        Assert.Equal(["System.Object", "System.IDisposable"], result.ExternalBaseTypes);
    }

    [Fact]
    public void GetTypeMembers_SkipsInheritedMembersWhenNotRequested()
    {
        Assert.Empty(Index.GetTypeMembers(MainForm, includeInherited: false).Inherited);
    }

    [Fact]
    public void GetTypeMembers_WalksBaseInterfacesOfAnInterface()
    {
        var result = Index.GetTypeMembers(UserRepository, includeInherited: true);

        Assert.Equal(["Find"], Names(result.Declared));
        Assert.Equal("Lib.IRepository", Assert.Single(result.Inherited).DeclaringType);
        Assert.Equal(["Save"], Names(result.Inherited[0].Members));
        Assert.Empty(result.ExternalBaseTypes);
    }

    private static LibraryIndex SearchIndex()
    {
        var printer = TestSymbols.Type("Lib.Printer");
        var queue = TestSymbols.Type("Lib.Queue");
        return new LibraryIndex(
        [
            printer,
            TestSymbols.Member(printer, "Print"),
            TestSymbols.Type("Lib.PrintJob"),
            queue,
            TestSymbols.Member(queue, "PrintAll"),
        ]);
    }
}
```

- [ ] **Step 11: Run the tests to verify that they fail**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~LibraryIndexTests"`

Expected: the build fails with `error CS0246: The type or namespace name 'LibraryIndex' could not be found`.

- [ ] **Step 12: Implement `LibraryIndex`**

Create `Merlin.MCP\Indexing\LibraryIndex.cs`:

```csharp
using Merlin.MCP.DataModels;

namespace Merlin.MCP.Indexing;

public sealed record SearchResult(int TotalMatches, IReadOnlyList<LibrarySymbol> Results);

public sealed record NamespaceInfo(string Namespace, int TypeCount);

public sealed record ExtensionMatch(string MatchedOn, LibrarySymbol Method);

public sealed record ExtensionSearchResult(
    LibrarySymbol? Type,
    IReadOnlyList<LibrarySymbol> AmbiguousTypes,
    IReadOnlyList<ExtensionMatch> Matches,
    IReadOnlyList<LibrarySymbol> GenericReceiver);

public sealed record InheritedMembers(string DeclaringType, IReadOnlyList<LibrarySymbol> Members);

public sealed record TypeMembersResult(
    LibrarySymbol Type,
    IReadOnlyList<LibrarySymbol> Declared,
    IReadOnlyList<InheritedMembers> Inherited,
    IReadOnlyList<string> ExternalBaseTypes);

/// <summary>Immutable in-memory index of library symbols.</summary>
public sealed class LibraryIndex
{
    private readonly LibrarySymbol[] _symbols;
    private readonly Dictionary<string, LibrarySymbol> _byId;
    private readonly ILookup<string, LibrarySymbol> _byFullName;
    private readonly ILookup<string, LibrarySymbol> _byName;
    private readonly ILookup<string, LibrarySymbol> _typesByFullName;
    private readonly ILookup<string, LibrarySymbol> _membersByTypeId;

    public LibraryIndex(IEnumerable<LibrarySymbol> symbols)
    {
        _symbols = symbols
            .GroupBy(s => s.Id, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToArray();
        _byId = _symbols.ToDictionary(s => s.Id, StringComparer.Ordinal);
        _byFullName = _symbols.ToLookup(s => s.FullName, StringComparer.OrdinalIgnoreCase);
        _byName = _symbols.ToLookup(s => s.Name, StringComparer.OrdinalIgnoreCase);
        _typesByFullName = _symbols.Where(s => s.IsType).ToLookup(s => s.FullName, StringComparer.Ordinal);
        _membersByTypeId = _symbols
            .Where(s => !s.IsType && s.ContainingTypeId is not null)
            .ToLookup(s => s.ContainingTypeId!, StringComparer.Ordinal);
    }

    public IReadOnlyList<LibrarySymbol> Symbols => _symbols;

    public SearchResult Search(string query, string? kind, int limit)
    {
        var terms = SearchScorer.GetTerms(query);
        var matches = _symbols
            .Where(s => MatchesKind(s, kind))
            .Select(s => (Symbol: s, Score: SearchScorer.Score(s, terms, query)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Symbol.IsType ? 0 : 1)
            .ThenBy(x => x.Symbol.Name.Length)
            .ThenBy(x => x.Symbol.Id, StringComparer.Ordinal)
            .Select(x => x.Symbol)
            .ToArray();

        return new SearchResult(matches.Length, matches.Take(Math.Clamp(limit, 1, 50)).ToArray());
    }

    /// <summary>Tiers: Id, then FullName, then Name. Tiers 2 and 3 prefer types over members.</summary>
    public IReadOnlyList<LibrarySymbol> ResolveSymbols(string name)
    {
        var key = name.Trim();
        if (_byId.TryGetValue(key, out var exact))
            return [exact];

        var byFullName = PreferTypes(_byFullName[key]);
        return byFullName.Count > 0 ? byFullName : PreferTypes(_byName[key]);
    }

    /// <summary>Tiers: exact type Id, then FullName, then Name. The Id tier separates Foo from Foo&lt;T&gt;, which share a FullName.</summary>
    public IReadOnlyList<LibrarySymbol> ResolveTypes(string typeName)
    {
        if (_byId.TryGetValue(typeName.Trim(), out var exact) && exact.IsType)
            return [exact];

        var normalized = TypeNames.Normalize(typeName);
        var byFullName = SortById(_byFullName[normalized].Where(s => s.IsType));
        return byFullName.Count > 0 ? byFullName : SortById(_byName[normalized].Where(s => s.IsType));
    }

    public IReadOnlyList<NamespaceInfo> GetNamespaces() =>
        _symbols
            .Where(s => s.IsType)
            .GroupBy(s => s.Namespace, StringComparer.Ordinal)
            .Select(g => new NamespaceInfo(g.Key, g.Count()))
            .OrderBy(n => n.Namespace, StringComparer.Ordinal)
            .ToArray();

    public IReadOnlyList<LibrarySymbol> GetTypesInNamespace(string namespaceName) =>
        _symbols
            .Where(s => s.IsType && s.Namespace.Equals(namespaceName.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToArray();

    public IReadOnlyList<LibrarySymbol> GetDeclaredMembers(string typeId) =>
        _membersByTypeId[typeId]
            .OrderBy(s => s.Kind, StringComparer.Ordinal)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToArray();

    public LibrarySymbol? FindTypeByFullName(string fullName) =>
        _typesByFullName[fullName].OrderBy(s => s.Id, StringComparer.Ordinal).FirstOrDefault();

    public ExtensionSearchResult FindExtensionMethods(string typeName)
    {
        var extensions = _symbols.Where(s => s.IsExtension).ToArray();
        var generic = extensions
            .Where(s => s.IsGenericReceiver)
            .OrderBy(s => s.Name, StringComparer.Ordinal)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToArray();

        var types = ResolveTypes(typeName);
        if (types.Count > 1)
            return new ExtensionSearchResult(null, types, [], generic);

        if (types.Count == 1)
        {
            var type = types[0];
            var keys = new[] { type.FullName }
                .Concat(type.BaseTypes)
                .Concat(type.Interfaces)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var matches = extensions
                .Where(e => e.ReceiverTypeKey is not null && keys.Contains(e.ReceiverTypeKey))
                .OrderBy(e => keys.IndexOf(e.ReceiverTypeKey!))
                .ThenBy(e => e.Name, StringComparer.Ordinal)
                .ThenBy(e => e.Id, StringComparer.Ordinal)
                .Select(e => new ExtensionMatch(e.ReceiverTypeKey!, e))
                .ToArray();
            return new ExtensionSearchResult(type, [], matches, generic);
        }

        var name = TypeNames.Normalize(typeName);
        var byName = extensions
            .Where(e => e.ReceiverTypeKey is { } key
                && (key.Equals(name, StringComparison.OrdinalIgnoreCase)
                    || TypeNames.LastSegment(key).Equals(name, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(e => e.Name, StringComparer.Ordinal)
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .Select(e => new ExtensionMatch(e.ReceiverTypeKey!, e))
            .ToArray();
        return new ExtensionSearchResult(null, [], byName, generic);
    }

    public TypeMembersResult GetTypeMembers(LibrarySymbol type, bool includeInherited)
    {
        var declared = GetDeclaredMembers(type.Id);
        var external = type.BaseTypes
            .Concat(type.Interfaces)
            .Distinct(StringComparer.Ordinal)
            .Where(name => FindTypeByFullName(name) is null)
            .ToArray();

        var inherited = new List<InheritedMembers>();
        if (includeInherited)
        {
            var seen = new HashSet<string>(declared.Select(MemberKey), StringComparer.Ordinal);
            var ancestors = type.Kind == LibrarySymbolKinds.Interface ? type.Interfaces : type.BaseTypes;
            foreach (var ancestorName in ancestors)
            {
                var ancestor = FindTypeByFullName(ancestorName);
                if (ancestor is null)
                    continue;

                var members = GetDeclaredMembers(ancestor.Id)
                    .Where(m => m.Kind != LibrarySymbolKinds.Constructor)
                    .Where(m => seen.Add(MemberKey(m)))
                    .ToArray();
                if (members.Length > 0)
                    inherited.Add(new InheritedMembers(ancestor.FullName, members));
            }
        }

        return new TypeMembersResult(type, declared, inherited, external);
    }

    private static bool MatchesKind(LibrarySymbol symbol, string? kind)
    {
        if (string.IsNullOrWhiteSpace(kind))
            return true;

        return kind.Trim().Equals("Type", StringComparison.OrdinalIgnoreCase)
            ? symbol.IsType
            : symbol.Kind.Equals(kind.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<LibrarySymbol> PreferTypes(IEnumerable<LibrarySymbol> matches)
    {
        var all = SortById(matches);
        var types = all.Where(s => s.IsType).ToArray();
        return types.Length > 0 ? types : all;
    }

    private static IReadOnlyList<LibrarySymbol> SortById(IEnumerable<LibrarySymbol> symbols) =>
        symbols.OrderBy(s => s.Id, StringComparer.Ordinal).ToArray();

    /// <summary>Kind, name and the parameter part of the Id: an override has the same key as its base member.</summary>
    private static string MemberKey(LibrarySymbol member)
    {
        var paren = member.Id.IndexOf('(');
        return member.Kind + ":" + member.Name + (paren < 0 ? "" : member.Id[paren..]);
    }
}
```

- [ ] **Step 13: Run the tests to verify that they pass**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~LibraryIndexTests"`

Expected: `Passed!` with `Failed: 0` and `Passed: 21` (the runner pads the numbers with spaces).

- [ ] **Step 14: Run the full suite**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx`

Expected: `Passed: 68`, with no build warnings.

---

### Task 4: Solution loading and the background index build

**Files:**
- Create: `Merlin.MCP\Indexing\SolutionLoader.cs`
- Create: `Merlin.MCP\Indexing\IndexProvider.cs`
- Create: `Merlin.MCP.Tests\Fixtures\SampleLibrary\SampleLibrary.csproj`
- Create: `Merlin.MCP.Tests\Fixtures\SampleLibrary\Batching.cs`
- Create: `Merlin.MCP.Tests\Fixtures\SampleLibrary.slnx`
- Modify: `Merlin.MCP.Tests\Merlin.MCP.Tests.csproj` (add the fixture project reference)
- Test: `Merlin.MCP.Tests\SolutionLoaderTests.cs`, `Merlin.MCP.Tests\IndexProviderTests.cs`

**Interfaces:**
- Consumes: `SymbolExtractor.Extract` (Task 2); `LibraryIndex` (Task 3); `TestCompilation` (Task 2).
- Produces:
  - `SolutionLoader(ILogger<SolutionLoader> logger)`:
    - `Task<IReadOnlyList<Compilation>> LoadAsync(string path, CancellationToken cancellationToken)`. A `.csproj` path uses `OpenProjectAsync`. Any other path uses `OpenSolutionAsync` and then `SelectProjects`.
    - `IReadOnlyList<Project> SelectProjects(IReadOnlyList<Project> projects)`. It keeps one project per assembly name, in this order: X64, then AnyCpu, then others. On a tie, it keeps solution order.
  - `interface IIndexSource { Task<LibraryIndex> GetIndexAsync(CancellationToken cancellationToken); }`
  - `sealed record IndexOptions(string SolutionPath, TimeSpan WaitTimeout)`
  - `IndexProvider(IndexOptions options, Func<string, CancellationToken, Task<IReadOnlyList<Compilation>>> loadCompilations, ILogger<IndexProvider> logger) : IIndexSource, IHostedService`. When zero symbols are found, the index task faults with `InvalidOperationException("No public symbols found in <path>.")`.
  - Fixture: `Merlin.MCP.Tests\Fixtures\SampleLibrary\SampleLibrary.csproj` (contains the documented extension method `Sample.Batching.Batch<T>`) and `Merlin.MCP.Tests\Fixtures\SampleLibrary.slnx`. Task 6 uses both.

- [ ] **Step 1: Create the fixture library**

This small, real SDK project lets `MSBuildWorkspace` load something quickly in tests. It does not generate a documentation file, so the test also proves that the loader forces `DocumentationMode.Parse`.

Create `Merlin.MCP.Tests\Fixtures\SampleLibrary\SampleLibrary.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
    <IsPackable>false</IsPackable>
  </PropertyGroup>

</Project>
```

Create `Merlin.MCP.Tests\Fixtures\SampleLibrary\Batching.cs`:

```csharp
namespace SampleLibrary;

public static class Batching
{
    /// <summary>
    /// Splits a collection into batches of a fixed size.
    /// Useful for bulk database operations.
    /// </summary>
    /// <param name="source">The collection to split.</param>
    /// <param name="size">The maximum number of items in a batch.</param>
    public static IEnumerable<IReadOnlyList<T>> Batch<T>(this IEnumerable<T> source, int size)
    {
        var batch = new List<T>(size);
        foreach (var item in source)
        {
            batch.Add(item);
            if (batch.Count == size)
            {
                yield return batch;
                batch = new List<T>(size);
            }
        }

        if (batch.Count > 0)
            yield return batch;
    }
}
```

Create `Merlin.MCP.Tests\Fixtures\SampleLibrary.slnx`:

```xml
<Solution>
  <Project Path="SampleLibrary/SampleLibrary.csproj" />
</Solution>
```

- [ ] **Step 2: Reference the fixture from the test project**

The reference has `ReferenceOutputAssembly="false"`. It does not make the fixture a dependency of the test code. It only makes `dotnet test` restore and build the fixture, which `MSBuildWorkspace` needs. Replace the content of `Merlin.MCP.Tests\Merlin.MCP.Tests.csproj` with:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
  </PropertyGroup>

  <ItemGroup>
    <Compile Remove="Fixtures\**" />
    <None Remove="Fixtures\**" />
  </ItemGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.CodeAnalysis.Workspaces.MSBuild" Version="5.12.0" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.11.0" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\Merlin.MCP\Merlin.MCP.csproj" />
    <ProjectReference Include="Fixtures\SampleLibrary\SampleLibrary.csproj" ReferenceOutputAssembly="false" />
  </ItemGroup>

  <ItemGroup>
    <Using Include="Xunit" />
  </ItemGroup>

</Project>
```

- [ ] **Step 3: Write the failing loader tests**

Create `Merlin.MCP.Tests\SolutionLoaderTests.cs`:

```csharp
using Merlin.MCP.Indexing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.Logging.Abstractions;

namespace Merlin.MCP.Tests;

public class SolutionLoaderTests
{
    private static readonly string FixturesDirectory =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures"));

    private readonly SolutionLoader _loader = new(NullLogger<SolutionLoader>.Instance);

    [Fact]
    public void SelectProjects_KeepsOneProjectPerAssemblyAndPrefersX64()
    {
        using var workspace = new AdhocWorkspace();
        var merlin32 = AddProject(workspace, "Merlin32", "Labman.Merlin", Platform.X86);
        var merlin64 = AddProject(workspace, "Merlin64", "Labman.Merlin", Platform.X64);
        var tools = AddProject(workspace, "Tools", "Labman.Tools", Platform.AnyCpu);

        var selected = _loader.SelectProjects([merlin32, merlin64, tools]);

        Assert.Equal(["Merlin64", "Tools"], selected.Select(p => p.Name));
    }

    [Fact]
    public void SelectProjects_PrefersAnyCpuOverX86AndKeepsSolutionOrderOnTies()
    {
        using var workspace = new AdhocWorkspace();
        var x86 = AddProject(workspace, "LibX86", "Lib", Platform.X86);
        var first = AddProject(workspace, "LibAnyCpu", "Lib", Platform.AnyCpu);
        var second = AddProject(workspace, "LibAnyCpu2", "Lib", Platform.AnyCpu32BitPreferred);

        var selected = _loader.SelectProjects([x86, first, second]);

        Assert.Equal("LibAnyCpu", Assert.Single(selected).Name);
    }

    [Theory]
    [InlineData(@"SampleLibrary\SampleLibrary.csproj")]
    [InlineData("SampleLibrary.slnx")]
    public async Task LoadAsync_ReturnsCompilationsWithParsedDocumentation(string relativePath)
    {
        var compilations = await _loader.LoadAsync(Path.Combine(FixturesDirectory, relativePath), CancellationToken.None);

        var compilation = Assert.Single(compilations);
        var batch = Assert.Single(SymbolExtractor.Extract(compilation), s => s.Name == "Batch");
        Assert.Equal("Splits a collection into batches of a fixed size. Useful for bulk database operations.", batch.Summary);
        Assert.Equal("System.Collections.Generic.IEnumerable", batch.ReceiverTypeKey);
    }

    private static Project AddProject(AdhocWorkspace workspace, string name, string assemblyName, Platform platform) =>
        workspace.AddProject(ProjectInfo.Create(
            ProjectId.CreateNewId(),
            VersionStamp.Default,
            name,
            assemblyName,
            LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, platform: platform)));
}
```

- [ ] **Step 4: Run the tests to verify that they fail**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~SolutionLoaderTests"`

Expected: the build fails with `error CS0246: The type or namespace name 'SolutionLoader' could not be found`.

- [ ] **Step 5: Implement `SolutionLoader`**

Create `Merlin.MCP\Indexing\SolutionLoader.cs`:

```csharp
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.Extensions.Logging;

namespace Merlin.MCP.Indexing;

/// <summary>Opens a project or solution with MSBuildWorkspace and returns one compilation per kept project.</summary>
public sealed class SolutionLoader(ILogger<SolutionLoader> logger)
{
    public async Task<IReadOnlyList<Compilation>> LoadAsync(string path, CancellationToken cancellationToken)
    {
        using var workspace = MSBuildWorkspace.Create();

        IReadOnlyList<Project> projects;
        if (Path.GetExtension(path).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            projects = [await workspace.OpenProjectAsync(path, cancellationToken: cancellationToken)];
        }
        else
        {
            var solution = await workspace.OpenSolutionAsync(path, cancellationToken: cancellationToken);
            projects = SelectProjects(solution.Projects.ToArray());
        }

        LogWorkspaceDiagnostics(workspace.Diagnostics);

        var compilations = new List<Compilation>();
        foreach (var project in projects)
        {
            var withDocs = project.ParseOptions is null
                ? project
                : project.WithParseOptions(project.ParseOptions.WithDocumentationMode(DocumentationMode.Parse));

            var compilation = await withDocs.GetCompilationAsync(cancellationToken);
            if (compilation is null)
            {
                logger.LogWarning("Project {Project} has no compilation and is skipped.", project.Name);
                continue;
            }

            var errors = compilation.GetDeclarationDiagnostics(cancellationToken)
                .Count(d => d.Severity == DiagnosticSeverity.Error);
            logger.LogInformation(
                "Loaded project {Project} ({Platform}): {Documents} documents, {Errors} declaration errors.",
                project.Name,
                project.CompilationOptions?.Platform,
                project.DocumentIds.Count,
                errors);
            compilations.Add(compilation);
        }

        return compilations;
    }

    /// <summary>One project per assembly name: X64, then AnyCpu, then other platforms; ties keep solution order.</summary>
    public IReadOnlyList<Project> SelectProjects(IReadOnlyList<Project> projects)
    {
        var selected = new List<Project>();
        foreach (var group in projects
            .Where(p => p.Language == LanguageNames.CSharp)
            .GroupBy(p => p.AssemblyName, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group
                .Select((project, order) => (Project: project, Order: order))
                .OrderBy(x => PlatformRank(x.Project))
                .ThenBy(x => x.Order)
                .Select(x => x.Project)
                .ToArray();

            selected.Add(ordered[0]);
            foreach (var skipped in ordered.Skip(1))
            {
                logger.LogWarning(
                    "Skipping project {Skipped}: it builds the same assembly {Assembly} as {Kept}.",
                    skipped.Name,
                    group.Key,
                    ordered[0].Name);
            }
        }

        return selected;
    }

    private static int PlatformRank(Project project) => project.CompilationOptions?.Platform switch
    {
        Platform.X64 => 0,
        Platform.AnyCpu or Platform.AnyCpu32BitPreferred => 1,
        _ => 2,
    };

    private void LogWorkspaceDiagnostics(IReadOnlyCollection<WorkspaceDiagnostic> diagnostics)
    {
        if (diagnostics.Count == 0)
            return;

        logger.LogWarning("MSBuildWorkspace reported {Count} diagnostics.", diagnostics.Count);
        foreach (var diagnostic in diagnostics.Take(20))
            logger.LogWarning("{Kind}: {Message}", diagnostic.Kind, diagnostic.Message);
    }
}
```

- [ ] **Step 6: Run the tests to verify that they pass**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~SolutionLoaderTests"`

Expected: `Passed!` with `Failed: 0` and `Passed: 4` (the runner pads the numbers with spaces). The two `LoadAsync` cases start an MSBuild BuildHost and can take 10–20 s.

- [ ] **Step 7: Write the failing provider tests**

Create `Merlin.MCP.Tests\IndexProviderTests.cs`:

```csharp
using Merlin.MCP.Indexing;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.Logging.Abstractions;

namespace Merlin.MCP.Tests;

public class IndexProviderTests
{
    private static readonly IndexOptions Options = new("Library.slnx", TimeSpan.FromSeconds(5));

    private static IndexProvider Create(Func<string, CancellationToken, Task<IReadOnlyList<Compilation>>> load) =>
        new(Options, load, NullLogger<IndexProvider>.Instance);

    [Fact]
    public async Task GetIndexAsync_ReturnsTheIndexBuiltFromTheLoadedCompilations()
    {
        string? loadedPath = null;
        var provider = Create((path, _) =>
        {
            loadedPath = path;
            return Task.FromResult<IReadOnlyList<Compilation>>([TestCompilation.Create(("A.cs", "namespace Lib { public class Printer { } }"))]);
        });

        await provider.StartAsync(CancellationToken.None);
        var index = await provider.GetIndexAsync(CancellationToken.None);

        Assert.Equal("Library.slnx", loadedPath);
        Assert.Equal("T:Lib.Printer", Assert.Single(index.Symbols).Id);
    }

    [Fact]
    public async Task GetIndexAsync_ThrowsTheLoadFailure()
    {
        var provider = Create((_, _) => throw new InvalidOperationException("broken solution"));

        await provider.StartAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetIndexAsync(CancellationToken.None));
        Assert.Equal("broken solution", error.Message);
    }

    [Fact]
    public async Task GetIndexAsync_FailsWhenNoPublicSymbolsAreFound()
    {
        var provider = Create((_, _) =>
            Task.FromResult<IReadOnlyList<Compilation>>([TestCompilation.Create(("A.cs", "namespace Lib { internal class Hidden { } }"))]));

        await provider.StartAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetIndexAsync(CancellationToken.None));
        Assert.Equal("No public symbols found in Library.slnx.", error.Message);
    }
}
```

- [ ] **Step 8: Run the tests to verify that they fail**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~IndexProviderTests"`

Expected: the build fails with `error CS0246: The type or namespace name 'IndexProvider' could not be found`.

- [ ] **Step 9: Implement `IndexProvider`**

Create `Merlin.MCP\Indexing\IndexProvider.cs`:

```csharp
using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Merlin.MCP.Indexing;

/// <summary>Gives the tools access to the index, which may still be building.</summary>
public interface IIndexSource
{
    Task<LibraryIndex> GetIndexAsync(CancellationToken cancellationToken);
}

public sealed record IndexOptions(string SolutionPath, TimeSpan WaitTimeout);

/// <summary>Builds the index on a background task when the host starts.</summary>
public sealed class IndexProvider(
    IndexOptions options,
    Func<string, CancellationToken, Task<IReadOnlyList<Compilation>>> loadCompilations,
    ILogger<IndexProvider> logger) : IIndexSource, IHostedService
{
    private readonly TaskCompletionSource<LibraryIndex> _index = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stopping = new();

    public Task<LibraryIndex> GetIndexAsync(CancellationToken cancellationToken) =>
        _index.Task.WaitAsync(cancellationToken);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = Task.Run(() => BuildAsync(_stopping.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();
        return Task.CompletedTask;
    }

    private async Task BuildAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            logger.LogInformation("Building the library index from {Path}.", options.SolutionPath);
            var compilations = await loadCompilations(options.SolutionPath, cancellationToken);
            var symbols = compilations.SelectMany(SymbolExtractor.Extract).ToList();
            if (symbols.Count == 0)
                throw new InvalidOperationException($"No public symbols found in {options.SolutionPath}.");

            var index = new LibraryIndex(symbols);
            logger.LogInformation(
                "Library index ready: {Count} symbols in {Seconds:F1} s.",
                index.Symbols.Count,
                stopwatch.Elapsed.TotalSeconds);
            _index.TrySetResult(index);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Building the library index failed.");
            _index.TrySetException(ex);
        }
    }
}
```

- [ ] **Step 10: Run the tests to verify that they pass**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~IndexProviderTests"`

Expected: `Passed!` with `Failed: 0` and `Passed: 3` (the runner pads the numbers with spaces).

- [ ] **Step 11: Run the full suite**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx`

Expected: `Passed: 75`, with no build warnings.

---

### Task 5: The MCP tools

**Files:**
- Create: `Merlin.MCP\Tools\SymbolViews.cs`
- Create: `Merlin.MCP\Tools\SourceReader.cs`
- Create: `Merlin.MCP\Tools\LibraryTools.cs`
- Test: `Merlin.MCP.Tests\LibraryToolsTests.cs`

**Interfaces:**
- Consumes: `LibraryIndex` and its result records, `TypeNames` (Task 3); `IIndexSource`, `IndexOptions` (Task 4); `TestCompilation` (Task 2); `TestSymbols` (Task 3).
- Produces:
  - `SymbolViews.Brief(LibrarySymbol) : BriefView`, `SymbolViews.Member(LibrarySymbol) : MemberView` and `SymbolViews.Full(LibrarySymbol) : FullView`. Empty strings and lists become `null`, so JSON omits them.
  - `sealed record ErrorResult(string Error)`.
  - `SourceReader.MaxLines = 400` and `SourceReader.Read(LibrarySymbol symbol) : object`, which returns either a `SourceResult(string Id, string FilePath, int StartLine, int EndLine, bool Truncated, int? TotalLines, IReadOnlyList<string>? OtherFiles, string Source)` or an `ErrorResult`.
  - `[McpServerToolType] sealed class LibraryTools(IIndexSource indexSource, IndexOptions options, ILogger<LibraryTools> logger)`. Every tool returns `Task<string>` (JSON) and takes an optional `CancellationToken`:
    - `search_library` → `SearchLibrary(string query, string? kind = null, int limit = 20)`
    - `get_symbol` → `GetSymbol(string name)`
    - `list_namespaces` → `ListNamespaces()`
    - `get_namespace` → `GetNamespace(string namespaceName, int offset = 0, int limit = 100)`
    - `find_extension_methods` → `FindExtensionMethods(string typeName)`
    - `get_type_members` → `GetTypeMembers(string typeName, bool includeInherited = true)`
    - `get_source` → `GetSource(string name)`
  - Error JSON: `{"error":"Index is still building. Retry shortly."}` after `IndexOptions.WaitTimeout`, and `{"error":"Index unavailable: <message>"}` when the build failed.

- [ ] **Step 1: Write the failing tool tests**

The tests build a real index from source that is written to a temporary file, so `get_source` can read it back. `FakeIndexSource` simulates an index that is still building or that failed.

Create `Merlin.MCP.Tests\LibraryToolsTests.cs`:

```csharp
using System.Text.Json;
using Merlin.MCP.DataModels;
using Merlin.MCP.Indexing;
using Merlin.MCP.Tools;
using Microsoft.Extensions.Logging.Abstractions;

namespace Merlin.MCP.Tests;

public sealed class LibraryToolsTests : IDisposable
{
    private const string PrintingCode = """
        namespace Lib.Printing
        {
            /// <summary>Sends documents to a printer.</summary>
            public class Printer
            {
                /// <summary>Prints a document.</summary>
                public void Print(string document) { }

                [System.Obsolete("Use Print.")]
                public void PrintOld() { }
            }

            public class LaserPrinter : Printer
            {
                public void Calibrate() { }
            }

            public static class PrinterExtensions
            {
                /// <summary>Prints the document twice.</summary>
                public static void PrintTwice(this Printer printer, string document) { }
            }

            public class Job { }
        }

        namespace Lib.Other
        {
            public class Job { }
        }
        """;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "MerlinMcpTests", Guid.NewGuid().ToString("N"));
    private readonly string _sourcePath;
    private readonly LibraryTools _tools;

    public LibraryToolsTests()
    {
        Directory.CreateDirectory(_directory);
        _sourcePath = Path.Combine(_directory, "Printing.cs");
        File.WriteAllText(_sourcePath, PrintingCode);
        var index = new LibraryIndex(TestCompilation.Extract((_sourcePath, PrintingCode)));
        _tools = CreateTools(Task.FromResult(index), TimeSpan.FromSeconds(5));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task SearchLibrary_ReturnsBriefResultsWithoutEmptyFields()
    {
        var root = Parse(await _tools.SearchLibrary("print"));

        Assert.True(root.GetProperty("totalMatches").GetInt32() >= 5);
        var printer = Result(root, "Printer");
        Assert.Equal("T:Lib.Printing.Printer", printer.GetProperty("id").GetString());
        Assert.Equal("Class", printer.GetProperty("kind").GetString());
        Assert.Equal("Lib.Printing", printer.GetProperty("namespace").GetString());
        Assert.Equal("Sends documents to a printer.", printer.GetProperty("summary").GetString());
        Assert.False(printer.TryGetProperty("searchText", out _));
        Assert.False(Result(root, "Calibrate").TryGetProperty("summary", out _));
        Assert.Equal("Use Print.", Result(root, "PrintOld").GetProperty("obsolete").GetString());
    }

    [Fact]
    public async Task SearchLibrary_FiltersByKindAndLimits()
    {
        var root = Parse(await _tools.SearchLibrary("print", kind: "Method", limit: 1));

        Assert.Equal(4, root.GetProperty("totalMatches").GetInt32());
        Assert.Equal("Print", Assert.Single(root.GetProperty("results").EnumerateArray()).GetProperty("name").GetString());
    }

    [Fact]
    public async Task GetSymbol_ReturnsFullDetails()
    {
        var root = Parse(await _tools.GetSymbol("Print"));

        Assert.Equal(1, root.GetProperty("totalMatches").GetInt32());
        var print = Assert.Single(root.GetProperty("results").EnumerateArray());
        Assert.Equal("Lib.Printing.Printer.Print", print.GetProperty("fullName").GetString());
        Assert.Contains("<summary>Prints a document.</summary>", print.GetProperty("documentation").GetString());
        Assert.Equal(_sourcePath, print.GetProperty("filePath").GetString());
        Assert.Equal("T:Lib.Printing.Printer", print.GetProperty("containingTypeId").GetString());
        Assert.False(print.TryGetProperty("searchText", out _));
        Assert.False(print.TryGetProperty("baseTypes", out _));
    }

    [Fact]
    public async Task GetSymbol_ReturnsAHintWhenNothingMatches()
    {
        var root = Parse(await _tools.GetSymbol("Scanner"));

        Assert.Equal(0, root.GetProperty("totalMatches").GetInt32());
        Assert.Contains("search_library", root.GetProperty("hint").GetString());
    }

    [Fact]
    public async Task Tools_KeepAngleBracketsAndQuotesReadable()
    {
        var symbol = await _tools.GetSymbol("Print");
        var source = await _tools.GetSource("PrintOld");

        Assert.Contains("<summary>Prints a document.</summary>", symbol);
        Assert.Contains("[System.Obsolete(\\\"Use Print.\\\")]", source);
    }

    [Fact]
    public async Task ListNamespaces_ReturnsNamespacesWithTypeCounts()
    {
        var namespaces = Parse(await _tools.ListNamespaces()).EnumerateArray()
            .Select(n => n.GetProperty("namespace").GetString() + "=" + n.GetProperty("typeCount").GetInt32());

        Assert.Equal(["Lib.Other=1", "Lib.Printing=4"], namespaces);
    }

    [Fact]
    public async Task GetNamespace_PagesTypesOrderedByName()
    {
        var root = Parse(await _tools.GetNamespace("lib.printing", offset: 1, limit: 2));

        Assert.Equal(4, root.GetProperty("total").GetInt32());
        Assert.Equal(1, root.GetProperty("offset").GetInt32());
        Assert.Equal(["LaserPrinter", "Printer"], Names(root.GetProperty("results")));
    }

    [Fact]
    public async Task GetNamespace_ReturnsAHintForAnUnknownNamespace()
    {
        var root = Parse(await _tools.GetNamespace("Lib.Missing"));

        Assert.Equal(0, root.GetProperty("total").GetInt32());
        Assert.Contains("list_namespaces", root.GetProperty("hint").GetString());
    }

    [Fact]
    public async Task FindExtensionMethods_IncludesExtensionsOfBaseTypes()
    {
        var root = Parse(await _tools.FindExtensionMethods("LaserPrinter"));

        Assert.Equal("Lib.Printing.LaserPrinter", root.GetProperty("type").GetString());
        var match = Assert.Single(root.GetProperty("matches").EnumerateArray());
        Assert.Equal("Lib.Printing.Printer", match.GetProperty("matchedOn").GetString());
        Assert.Equal("PrintTwice", match.GetProperty("method").GetProperty("name").GetString());
        Assert.Empty(root.GetProperty("genericReceiver").EnumerateArray());
    }

    [Fact]
    public async Task FindExtensionMethods_ReturnsCandidatesForAnAmbiguousName()
    {
        var root = Parse(await _tools.FindExtensionMethods("Job"));

        Assert.True(root.GetProperty("ambiguous").GetBoolean());
        Assert.Equal(2, root.GetProperty("candidates").GetArrayLength());
        Assert.Contains("id of one candidate", root.GetProperty("hint").GetString());
    }

    [Fact]
    public async Task GetTypeMembers_ReturnsDeclaredAndInheritedMembers()
    {
        var root = Parse(await _tools.GetTypeMembers("LaserPrinter"));

        Assert.Equal("Lib.Printing.LaserPrinter", root.GetProperty("type").GetProperty("fullName").GetString());
        Assert.Equal(["Calibrate"], Names(root.GetProperty("declared")));
        var inherited = Assert.Single(root.GetProperty("inherited").EnumerateArray());
        Assert.Equal("Lib.Printing.Printer", inherited.GetProperty("declaringType").GetString());
        Assert.Equal(["Print", "PrintOld"], Names(inherited.GetProperty("members")));
        Assert.False(inherited.GetProperty("members")[0].GetProperty("isStatic").GetBoolean());
        Assert.Equal(["System.Object"], root.GetProperty("externalBaseTypes").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task GetTypeMembers_OmitsInheritedMembersWhenNotRequested()
    {
        var root = Parse(await _tools.GetTypeMembers("LaserPrinter", includeInherited: false));

        Assert.False(root.TryGetProperty("inherited", out _));
    }

    [Fact]
    public async Task GetTypeMembers_ReturnsSuggestionsOrCandidates()
    {
        var notFound = Parse(await _tools.GetTypeMembers("Print"));
        Assert.False(notFound.GetProperty("found").GetBoolean());
        Assert.Contains("Printer", Names(notFound.GetProperty("suggestions")));

        var ambiguous = Parse(await _tools.GetTypeMembers("Job"));
        Assert.True(ambiguous.GetProperty("ambiguous").GetBoolean());
        Assert.Contains("id of one candidate", ambiguous.GetProperty("hint").GetString());

        var byId = Parse(await _tools.GetTypeMembers("T:Lib.Other.Job"));
        Assert.Equal("Lib.Other.Job", byId.GetProperty("type").GetProperty("fullName").GetString());
    }

    [Fact]
    public async Task GetSource_ReturnsTheDeclarationWithItsDocComment()
    {
        var root = Parse(await _tools.GetSource("Print"));

        Assert.Equal(_sourcePath, root.GetProperty("filePath").GetString());
        Assert.Equal(TestCompilation.LineOf(PrintingCode, "<summary>Prints a document."), root.GetProperty("startLine").GetInt32());
        Assert.False(root.GetProperty("truncated").GetBoolean());
        Assert.Equal(
            "        /// <summary>Prints a document.</summary>\n        public void Print(string document) { }",
            root.GetProperty("source").GetString());
    }

    [Fact]
    public async Task GetSource_ReturnsCandidatesForAnAmbiguousName()
    {
        var root = Parse(await _tools.GetSource("Job"));

        Assert.True(root.GetProperty("ambiguous").GetBoolean());
    }

    [Fact]
    public void SourceReader_TruncatesLongDeclarations()
    {
        var path = Path.Combine(_directory, "Big.cs");
        File.WriteAllLines(path, Enumerable.Range(1, 450).Select(i => $"// line {i}"));
        var symbol = TestSymbols.Type("Lib.Big") with { FilePath = path, StartLine = 1, EndLine = 450 };

        var result = Assert.IsType<SourceResult>(SourceReader.Read(symbol));

        Assert.True(result.Truncated);
        Assert.Equal(450, result.TotalLines);
        Assert.Equal(400, result.Source.Split('\n').Length);
    }

    [Fact]
    public void SourceReader_ReturnsErrorsForMissingLocationsAndFiles()
    {
        var symbol = TestSymbols.Type("Lib.Big");

        Assert.Equal("No source location for T:Lib.Big.", Assert.IsType<ErrorResult>(SourceReader.Read(symbol)).Error);

        var missing = symbol with { FilePath = Path.Combine(_directory, "Missing.cs"), StartLine = 1, EndLine = 2 };
        Assert.StartsWith("Cannot read", Assert.IsType<ErrorResult>(SourceReader.Read(missing)).Error);
    }

    [Fact]
    public async Task Tools_ReportAnIndexThatIsStillBuilding()
    {
        var tools = CreateTools(new TaskCompletionSource<LibraryIndex>().Task, TimeSpan.FromMilliseconds(50));

        var root = Parse(await tools.SearchLibrary("print"));

        Assert.Equal("Index is still building. Retry shortly.", root.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Tools_ReportAnIndexThatFailed()
    {
        var tools = CreateTools(Task.FromException<LibraryIndex>(new InvalidOperationException("boom")), TimeSpan.FromSeconds(5));

        var root = Parse(await tools.ListNamespaces());

        Assert.Equal("Index unavailable: boom", root.GetProperty("error").GetString());
    }

    private static LibraryTools CreateTools(Task<LibraryIndex> index, TimeSpan waitTimeout) =>
        new(new FakeIndexSource(index), new IndexOptions("Library.slnx", waitTimeout), NullLogger<LibraryTools>.Instance);

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    private static JsonElement Result(JsonElement root, string name) =>
        root.GetProperty("results").EnumerateArray().Single(r => r.GetProperty("name").GetString() == name);

    private static string[] Names(JsonElement array) =>
        array.EnumerateArray().Select(e => e.GetProperty("name").GetString()!).ToArray();

    private sealed class FakeIndexSource(Task<LibraryIndex> index) : IIndexSource
    {
        public Task<LibraryIndex> GetIndexAsync(CancellationToken cancellationToken) => index.WaitAsync(cancellationToken);
    }
}
```

- [ ] **Step 2: Run the tests to verify that they fail**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~LibraryToolsTests"`

Expected: the build fails with `error CS0234: The type or namespace name 'Tools' does not exist in the namespace 'Merlin.MCP'`.

- [ ] **Step 3: Implement the JSON views**

Create `Merlin.MCP\Tools\SymbolViews.cs`:

```csharp
using Merlin.MCP.DataModels;

namespace Merlin.MCP.Tools;

/// <summary>List item: { id, kind, name, namespace, signature, summary, obsolete? }.</summary>
public sealed record BriefView(
    string Id,
    string Kind,
    string Name,
    string? Namespace,
    string Signature,
    string? Summary,
    string? Obsolete);

/// <summary>Brief item plus modifiers, used by get_type_members.</summary>
public sealed record MemberView(
    string Id,
    string Kind,
    string Name,
    string? Namespace,
    string Signature,
    string? Summary,
    string? Obsolete,
    bool IsStatic,
    bool IsAbstract,
    bool IsVirtual,
    bool IsOverride);

/// <summary>All <see cref="LibrarySymbol"/> fields except SearchText. Empty values are null so that JSON omits them.</summary>
public sealed record FullView(
    string Id,
    string Name,
    string FullName,
    string? Namespace,
    string Kind,
    string Accessibility,
    string Signature,
    string? Summary,
    string? Documentation,
    string? ContainingTypeId,
    bool IsStatic,
    bool IsAbstract,
    bool IsVirtual,
    bool IsOverride,
    bool IsSealed,
    string? ObsoleteMessage,
    string Project,
    string? FilePath,
    int? StartLine,
    int? EndLine,
    IReadOnlyList<string>? OtherFilePaths,
    IReadOnlyList<string>? BaseTypes,
    IReadOnlyList<string>? Interfaces,
    bool IsExtension,
    string? ReceiverTypeKey,
    bool IsGenericReceiver);

public sealed record ErrorResult(string Error);

public static class SymbolViews
{
    public static BriefView Brief(LibrarySymbol s) =>
        new(s.Id, s.Kind, s.Name, NullIfEmpty(s.Namespace), s.Signature, NullIfEmpty(s.Summary), s.ObsoleteMessage);

    public static MemberView Member(LibrarySymbol s) =>
        new(s.Id, s.Kind, s.Name, NullIfEmpty(s.Namespace), s.Signature, NullIfEmpty(s.Summary), s.ObsoleteMessage,
            s.IsStatic, s.IsAbstract, s.IsVirtual, s.IsOverride);

    public static FullView Full(LibrarySymbol s) =>
        new(s.Id, s.Name, s.FullName, NullIfEmpty(s.Namespace), s.Kind, s.Accessibility, s.Signature,
            NullIfEmpty(s.Summary), NullIfEmpty(s.Documentation), s.ContainingTypeId,
            s.IsStatic, s.IsAbstract, s.IsVirtual, s.IsOverride, s.IsSealed,
            s.ObsoleteMessage, s.Project, s.FilePath, s.StartLine, s.EndLine,
            NullIfEmpty(s.OtherFilePaths), NullIfEmpty(s.BaseTypes), NullIfEmpty(s.Interfaces),
            s.IsExtension, s.ReceiverTypeKey, s.IsGenericReceiver);

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private static IReadOnlyList<string>? NullIfEmpty(IReadOnlyList<string> values) => values.Count == 0 ? null : values;
}
```

- [ ] **Step 4: Implement the source reader**

Create `Merlin.MCP\Tools\SourceReader.cs`:

```csharp
using Merlin.MCP.DataModels;

namespace Merlin.MCP.Tools;

public sealed record SourceResult(
    string Id,
    string FilePath,
    int StartLine,
    int EndLine,
    bool Truncated,
    int? TotalLines,
    IReadOnlyList<string>? OtherFiles,
    string Source);

/// <summary>Reads the declaration source of a symbol for get_source.</summary>
public static class SourceReader
{
    public const int MaxLines = 400;

    /// <summary>Returns a <see cref="SourceResult"/> or an <see cref="ErrorResult"/>.</summary>
    public static object Read(LibrarySymbol symbol)
    {
        if (symbol.FilePath is null || symbol.StartLine is null || symbol.EndLine is null)
            return new ErrorResult($"No source location for {symbol.Id}.");

        string[] lines;
        try
        {
            lines = File.ReadAllLines(symbol.FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ErrorResult($"Cannot read {symbol.FilePath}: {ex.Message}");
        }

        var start = symbol.StartLine.Value;
        var end = Math.Min(symbol.EndLine.Value, lines.Length);
        if (start < 1 || start > end)
            return new ErrorResult($"The source location of {symbol.Id} is outside {symbol.FilePath}.");

        var totalLines = end - start + 1;
        var truncated = totalLines > MaxLines;
        var shown = lines.Skip(start - 1).Take(truncated ? MaxLines : totalLines);

        return new SourceResult(
            symbol.Id,
            symbol.FilePath,
            start,
            end,
            truncated,
            truncated ? totalLines : null,
            symbol.OtherFilePaths.Count > 0 ? symbol.OtherFilePaths : null,
            string.Join("\n", shown));
    }
}
```

- [ ] **Step 5: Implement the tools**

Create `Merlin.MCP\Tools\LibraryTools.cs`:

```csharp
using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Merlin.MCP.Indexing;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Merlin.MCP.Tools;

/// <summary>The MCP tools that coding agents call.</summary>
[McpServerToolType]
public sealed class LibraryTools(IIndexSource indexSource, IndexOptions options, ILogger<LibraryTools> logger)
{
    private const string SymbolHint = "No symbol found. Use search_library to search by functionality.";
    private const string AmbiguousTypeHint = "Several types match. Pass the id of one candidate as typeName.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Agents read the output: keep <, > and quotes readable in signatures and documentation.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [McpServerTool(Name = "search_library", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Search the shared Merlin base library for existing functionality. Use this before you implement reusable code.")]
    public Task<string> SearchLibrary(
        [Description("Words that describe the functionality, or a symbol name.")] string query,
        [Description("Optional kind filter: Type, Class, Struct, Interface, Enum, Delegate, Method, Constructor, Property, Field, Event or EnumMember.")] string? kind = null,
        [Description("Maximum number of results, 1 to 50.")] int limit = 20,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var result = index.Search(query, kind, limit);
            return new { totalMatches = result.TotalMatches, results = result.Results.Select(SymbolViews.Brief) };
        }, cancellationToken);

    [McpServerTool(Name = "get_symbol", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Get full details of a Merlin library symbol: signature, documentation, modifiers, base types and source location.")]
    public Task<string> GetSymbol(
        [Description("Doc-comment ID (for example M:Labman.Foo.Run(System.Int32)), full name (Namespace.Type.Member) or simple name.")] string name,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var matches = index.ResolveSymbols(name);
            if (matches.Count == 0)
                return new { totalMatches = 0, hint = SymbolHint };
            return new { totalMatches = matches.Count, results = matches.Take(20).Select(SymbolViews.Full) };
        }, cancellationToken);

    [McpServerTool(Name = "list_namespaces", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("List all namespaces of the Merlin base library with their number of public types.")]
    public Task<string> ListNamespaces(CancellationToken cancellationToken = default) =>
        RunAsync(index => index.GetNamespaces(), cancellationToken);

    [McpServerTool(Name = "get_namespace", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("List the public types in one Merlin namespace.")]
    public Task<string> GetNamespace(
        [Description("Namespace name, for example Labman.Merlin.")] string namespaceName,
        [Description("Number of types to skip.")] int offset = 0,
        [Description("Maximum number of types, 1 to 500.")] int limit = 100,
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
        }, cancellationToken);

    [McpServerTool(Name = "find_extension_methods", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Find Merlin extension methods that you can call on a type, including extensions of its base types and interfaces.")]
    public Task<string> FindExtensionMethods(
        [Description("Type name, for example BaseClass, Labman.Merlin.BaseClass, string or IEnumerable<T>.")] string typeName,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var result = index.FindExtensionMethods(typeName);
            if (result.AmbiguousTypes.Count > 0)
                return new { ambiguous = true, candidates = result.AmbiguousTypes.Select(SymbolViews.Brief), hint = AmbiguousTypeHint };

            return new
            {
                type = result.Type?.FullName ?? TypeNames.Normalize(typeName),
                matches = result.Matches.Select(m => new { matchedOn = m.MatchedOn, method = SymbolViews.Brief(m.Method) }),
                genericReceiver = result.GenericReceiver.Select(SymbolViews.Brief),
            };
        }, cancellationToken);

    [McpServerTool(Name = "get_type_members", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("List the members of a Merlin type, including members inherited from Merlin base types. Use this before you derive from a Merlin base class.")]
    public Task<string> GetTypeMembers(
        [Description("Type name or full name, for example BaseClass.")] string typeName,
        [Description("Include members inherited from Merlin base types.")] bool includeInherited = true,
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
                declared = result.Declared.Select(SymbolViews.Member),
                inherited = includeInherited
                    ? result.Inherited.Select(g => new { declaringType = g.DeclaringType, members = g.Members.Select(SymbolViews.Member) })
                    : null,
                externalBaseTypes = result.ExternalBaseTypes,
            };
        }, cancellationToken);

    [McpServerTool(Name = "get_source", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Get the C# source of a Merlin symbol declaration, including its doc comment. Long declarations are cut at 400 lines.")]
    public Task<string> GetSource(
        [Description("Doc-comment ID, full name or simple name of the symbol.")] string name,
        CancellationToken cancellationToken = default) =>
        RunAsync(index =>
        {
            var matches = index.ResolveSymbols(name);
            if (matches.Count == 0)
                return new { totalMatches = 0, hint = SymbolHint };
            if (matches.Count > 1)
                return new { ambiguous = true, candidates = matches.Take(20).Select(SymbolViews.Brief) };
            return SourceReader.Read(matches[0]);
        }, cancellationToken);

    private async Task<string> RunAsync(Func<LibraryIndex, object> query, CancellationToken cancellationToken)
    {
        LibraryIndex index;
        try
        {
            index = await indexSource.GetIndexAsync(cancellationToken).WaitAsync(options.WaitTimeout, cancellationToken);
        }
        catch (TimeoutException)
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
```

- [ ] **Step 6: Run the tests to verify that they pass**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~LibraryToolsTests"`

Expected: `Passed!` with `Failed: 0` and `Passed: 19` (the runner pads the numbers with spaces).

- [ ] **Step 7: Run the full suite**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx`

Expected: `Passed: 94`, with no build warnings.

---

### Task 6: Configuration, MCP host, end-to-end test, README and acceptance

**Files:**
- Create: `Merlin.MCP\Configuration\ConfigValidator.cs`
- Modify: `Merlin.MCP\Program.cs` (replace the stub from Task 1)
- Create: `README.md` (repository root)
- Test: `Merlin.MCP.Tests\ConfigValidatorTests.cs`, `Merlin.MCP.Tests\StdioEndToEndTests.cs`

**Interfaces:**
- Consumes: `SolutionLoader`, `IndexProvider`, `IIndexSource`, `IndexOptions` (Task 4); `LibraryTools` (Task 5); fixture `Merlin.MCP.Tests\Fixtures\SampleLibrary\SampleLibrary.csproj` (Task 4).
- Produces:
  - `ConfigValidator.VariableName = "BASE_LIBRARY_SOLUTION"` and `ConfigValidator.Validate(string? path) : string?`, which returns an error message or `null`.
  - The runnable server. Server info is `merlin-library` 1.0.0, and the server sets instructions for agents.
  - `README.md`.

- [ ] **Step 1: Write the failing configuration tests**

Create `Merlin.MCP.Tests\ConfigValidatorTests.cs`:

```csharp
using Merlin.MCP.Configuration;

namespace Merlin.MCP.Tests;

public class ConfigValidatorTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_RejectsAMissingValue(string? path)
    {
        Assert.Equal(
            "BASE_LIBRARY_SOLUTION is not set. Set it to the path of a .csproj, .sln or .slnx file.",
            ConfigValidator.Validate(path));
    }

    [Fact]
    public void Validate_RejectsOtherFileTypes()
    {
        Assert.Equal(
            @"BASE_LIBRARY_SOLUTION must point to a .csproj, .sln or .slnx file: C:\Lib\Lib.dll",
            ConfigValidator.Validate(@"C:\Lib\Lib.dll"));
    }

    [Fact]
    public void Validate_RejectsAMissingFile()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".sln");

        Assert.Equal($"BASE_LIBRARY_SOLUTION file not found: {path}", ConfigValidator.Validate(path));
    }

    [Theory]
    [InlineData(".csproj")]
    [InlineData(".SLN")]
    [InlineData(".slnx")]
    public void Validate_AcceptsAnExistingProjectOrSolution(string extension)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + extension);
        File.WriteAllText(path, "");
        try
        {
            Assert.Null(ConfigValidator.Validate(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
```

- [ ] **Step 2: Run the tests to verify that they fail**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~ConfigValidatorTests"`

Expected: the build fails with `error CS0234: The type or namespace name 'Configuration' does not exist in the namespace 'Merlin.MCP'`.

- [ ] **Step 3: Implement `ConfigValidator`**

Create `Merlin.MCP\Configuration\ConfigValidator.cs`:

```csharp
namespace Merlin.MCP.Configuration;

/// <summary>Validates the BASE_LIBRARY_SOLUTION value.</summary>
public static class ConfigValidator
{
    public const string VariableName = "BASE_LIBRARY_SOLUTION";

    private static readonly string[] Extensions = [".csproj", ".sln", ".slnx"];

    /// <summary>Returns an error message, or null when the path is valid.</summary>
    public static string? Validate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return $"{VariableName} is not set. Set it to the path of a .csproj, .sln or .slnx file.";

        if (!Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            return $"{VariableName} must point to a .csproj, .sln or .slnx file: {path}";

        if (!File.Exists(path))
            return $"{VariableName} file not found: {path}";

        return null;
    }
}
```

- [ ] **Step 4: Run the tests to verify that they pass**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~ConfigValidatorTests"`

Expected: `Passed!` with `Failed: 0` and `Passed: 8` (the runner pads the numbers with spaces).

- [ ] **Step 5: Write the failing end-to-end test**

This test starts the built server (`Merlin.MCP\bin\<Configuration>\net10.0\Merlin.MCP.dll`) with `dotnet` over stdio. The server points at the fixture project. The test checks the tool list and one `search_library` call. `dotnet test` builds the server first because the test project references it.

Create `Merlin.MCP.Tests\StdioEndToEndTests.cs`:

```csharp
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Merlin.MCP.Tests;

public class StdioEndToEndTests
{
    [Fact]
    public async Task Server_ListsToolsAndSearchesTheFixtureLibrary()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));

        // AppContext.BaseDirectory is <root>\Merlin.MCP.Tests\bin\<Configuration>\net10.0\
        var outputDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var configuration = Path.GetFileName(Path.GetDirectoryName(outputDirectory))!;
        var testsDirectory = Path.GetFullPath(Path.Combine(outputDirectory, "..", "..", ".."));
        var serverDll = Path.GetFullPath(Path.Combine(testsDirectory, "..", "Merlin.MCP", "bin", configuration, "net10.0", "Merlin.MCP.dll"));
        var fixture = Path.Combine(testsDirectory, "Fixtures", "SampleLibrary", "SampleLibrary.csproj");

        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "merlin-library",
            Command = "dotnet",
            Arguments = [serverDll],
            EnvironmentVariables = new Dictionary<string, string?> { ["BASE_LIBRARY_SOLUTION"] = fixture },
        });
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.Equal(
            ["find_extension_methods", "get_namespace", "get_source", "get_symbol", "get_type_members", "list_namespaces", "search_library"],
            tools.Select(t => t.Name).Order(StringComparer.Ordinal));

        var result = await client.CallToolAsync(
            "search_library",
            new Dictionary<string, object?> { ["query"] = "batch" },
            cancellationToken: timeout.Token);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        using var json = JsonDocument.Parse(text);
        Assert.True(json.RootElement.GetProperty("totalMatches").GetInt32() > 0, text);
    }
}
```

- [ ] **Step 6: Run the test to verify that it fails**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~StdioEndToEndTests"`

Expected: FAIL with `ModelContextProtocol.Client.ClientTransportClosedException : MCP server process exited unexpectedly (exit code: 1)`. The Task 1 stub exits with code 1.

- [ ] **Step 7: Implement the host**

Replace the content of `Merlin.MCP\Program.cs` with:

```csharp
using Merlin.MCP.Configuration;
using Merlin.MCP.Indexing;
using Merlin.MCP.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

const string serverInstructions =
    "This server describes the Merlin base library (assembly Labman.Merlin), the shared library of all Merlin-based applications. " +
    "Before you write reusable code (helpers, extension methods, base classes, dialogs, settings, communication), " +
    "call search_library to check whether Merlin already provides it. " +
    "Call find_extension_methods for a type that you already have, to see the Merlin extensions you can call on it. " +
    "Call get_type_members before you derive from a Merlin base class, to see the members you inherit. " +
    "Use get_symbol and get_source for details.";

var solutionPath = Environment.GetEnvironmentVariable(ConfigValidator.VariableName);
var configError = ConfigValidator.Validate(solutionPath);
if (configError is not null)
{
    Console.Error.WriteLine(configError);
    return 1;
}

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services.AddSingleton(new IndexOptions(Path.GetFullPath(solutionPath!), TimeSpan.FromSeconds(120)));
builder.Services.AddSingleton<SolutionLoader>();
builder.Services.AddSingleton(sp => new IndexProvider(
    sp.GetRequiredService<IndexOptions>(),
    sp.GetRequiredService<SolutionLoader>().LoadAsync,
    sp.GetRequiredService<ILogger<IndexProvider>>()));
builder.Services.AddSingleton<IIndexSource>(sp => sp.GetRequiredService<IndexProvider>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<IndexProvider>());

builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation { Name = "merlin-library", Version = "1.0.0" };
        options.ServerInstructions = serverInstructions;
    })
    .WithStdioServerTransport()
    .WithTools<LibraryTools>();

await builder.Build().RunAsync();
return 0;
```

- [ ] **Step 8: Run the test to verify that it passes**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx --filter "FullyQualifiedName~StdioEndToEndTests"`

Expected: `Passed!` with `Failed: 0` and `Passed: 1` (the runner pads the numbers with spaces).

- [ ] **Step 9: Run the full suite**

Run: `dotnet test Merlin.MCP\Merlin.MCP.slnx`

Expected: `Passed!` with `Failed: 0` and `Passed: 103`, with no build warnings.

- [ ] **Step 10: Write the README**

Create `README.md` in the repository root:

````markdown
# Merlin.MCP

A local MCP server for the Merlin base library (`Labman.Merlin`). It reads the Merlin source
with Roslyn and gives coding agents tools to find existing functionality before they write
new code.

## Tools

| Tool | Use it to |
|---|---|
| `search_library(query, kind?, limit?)` | Find symbols by functionality or name. |
| `get_symbol(name)` | Get the signature, documentation, modifiers, base types and source location of a symbol. |
| `list_namespaces()` | List the namespaces and their number of public types. |
| `get_namespace(namespaceName, offset?, limit?)` | List the public types in one namespace. |
| `find_extension_methods(typeName)` | Find the extension methods that you can call on a type, including extensions of its base types and interfaces. |
| `get_type_members(typeName, includeInherited?)` | List the members of a type, including members inherited from Merlin base types. |
| `get_source(name)` | Get the C# source of a declaration, including its doc comment (maximum 400 lines). |

The server indexes public types and their public, protected and protected internal members.

## Requirements

- .NET 10 SDK to build. .NET 10 runtime to run.
- Visual Studio or Visual Studio Build Tools with the .NET Framework 4.8 targeting pack.
  `Labman.Merlin` is a .NET Framework project, and Roslyn loads it with MSBuild.
- A Merlin source checkout that builds in Visual Studio (NuGet packages restored).

## Build and test

```powershell
dotnet test Merlin.MCP\Merlin.MCP.slnx
```

## Publish

```powershell
dotnet publish Merlin.MCP\Merlin.MCP.csproj -c Release -o C:\Tools\Merlin.MCP
```

Do not publish as a single file or self-contained. Roslyn starts MSBuild from the
`BuildHost-net472` and `BuildHost-netcore` folders next to `Merlin.MCP.dll`.

## Configuration

The server reads one environment variable:

| Variable | Value |
|---|---|
| `BASE_LIBRARY_SOLUTION` | The path of a `.csproj`, `.sln` or `.slnx` file. Recommended: `Labman.Merlin64.csproj`. |

When the value is a solution, the server keeps one project per assembly name: `x64` first,
then `AnyCPU`, then other platforms.

The server builds the index in the background when it starts. For Merlin this takes 10 to
30 seconds. Tools wait up to 120 seconds for the index. To see source changes, restart the
server.

### Copilot CLI and the Copilot app

Add the server to `~/.copilot/mcp-config.json`:

```json
{
  "mcpServers": {
    "merlin-library": {
      "type": "local",
      "command": "dotnet",
      "args": ["C:\\Tools\\Merlin.MCP\\Merlin.MCP.dll"],
      "env": {
        "BASE_LIBRARY_SOLUTION": "C:\\Users\\bbodi\\source\\repos\\MerlinBaseApplication\\BaseApp Library\\Source Code\\Labman.Merlin64.csproj"
      },
      "tools": ["*"]
    }
  }
}
```

### VS Code

Add the server to `.vscode/mcp.json` in the workspace:

```json
{
  "servers": {
    "merlin-library": {
      "type": "stdio",
      "command": "dotnet",
      "args": ["C:\\Tools\\Merlin.MCP\\Merlin.MCP.dll"],
      "env": {
        "BASE_LIBRARY_SOLUTION": "C:\\Users\\bbodi\\source\\repos\\MerlinBaseApplication\\BaseApp Library\\Source Code\\Labman.Merlin64.csproj"
      }
    }
  }
}
```

### Visual Studio

Add the same `servers` block as for VS Code to `.mcp.json` in the solution folder, or to
`%USERPROFILE%\.mcp.json` for all solutions.

## Troubleshooting

All logs go to stderr. Your MCP client shows them in its server log.

| Symptom | Cause |
|---|---|
| The server exits with code 1 and a `BASE_LIBRARY_SOLUTION` message. | The variable is not set, the file does not exist, or the extension is not `.csproj`, `.sln` or `.slnx`. |
| Tools return `Index unavailable: ...`. | MSBuild could not load the project. Read the log. Make sure that the project builds in Visual Studio. |
| Tools return `Index is still building. Retry shortly.` | The index was not ready after 120 seconds. Call the tool again. |
````

- [ ] **Step 11: Publish**

Run: `dotnet publish Merlin.MCP\Merlin.MCP.csproj -c Release -o "$env:TEMP\Merlin.MCP.publish"`

Expected: the publish succeeds. `Test-Path "$env:TEMP\Merlin.MCP.publish\BuildHost-net472"` returns `True`.

- [ ] **Step 12: Check that a missing configuration fails fast**

Run:

```powershell
$env:BASE_LIBRARY_SOLUTION = $null; dotnet "$env:TEMP\Merlin.MCP.publish\Merlin.MCP.dll"; "exit code: $LASTEXITCODE"
```

Expected: `BASE_LIBRARY_SOLUTION is not set. Set it to the path of a .csproj, .sln or .slnx file.` and then `exit code: 1`.

- [ ] **Step 13: Run the acceptance check against Merlin**

This step uses a throwaway MCP client outside the repository. On this machine, Windows blocks `.exe` files in `%TEMP%` that `dotnet run` creates, so build to a folder and start the DLL with `dotnet`.

Create `$env:TEMP\merlin-mcp-accept\accept.cs`:

```csharp
#:package ModelContextProtocol@2.4.0
// Acceptance check for Merlin.MCP.
// Usage: dotnet accept.dll <path of Merlin.MCP.dll> <path of the library .csproj, .sln or .slnx>
using System.Diagnostics;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

var transport = new StdioClientTransport(new StdioClientTransportOptions
{
    Name = "merlin-library",
    Command = "dotnet",
    Arguments = [args[0]],
    EnvironmentVariables = new Dictionary<string, string?> { ["BASE_LIBRARY_SOLUTION"] = args[1] },
});

await using var client = await McpClient.CreateAsync(transport);
var tools = await client.ListToolsAsync();
Console.WriteLine("tools: " + string.Join(", ", tools.Select(t => t.Name).Order()));

var stopwatch = Stopwatch.StartNew();
await Call("list_namespaces", new(), 200);
Console.WriteLine($"index ready after {stopwatch.Elapsed.TotalSeconds:F1} s");

foreach (var query in new[] { "process", "settings", "parameter", "position", "telemetry" })
    await Call("search_library", new() { ["query"] = query, ["limit"] = 1 }, 400);
await Call("find_extension_methods", new() { ["typeName"] = "IEnumerable<T>" }, 400);
await Call("get_type_members", new() { ["typeName"] = "BaseClass" }, 300);
await Call("get_source", new() { ["name"] = "BaseClass" }, 300);

async Task Call(string tool, Dictionary<string, object?> arguments, int maxChars)
{
    var result = await client.CallToolAsync(tool, arguments);
    var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
    Console.WriteLine($"=== {tool} {string.Join(", ", arguments.Select(a => $"{a.Key}={a.Value}"))}");
    Console.WriteLine(text.Length > maxChars ? text[..maxChars] + "..." : text);
}
```

Run:

```powershell
$accept = "$env:TEMP\merlin-mcp-accept"
dotnet build "$accept\accept.cs" -o "$accept\out"
dotnet "$accept\out\accept.dll" "$env:TEMP\Merlin.MCP.publish\Merlin.MCP.dll" "C:\Users\bbodi\source\repos\MerlinBaseApplication\BaseApp Library\Source Code\Labman.Merlin64.csproj"
```

Expected (spec 9.3):
- `tools: find_extension_methods, get_namespace, get_source, get_symbol, get_type_members, list_namespaces, search_library`
- `index ready after N s` with N < 120. During planning, N was 8–18 s.
- Each of `process`, `settings`, `parameter`, `position` and `telemetry` returns `totalMatches` > 0. Planning results were 288, 1856, 834, 1083 and 47.
- `find_extension_methods` for `IEnumerable<T>` shows `EnumerableUtilities` methods with readable signatures, for example `IEnumerable<TSource>` and not `\u003C`.
- `get_type_members` for `BaseClass` returns `"fullName":"Labman.BaseClass"` and members.
- `get_source` for `BaseClass` returns `BaseClass.cs` source with `"truncated":true`.

Then delete the throwaway client and publish output:

```powershell
Remove-Item "$env:TEMP\merlin-mcp-accept", "$env:TEMP\Merlin.MCP.publish" -Recurse -Force
```

- [ ] **Step 14: Hand over the client configuration step**

Spec 9.3 item 5 needs a real MCP client, so the user does it. Report to the user that the server is ready, and point them to the README sections "Publish" and "Copilot CLI and the Copilot app". The user publishes to a permanent folder (for example `C:\Tools\Merlin.MCP`), adds the `merlin-library` entry to `~/.copilot/mcp-config.json`, and checks that Copilot lists the 7 tools and can call `search_library`.
