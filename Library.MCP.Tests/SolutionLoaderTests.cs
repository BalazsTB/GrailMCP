using Library.MCP.Indexing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.Logging.Abstractions;

namespace Library.MCP.Tests;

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

        var compilation = Assert.Single(compilations).Compilation!;
        var batch = Assert.Single(SymbolExtractor.Extract(compilation), s => s.Name == "Batch");
        Assert.Equal("Splits a collection into batches of a fixed size. Useful for bulk database operations.", batch.Summary);
        Assert.Equal("System.Collections.Generic.IEnumerable", batch.ReceiverTypeKey);
    }

    [Fact]
    public async Task LoadAsync_IncludesEvaluatedPagesAndResourcesWithTheirLogicalPaths()
    {
        var path = Path.Combine(FixturesDirectory, "ThemeKit", "ThemeKit.csproj");
        var project = Assert.Single(await _loader.LoadAsync(path, CancellationToken.None));
        Assert.Equal("ThemeKit", project.AssemblyName);
        Assert.Equal(["CustomersView.xaml", "Loose.xaml", "Themes/Dark.xaml", "Themes/Light.xaml", "Themes/Palette.xaml"],
            project.XamlFiles.Select(f => f.LogicalPath).Order(StringComparer.Ordinal));
        Assert.True(Assert.Single(project.XamlFiles, f => f.LogicalPath == "Loose.xaml").UsageOnly);
        var linked = Assert.Single(project.XamlFiles, f => f.LogicalPath == "Themes/Dark.xaml");
        Assert.Equal(Path.Combine(FixturesDirectory, "Shared", "DarkButtons.xaml"), linked.FilePath);
        Assert.Equal("Palette.xaml", Path.GetFileName(Assert.Single(project.XamlFiles, f => f.LogicalPath == "Themes/Palette.xaml").FilePath));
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
