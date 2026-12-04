using Spectre.Console;

namespace Grail.MCP.Dashboard.Rendering;

/// <summary>
/// Cached ASCII views of the grail turning about its stem.
/// </summary>
internal sealed class SpinningGrail
{
    private const int FramesPerTurn = 40;
    private const int GapRow = 10;
    public static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(100);

    // Each row is centered on the same axis. The blank row separates the cloud and cup.
    private static readonly string[] Front =
    [
        "@@@@@@",
        "@@::::::=@",
        "@@:::::::::@",
        "@@@@@ @@@*::::::::::###@@@@@@@@",
        "@::::*@::::::::::::::::::::@*:::@",
        "@%=:::::@::::::::::::::::::::::@::::*=@@",
        "@::::::::@::::::::::::::::::::::@::::::::@",
        "@-:::::::@+::::::::::::::::::::=@:::::::-@",
        "@@@@@@@@@@@+::::::::::::::::=@@@@@@@@@@@",
        "@@@@@@@@@@@@@@",
        "",
        "@==============================@",
        "@@-=-=-=-#-=-=-=-=-=--%-=-=-=-@@",
        "@@=-=-==@=-=-=@@=-=-=@=-=-=-@@",
        "@#=--=-=-=--=-=-=-=-=-=-#@",
        "@@@*=-=-=-=-=-==-=*@@@",
        "@=-=-@",
        "@-=-=@",
        "@=-=-@",
        "@-=-=@",
        "@=-=-@",
        "@-=-=@",
        "@+=-=-+@",
        "@@@@@@@@@@@@@@@@",
        "@=--=-=-=--=-=-@",
        "@---=-=-=-=-=-=-=-==--=@",
        "@@@@@@@@@@@@@@@@@@@@@@@@",
    ];

    private static readonly int FrontWidth = Front.Max(row => row.Length);
    private static readonly Style Cloud = new(Color.DeepSkyBlue3);
    private static readonly Style Gold = new(Color.Gold1);

    // The smaller silhouettes retain the rim, foot and gap where uniform scaling would drop them.
    public static IReadOnlyList<SpinningGrail> Sizes { get; } =
    [
        new(FrontWidth, Enumerable.Range(0, Front.Length).ToArray()),
        new(22, [1, 3, 6, 8, 9, GapRow, 11, 13, 15, 17, 20, 22, 24, 26]),
        new(14, [3, 6, 8, GapRow, 11, 14, 18, 24, 26]),
    ];

    private readonly Paragraph[] _frames = new Paragraph[FramesPerTurn];
    public int Width { get; }
    public int Height { get; }

    /// <summary>
    /// Builds a complete turn on a fixed-size canvas so the layout stays still.
    /// </summary>
    private SpinningGrail(int width, int[] rows)
    {
        Width = width;
        Height = rows.Length;
        for (var frameIndex = 0; frameIndex < FramesPerTurn; frameIndex++)
        {
            var angle = Math.Tau * frameIndex / FramesPerTurn;
            var frame = new Paragraph();
            for (var y = 0; y < rows.Length; y++)
            {
                if (y > 0) frame.Append("\n");
                var row = rows[y];
                if (row == GapRow) continue;
                var isCloud = row < GapRow;
                var line = ProjectRow(Front[row], angle, isCloud ? 0.55 : 0.75);
                frame.Append(line, isCloud ? Cloud : Gold);
            }
            _frames[frameIndex] = frame;
        }
    }

    /// <summary>
    /// Selects the current frame by elapsed time so slow terminals can skip frames.
    /// </summary>
    public Paragraph FrameAt(TimeSpan elapsed) =>
        _frames[(int)(elapsed.Ticks / FrameInterval.Ticks % FramesPerTurn)];

    /// <summary>
    /// Projects an elliptical slice and samples the lettering on its visible surface.
    /// </summary>
    private string ProjectRow(string front, double angle, double depthRatio)
    {
        var cos = Math.Cos(angle);
        var depth = depthRatio * Math.Sin(angle);
        var scale = Math.Sqrt(cos * cos + depth * depth);
        var span = Math.Max(1, (int)Math.Round(front.Length * scale * Width / FrontWidth));
        var left = (Width - span) / 2;
        var line = new string(' ', Width).ToCharArray();
        line[left] = line[left + span - 1] = '@';

        var rotation = Math.Atan2(depth, cos);
        for (var x = 1; x < span - 1; x++)
        {
            var across = span == 3 ? 0 : 2.0 * (x - 1) / (span - 3) - 1;
            var surface = Math.Sin(Math.Asin(across) - rotation);
            var source = 1 + (int)Math.Round((surface + 1) / 2 * (front.Length - 3));
            line[left + x] = front[source];
        }
        return new string(line);
    }
}
