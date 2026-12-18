using Grail.MCP.Indexing.CSharp;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grail.MCP.Tests;

public class SolutionLoaderTests
{
    private static readonly string FixturesDirectory =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures"));

    private readonly SolutionLoader _loader = new(NullLogger<SolutionLoader>.Instance);

    [Fact]
    public void SelectProjects_KeepsOneProjectPerAssemblyAndPrefersX64()
    {
        using var workspace = new AdhocWorkspace();
        var library32 = AddProject(workspace, "Library32", "Example.Library", Platform.X86);
        var library64 = AddProject(workspace, "Library64", "Example.Library", Platform.X64);
        var tools = AddProject(workspace, "Tools", "Example.Tools", Platform.AnyCpu);

        var selected = _loader.SelectProjects([library32, library64, tools]);

        Assert.Equal(["Library64", "Tools"], selected.Select(p => p.Name));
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
        using var workspace = MSBuildWorkspace.Create();
        var (solution, selected) = await _loader.OpenAsync(workspace, Path.Combine(FixturesDirectory, relativePath), CancellationToken.None);
        var compilation = await solution.GetProject(Assert.Single(selected))!.GetCompilationAsync();
        Assert.NotNull(compilation);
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
