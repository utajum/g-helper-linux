using GHelper.Linux.Helpers;
using SkiaSharp;

namespace GHelper.Linux.AnimeMatrix;

/// <summary>Text line 1 or 2, or the clock (<see cref="MatrixText.Clock"/>), with an offset in LEDs on the planar grid.</summary>
public readonly record struct LineOffset(int Line, int X, int Y);

/// <summary>One text line on the matrix: its lit pixels, width, and offset.</summary>
public sealed record TextLine(List<(int x, int y, byte v)> Lit, int Width, LineOffset Offset);

/// <summary>
/// Text on the AnimeMatrix lid display: the settings of line 1 and line 2, how
/// they are drawn still or scrolling, the clock, and the 180 degree rotation.
/// The matrix and the preview of the Matrix window draw through this module.
/// </summary>
public static class MatrixText
{
    public const int MinSize = 8;
    public const int MaxSize = 30;

    /// <summary>Time of one scroll frame, in milliseconds.</summary>
    public const int FrameTime = 100;

    /// <summary>Line number of the clock in a <see cref="LineOffset"/>.</summary>
    public const int Clock = 0;

    /// <summary>Config key prefix of line 1, line 2 or the clock.</summary>
    private static string Prefix(int line) => line switch
    {
        Clock => "matrix_clock",
        2 => "matrix_text2",
        _ => "matrix_text",
    };

    public static string Text(int line) => AppConfig.GetString(Prefix(line), line == 2 ? "" : "Hello!") ?? "";

    public static void SetText(int line, string text) => AppConfig.Set(Prefix(line), text);

    public static int Size(int line) => Math.Clamp(AppConfig.Get(Prefix(line) + "_size", 15), MinSize, MaxSize);

    public static void SetSize(int line, int size) => AppConfig.Set(Prefix(line) + "_size", size);

    /// <summary>Text scrolls across the matrix instead of standing still.</summary>
    public static bool Running
    {
        get => AppConfig.Is("matrix_text_running");
        set => AppConfig.Set("matrix_text_running", value ? 1 : 0);
    }

    /// <summary>Text and clock are rotated by 180 degrees.</summary>
    public static bool Rotated
    {
        get => AppConfig.Is("matrix_flip");
        set => AppConfig.Set("matrix_flip", value ? 1 : 0);
    }

    /// <summary>Offset of a text line or the clock on the planar LED grid, set by dragging it in the preview.</summary>
    public static LineOffset Offset(int line) =>
        new(line, AppConfig.Get(Prefix(line) + "_x", 0), AppConfig.Get(Prefix(line) + "_y", 0));

    public static void SetOffset(LineOffset offset)
    {
        AppConfig.Set(Prefix(offset.Line) + "_x", offset.X);
        AppConfig.Set(Prefix(offset.Line) + "_y", offset.Y);
    }

    /// <summary>
    /// Draws line 1 and line 2 into the display buffer of dev, or builds scroll
    /// frames when matrix_text_running is set. <paramref name="moved"/> gives a
    /// line another offset while it is dragged; the text then stands still.
    /// Returns true when it built scroll frames.
    /// </summary>
    public static bool Draw(AnimeMatrixDevice dev, LineOffset? moved = null)
    {
        var lines = Lines(dev);
        if (moved is { } m)
            lines[m.Line - 1] = lines[m.Line - 1] with { Offset = m };

        if (Running && moved is null)
        {
            dev.BuildScrollFrames(lines, Rotated);
            return true;
        }

        dev.DrawText(lines);
        return false;
    }

    /// <summary>Line 1 or 2 with a lit pixel nearest to planar (x, y), or null when both are empty.</summary>
    public static int? NearestLine(AnimeMatrixDevice dev, int x, int y) =>
        dev.NearestLineIndex(Lines(dev), x, y) is int index and >= 0 ? index + 1 : null;

    /// <summary>
    /// Draws the clock into the display buffer at its offset, rotated by 180 degrees
    /// when matrix_flip is set. <paramref name="moved"/> is the offset while it is dragged.
    /// </summary>
    public static void DrawClock(AnimeMatrixDevice dev, LineOffset? moved = null)
    {
        string timeFormat = AppConfig.GetString("matrix_time", "HH:mm") ?? "HH:mm";
        string dateFormat = AppConfig.GetString("matrix_date", "yy.MM.dd") ?? "yy.MM.dd";

        if (DateTime.Now.Second % 2 != 0)
            timeFormat = timeFormat.Replace(":", "  ");

        var lit = new List<(int x, int y, byte v)>();

        switch (dev.Model)
        {
            case AnimeType.STRIX:
                lit.AddRange(ClockPixels(dev, DateTime.Now.ToString(timeFormat), 15, 4, 20));
                break;
            default:
                lit.AddRange(ClockPixels(dev, DateTime.Now.ToString(timeFormat), 15, 7 - dev.FullRows / 2, 25));
                lit.AddRange(ClockPixels(dev, DateTime.Now.ToString(dateFormat), 11.5f, 0, 14));
                break;
        }

        if (Rotated)
            Flip(lit);

        var offset = moved ?? Offset(Clock);
        dev.Clear();
        dev.PlotText(lit, 5, offset.X, offset.Y);
    }

    /// <summary>
    /// Rotates all lines by 180 degrees as one block: each pixel moves to the
    /// opposite side of the middle of the bounds of all lines.
    /// </summary>
    public static void Flip(params List<(int x, int y, byte v)>[] lines)
    {
        var all = lines.SelectMany(line => line).ToList();
        if (all.Count == 0)
            return;

        int sumX = all.Min(p => p.x) + all.Max(p => p.x);
        int sumY = all.Min(p => p.y) + all.Max(p => p.y);

        foreach (var line in lines)
            for (int i = 0; i < line.Count; i++)
                line[i] = (sumX - line[i].x, sumY - line[i].y, line[i].v);
    }

    /// <summary>
    /// Line 1 and line 2 from config as lit pixels with their offsets, rotated
    /// by 180 degrees as one block when matrix_flip is set.
    /// </summary>
    private static List<TextLine> Lines(AnimeMatrixDevice dev)
    {
        string text2 = Text(2);

        // Line 1 sits on top of line 2.
        var lit1 = TextPixels(Text(1), Size(1), text2.Length > 0 ? Size(2) : 0, dev.TextHeight, out int width1);
        var lit2 = TextPixels(text2, Size(2), 0, dev.TextHeight, out int width2);

        if (Rotated)
            Flip(lit1, lit2);

        return [new(lit1, width1, Offset(1)), new(lit2, width2, Offset(2))];
    }

    /// <summary>Lit pixels of one clock line: drawn at x, with its top y rows above the bottom.</summary>
    private static List<(int x, int y, byte v)> ClockPixels(AnimeMatrixDevice dev, string text, float fontSize, int x, int y)
    {
        int height = dev.TextHeight;
        using var typeface = SKTypeface.FromFamilyName("monospace", SKFontStyle.Normal);
        using var font = new SKFont(typeface, fontSize);
        return Rasterize(text, font, dev.MaxRows, height, x, height - y - font.Metrics.Ascent);
    }

    /// <summary>Lit pixels of one text line, with the bottom of its line box <paramref name="bottom"/> rows above the bitmap bottom.</summary>
    private static List<(int x, int y, byte v)> TextPixels(string text, float fontSize, float bottom, int height, out int width)
    {
        width = 0;
        if (text.Length == 0)
            return [];

        using var typeface = SKTypeface.FromFamilyName("monospace", SKFontStyle.Bold);
        using var font = new SKFont(typeface, fontSize);
        width = (int)Math.Ceiling(font.MeasureText(text));
        if (width == 0)
            return [];

        return Rasterize(text, font, width, height, 0, height - bottom - font.Metrics.Descent);
    }

    /// <summary>Draws text with SkiaSharp and returns the pixels brighter than 20.</summary>
    private static List<(int x, int y, byte v)> Rasterize(string text, SKFont font, int width, int height, float x, float baseline)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Black);

        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = false };
        canvas.DrawText(text, x, baseline, SKTextAlign.Left, font, paint);

        var lit = new List<(int x, int y, byte v)>();
        var pixels = bmp.Pixels;
        for (int py = 0; py < height; py++)
        {
            for (int px = 0; px < width; px++)
            {
                var pixel = pixels[py * width + px];
                int color = (pixel.Red + pixel.Green + pixel.Blue) / 3;
                if (color > 20)
                    lit.Add((px, py, (byte)color));
            }
        }

        return lit;
    }
}
