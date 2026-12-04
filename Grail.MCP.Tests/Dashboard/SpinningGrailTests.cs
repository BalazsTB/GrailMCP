using Grail.MCP.Dashboard.Rendering;
using Spectre.Console;

namespace Grail.MCP.Tests.Dashboard;

/// <summary>
/// Checks the artwork and its rotation independently of terminal refresh timing.
/// </summary>
public class SpinningGrailTests
{
    /// <summary>
    /// The full-size front shows the supplied cloud, chalice rim, and base.
    /// </summary>
    [Fact]
    public void FullSizeFrontKeepsTheReferenceArtwork()
    {
        var front = Draw(SpinningGrail.Sizes[0], TimeSpan.Zero);
        Assert.Contains("@::::::::@::::::::::::::::::::::@::::::::@", front);
        Assert.Contains("@==============================@", front);
        Assert.Contains("@---=-=-=-=-=-=-=-==--=@", front);
    }

    /// <summary>
    /// Each size changes orientation on a fixed canvas and returns to its front after one turn.
    /// </summary>
    [Fact]
    public void AllSizesRotateAndLoop()
    {
        foreach (var grail in SpinningGrail.Sizes)
        {
            var front = Draw(grail, TimeSpan.Zero);
            var side = Draw(grail, TimeSpan.FromSeconds(1));
            Assert.NotEqual(front, side);
            Assert.Equal(grail.Height, side.Split('\n').Length);
            Assert.All(side.Split('\n'), line => Assert.InRange(line.Length, 0, grail.Width));
            Assert.Equal(front, Draw(grail, TimeSpan.FromSeconds(4)));
        }
    }

    /// <summary>
    /// Renders literal ASCII cells without terminal escape sequences.
    /// </summary>
    private static string Draw(SpinningGrail grail, TimeSpan elapsed)
    {
        using var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, Out = new AnsiConsoleOutput(writer) });
        console.Profile.Width = grail.Width;
        console.Write(grail.FrameAt(elapsed));
        return writer.ToString().ReplaceLineEndings("\n").TrimEnd('\n');
    }
}
