using Grail.MCP.Dashboard.Rendering;
using Spectre.Console;

namespace Grail.MCP.Tests.Dashboard;

/// <summary>
/// Checks the artwork and its rotation independently of terminal refresh timing.
/// </summary>
public class SpinningGrailTests
{
    /// <summary>
    /// The front view preserves the approved three clouds and eight-row Grail.
    /// </summary>
    [Fact]
    public void FrontMatchesTheApprovedArtwork()
    {
        var rows = Draw(SpinningGrail.Sizes[0], TimeSpan.Zero);
        Assert.Equal(
        [
            ".---.",
            ".---..-'   '-..---.",
            "(    (         )    )",
            "'----'-------'----'"
        ], rows[..4].Select(row => row.Trim()));
        Assert.Equal(
        [
            "===================",
            @"\=(o)==(o)==(o)=/",
            "'----===----'",
            "|=|",
            "|=|",
            "|=|",
            @"_/===\_",
            "[=============]"
        ], rows[^8..].Select(row => row.Trim()));
    }

    /// <summary>
    /// The jewels and sparks move while the stem, base and outer edges stay aligned at every size.
    /// </summary>
    [Fact]
    public void AllSizesKeepTheGrailCenteredThroughoutTheTurn()
    {
        foreach (var grail in SpinningGrail.Sizes)
        {
            var front = Draw(grail, TimeSpan.Zero);
            var bands = new HashSet<string>();
            var lights = new HashSet<string>();
            Assert.True(front[^8].Trim().Length * 4 >= front[^1].Trim().Length * 5);
            for (var ms = 0; ms < 4000; ms += 50)
            {
                var rows = Draw(grail, TimeSpan.FromMilliseconds(ms));
                Assert.Equal(grail.Height, rows.Length);
                Assert.All(rows, row =>
                {
                    Assert.InRange(row.Length, 1, grail.Width);
                    Assert.All(row, c => Assert.InRange(c, ' ', '~'));
                    Assert.Equal(grail.Width / 2, row.Length - row.TrimStart().Length + row.Trim().Length / 2);
                });
                var sparks = string.Join('\n', rows.Where(row => row.Contains('*')));
                Assert.NotEmpty(sparks);
                lights.Add(sparks);
                Assert.Equal(3, rows[^7].Count(c => c == 'o'));
                Assert.Equal(front[^8], rows[^8]);
                Assert.Equal(front[^6..], rows[^6..]);
                bands.Add(rows[^7]);
            }
            Assert.True(bands.Count >= 5);
            Assert.True(lights.Count >= 3);
            Assert.Same(grail.FrameAt(TimeSpan.Zero), grail.FrameAt(TimeSpan.FromSeconds(4)));
        }
    }

    /// <summary>
    /// Renders literal ASCII cells without terminal escape sequences.
    /// </summary>
    private static string[] Draw(SpinningGrail grail, TimeSpan elapsed)
    {
        using var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, Out = new AnsiConsoleOutput(writer) });
        console.Profile.Width = grail.Width;
        console.Write(grail.FrameAt(elapsed));
        return writer.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
    }
}
