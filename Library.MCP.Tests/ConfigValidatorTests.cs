using Library.MCP.Configuration;

namespace Library.MCP.Tests;

public class ConfigValidatorTests
{
    [Fact]
    public void NoteRoots_AreRelativeToConfiguredProjectAndIgnoreDuplicateAndEmptySegments()
    {
        var projectDirectory = Path.Combine(Path.GetTempPath(), "workspace");
        var project = Path.Combine(projectDirectory, "Library.csproj");
        Assert.Equal([Path.Combine(projectDirectory, "docs")],
            ConfigValidator.NoteRoots(" docs ; ;./docs/;", project, Assert.Fail));
        Assert.Empty(ConfigValidator.NoteRoots(null, project, Assert.Fail));
    }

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
