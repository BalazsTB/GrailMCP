using Spectre.Console;

namespace Grail.MCP.Dashboard.Rendering;

/// <summary>
/// Cached ASCII animation of three clouds, falling light and a rotating, ruby-set Grail.
/// </summary>
internal sealed class SpinningGrail
{
    private const int FramesPerSecond = 15;
    private const int FramesPerTurn = 4 * FramesPerSecond;
    public static readonly TimeSpan FrameInterval = TimeSpan.FromSeconds(1d / FramesPerSecond);

    private static readonly Style[] Gold =
    [
        new(new Color(180, 102, 24)), new(new Color(225, 154, 32)), new(new Color(255, 202, 56)),
        new(new Color(255, 228, 119)), new(new Color(255, 249, 192))
    ];
    private static readonly Style CloudEdge = new(new Color(148, 189, 206));
    private static readonly Style CloudFace = new(new Color(203, 228, 239));
    private static readonly Style CloudLight = new(new Color(239, 251, 255));
    private static readonly Style Shadow = new(new Color(113, 151, 172));
    private static readonly Style Spark = new(new Color(255, 251, 220), decoration: Decoration.Bold);
    private static readonly Style Ruby = new(new Color(255, 84, 107));
    private static readonly Style RubyLight = new(new Color(255, 153, 165), decoration: Decoration.Bold);

    // Odd row widths keep the clouds, bowl, stem and pedestal on the same terminal cell.
    public static IReadOnlyList<SpinningGrail> Sizes { get; } =
    [
        new(
            [("", ".---.", ""), (".---.", ".-'   '-.", ".---."), ("(    ", "(         )", "    )"), ("'----", "'-------'", "----'")],
            ["===================", @"\===============/", "'----===----'", "|=|", "|=|", "|=|", @"_/===\_", "[=============]"],
            [0, 4, 2, 5, 1], 3),
        new(
            [("", ".---.", ""), (".-", "(     )", "-."), ("(___", "(___)", "___)")],
            ["=============", @"\=========/", "'--===--'", "|=|", "|=|", "|=|", @"_/===\_", "[=======]"],
            [0, 2, 4], 2)
    ];

    private readonly Paragraph[] _frames = new Paragraph[FramesPerTurn];
    public int Width { get; }
    public int Height { get; }

    /// <summary>
    /// Builds a seamless four-second loop. The falling light runs independently of actual index activity.
    /// </summary>
    private SpinningGrail((string Left, string Center, string Right)[] clouds, string[] cup, int[] offsets, int gap)
    {
        Width = Math.Max(cup[0].Length, clouds.Max(row => row.Left.Length + row.Center.Length + row.Right.Length));
        Height = clouds.Length + gap + cup.Length;
        for (var index = 0; index < FramesPerTurn; index++)
        {
            var angle = Math.Tau * index / FramesPerTurn;
            var frame = new Paragraph();
            for (var y = 0; y < clouds.Length; y++)
            {
                var (left, center, right) = clouds[y];
                var edge = y == clouds.Length - 1 ? Shadow : CloudEdge;
                Indent(frame, left.Length + center.Length + right.Length);
                if (left.Length > 0) frame.Append(left, edge);
                for (var x = 0; x < center.Length; x++)
                {
                    var gleam = Math.Cos(.39 * (x - center.Length / 2) + angle - .32 * y);
                    frame.Append(center[x].ToString(), gleam > .72 ? CloudLight : CloudFace);
                }
                if (right.Length > 0) frame.Append(right, edge);
                frame.Append("\n");
            }

            // Three complete passes per turn keep the falling points in step across the loop boundary.
            var phase = index * 3 * 6 / FramesPerTurn;
            DrawLights(frame, offsets, gap, phase);
            DrawCup(frame, cup, angle, offsets, phase);
            _frames[index] = frame;
        }
    }

    /// <summary>
    /// Uses elapsed time so a slow redraw skips missed frames without accumulating drift.
    /// </summary>
    public Paragraph FrameAt(TimeSpan elapsed) =>
        _frames[(int)(elapsed.Ticks * FramesPerSecond / TimeSpan.TicksPerSecond % FramesPerTurn)];

    /// <summary>
    /// Centers a row without leaving trailing spaces that could wrap at the terminal edge.
    /// </summary>
    private void Indent(Paragraph frame, int length)
    {
        var spaces = (Width - length) / 2;
        if (spaces > 0) frame.Append(new string(' ', spaces));
    }

    /// <summary>
    /// Staggers the lights in three-cell columns so at least one spark is always visible.
    /// </summary>
    private void DrawLights(Paragraph frame, int[] offsets, int gap, int phase)
    {
        for (var y = 0; y < gap; y++)
        {
            Indent(frame, offsets.Length * 3 - 2);
            for (var i = 0; i < offsets.Length; i++)
            {
                if (i > 0) frame.Append("  ");
                var (mark, style) = ((phase + offsets[i] - y + 6) % 6) switch
                {
                    0 => ("*", Spark),
                    1 => (":", CloudFace),
                    5 => (".", CloudEdge),
                    _ => (".", Shadow)
                };
                frame.Append(mark, style);
            }
            frame.Append("\n");
        }
    }

    /// <summary>
    /// Rotates the highlights and jewels together while keeping the chalice silhouette fixed.
    /// </summary>
    private void DrawCup(Paragraph frame, string[] cup, double angle, int[] offsets, int phase)
    {
        for (var y = 0; y < cup.Length; y++)
        {
            if (y > 0) frame.Append("\n");
            var line = cup[y];
            Indent(frame, line.Length);
            var styles = new Style[line.Length];
            for (var x = 0; x < line.Length; x++)
            {
                var u = (2d * x + 1) / line.Length - 1;
                var facet = Math.Cos(6 * (Math.Asin(u) - angle));
                var reflection = Math.Exp(-18 * Math.Pow(u + .33, 2));
                var light = 1.65 + 1.35 * reflection + 1.05 * facet - .45 * u;
                styles[x] = line[x] == '=' ? Gold[Math.Clamp((int)Math.Round(light), 0, 4)] : Gold[1];
            }
            if (y == 0)
            {
                var start = line.Length / 2 - offsets.Length / 2 * 3;
                for (var i = 0; i < offsets.Length; i++)
                    if ((phase + offsets[i]) % 6 == 3) styles[start + i * 3] = Gold[4];
            }
            if (y == 1) line = RubyBand(line, styles, angle);

            // Coalesce adjoining colors to limit the number of terminal style changes.
            for (var start = 0; start < line.Length;)
            {
                var end = start + 1;
                while (end < line.Length && styles[end] == styles[start]) end++;
                frame.Append(line[start..end], styles[start]);
                start = end;
            }
        }
    }

    /// <summary>
    /// Projects the front three of six equally spaced rubies onto the curved bowl.
    /// The narrow version omits the gold settings to leave room for the stones to move.
    /// </summary>
    private static string RubyBand(string line, Style[] styles, double angle)
    {
        var band = line.ToCharArray();
        var center = band.Length / 2;
        var settings = band.Length >= 17;
        var radius = center - (settings ? 2 : 1);
        const double pitch = Math.Tau / 6;
        var turn = (angle + pitch / 2) % pitch - pitch / 2;
        for (var i = -1; i <= 1; i++)
        {
            var longitude = turn + i * pitch;
            var depth = Math.Cos(longitude);
            var x = center + (int)Math.Round(radius * Math.Sin(longitude));
            if (settings)
            {
                band[x - 1] = '(';
                band[x + 1] = ')';
                styles[x - 1] = styles[x + 1] = Gold[depth > .65 ? 4 : depth > .3 ? 2 : 0];
            }
            band[x] = 'o';
            styles[x] = depth > .92 ? RubyLight : Ruby;
        }
        return new string(band);
    }
}
