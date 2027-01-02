// AnimeMatrix text: the 180 degree rotation of lit pixels, and the scroll
// frames of running text on a preview device that sends nothing.

using GHelper.Linux.AnimeMatrix;
using GHelper.Linux.Helpers;
using GHelper.Linux.UI;

namespace GHelper.Linux.Tests;

public static class MatrixTextTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- AnimeMatrix text ---");

        Harness.Scenario("MatrixText_FlipTurnsLinesAsOneBlock", _ =>
        {
            var line1 = new List<(int x, int y, byte v)> { (0, 0, 10), (2, 0, 20) };
            var line2 = new List<(int x, int y, byte v)> { (0, 3, 30) };

            MatrixText.Flip(line1, line2);

            Harness.AssertEqual((2, 3, (byte)10), line1[0], "line 1, first pixel");
            Harness.AssertEqual((0, 3, (byte)20), line1[1], "line 1, second pixel");
            Harness.AssertEqual((2, 0, (byte)30), line2[0], "line 2 moves above line 1");
        });

        Harness.Scenario("MatrixText_FlipTwiceRestoresPixels", _ =>
        {
            var line = new List<(int x, int y, byte v)> { (3, 1, 50), (7, 4, 60), (5, 9, 70) };
            var before = line.ToList();

            MatrixText.Flip(line);
            MatrixText.Flip(line);

            Harness.Assert(before.SequenceEqual(line), "pixels after two flips");
        });

        Harness.Scenario("MatrixText_FlipKeepsEmptyLines", _ =>
        {
            var empty = new List<(int x, int y, byte v)>();
            MatrixText.Flip(empty, new List<(int x, int y, byte v)>());
            Harness.AssertEqual(0, empty.Count, "empty line");
        });

        Harness.Scenario("AnimeMatrix_NeedsTheDevice", sb =>
        {
            var model = typeof(AppConfig).GetField("_model", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            string hid = Path.Combine(sb.TempRoot, "sys", "bus", "hid", "devices");
            try
            {
                model.SetValue(null, "ROG Zephyrus G14 GA401QM_GA401QM");
                Harness.Assert(!AnimeMatrixDevice.IsAnimeMatrix(), "no HID devices");
                Directory.CreateDirectory(Path.Combine(hid, "0003:0B05:19B6.0001"));
                Harness.Assert(!AnimeMatrixDevice.IsAnimeMatrix(), "GA401 with a keyboard only");
                Directory.CreateDirectory(Path.Combine(hid, "0003:0B05:193B.0002"));
                Harness.Assert(AnimeMatrixDevice.IsAnimeMatrix(), "GA401 with a matrix");
            }
            finally
            {
                model.SetValue(null, null);
                if (Directory.Exists(hid))
                    Directory.Delete(hid, true);
            }
        });

        Harness.Scenario("AnimeMatrix_LedAtIsZeroOutsideTheGrid", _ =>
        {
            // Text sits at the bottom of its bitmap; the top rows are off the matrix.
            using var dev = AnimeMatrixDevice.ForPreview();
            dev.DrawText([Line(0, 0, (0, dev.TextHeight - 3, 200))]);

            Harness.AssertEqual((byte)0, dev.LedAt(-1, 0), "left of the grid");
            Harness.AssertEqual((byte)0, dev.LedAt(0, dev.MaxRows), "below the grid");
            Harness.Assert(Lit(dev) == 1, "one lit LED for one pixel");
        });

        Harness.Scenario("AnimeMatrix_OffsetMovesTheLine", _ =>
        {
            using var dev = AnimeMatrixDevice.ForPreview();
            var pixel = (0, dev.TextHeight - 3, (byte)200);

            dev.DrawText([Line(0, 0, pixel)]);
            var rest = LitLed(dev);
            dev.DrawText([Line(2, 1, pixel)]);
            var moved = LitLed(dev);

            Harness.AssertEqual((rest.x + 2, rest.y + 1), moved, "LED after the offset");
        });

        Harness.Scenario("AnimeMatrix_NearestLineIndexIsTheCloserOne", _ =>
        {
            using var dev = AnimeMatrixDevice.ForPreview();
            int bottom = dev.TextHeight - 3;
            TextLine[] lines = [Line(0, 0, (0, bottom, 200)), Line(10, 20, (0, bottom, 200))];

            dev.DrawText([lines[1]]);
            var led = LitLed(dev);

            Harness.AssertEqual(1, dev.NearestLineIndex(lines, led.x, led.y), "line under the LED");
            Harness.AssertEqual(-1, dev.NearestLineIndex([Line(0, 0)], led.x, led.y), "no pixels");
        });

        // Empty lines draw no pixels, so no font is needed here.
        Harness.Scenario("MatrixText_DrawScrollsOnlyRunningTextThatIsNotDragged", _ =>
        {
            using var dev = AnimeMatrixDevice.ForPreview();
            MatrixText.SetText(1, "");
            MatrixText.SetText(2, "");
            try
            {
                MatrixText.Running = false;
                Harness.Assert(!MatrixText.Draw(dev), "still text");

                MatrixText.Running = true;
                Harness.Assert(MatrixText.Draw(dev), "running text scrolls");
                Harness.Assert(!MatrixText.Draw(dev, new LineOffset(1, 2, 3)), "a dragged line stands still");
                Harness.AssertEqual((int?)null, MatrixText.NearestLine(dev, 0, 0), "no line without pixels");
            }
            finally
            {
                MatrixText.Running = false;
                MatrixText.SetText(1, "Hello!");
            }
        });

        // Odd rows sit half a dot (6 pixels) to the right; one LED is 12 by 4 pixels.
        Harness.Scenario("LedPreview_LedAtFollowsTheHalfDotRows", _ =>
        {
            Harness.AssertEqual((0, 0), LedPreview.LedAt(5, 3, 1), "first LED");
            Harness.AssertEqual((1, 0), LedPreview.LedAt(13, 1, 1), "next LED in row 0");
            Harness.AssertEqual((0, 1), LedPreview.LedAt(17, 5, 1), "row 1 starts half a dot right");
            Harness.AssertEqual((-1, 1), LedPreview.LedAt(5, 5, 1), "left of row 1");
            Harness.AssertEqual((1, 0), LedPreview.LedAt(26, 2, 2), "image shown at twice the size");
        });

        Harness.Scenario("MatrixText_ClockOffsetHasItsOwnKeys", _ =>
        {
            try
            {
                MatrixText.SetOffset(new LineOffset(MatrixText.Clock, 3, -4));
                MatrixText.SetOffset(new LineOffset(1, 7, 8));
                Harness.AssertEqual(new LineOffset(MatrixText.Clock, 3, -4), MatrixText.Offset(MatrixText.Clock), "clock");
                Harness.AssertEqual(new LineOffset(1, 7, 8), MatrixText.Offset(1), "line 1");
            }
            finally
            {
                MatrixText.SetOffset(new LineOffset(MatrixText.Clock, 0, 0));
                MatrixText.SetOffset(new LineOffset(1, 0, 0));
            }
        });

        // Rotated text scrolls the other way: the frames run backwards.
        Harness.Scenario("AnimeMatrix_ReversedScrollFramesRunBackwards", _ =>
        {
            using var forward = AnimeMatrixDevice.ForPreview();
            using var reverse = AnimeMatrixDevice.ForPreview();
            int bottom = forward.TextHeight - 3;
            TextLine[] lines = [Line(0, 0, (0, bottom, 255), (1, bottom, 255), (0, bottom - 1, 255)) with { Width = 2 }];

            forward.BuildScrollFrames(lines, false);
            reverse.BuildScrollFrames(lines, true);

            var frames = new List<byte[]>();
            int count = forward.MaxRows + 2 + forward.FullRows / 2 + 6 + 1;
            for (int i = 0; i < count; i++)
            {
                forward.PresentNextFrame();
                frames.Add(Snapshot(forward));
            }

            for (int i = count - 1; i >= 0; i--)
            {
                reverse.PresentNextFrame();
                Harness.Assert(frames[i].SequenceEqual(Snapshot(reverse)), $"reversed frame {count - 1 - i}");
            }

            Harness.Assert(frames.Any(f => f.Any(v => v > 0)), "text is on the matrix in some frame");
        });
    }

    private static TextLine Line(int offsetX, int offsetY, params (int x, int y, byte v)[] lit) =>
        new([.. lit], 1, new LineOffset(1, offsetX, offsetY));

    private static int Lit(AnimeMatrixDevice dev) => Snapshot(dev).Count(v => v > 0);

    private static (int x, int y) LitLed(AnimeMatrixDevice dev)
    {
        for (int y = 0; y < dev.MaxRows; y++)
            for (int x = 0; x < dev.MaxColumns; x++)
                if (dev.LedAt(x, y) > 0)
                    return (x, y);
        return (-1, -1);
    }

    private static byte[] Snapshot(AnimeMatrixDevice dev)
    {
        var leds = new List<byte>();
        for (int y = 0; y < dev.MaxRows; y++)
            for (int x = 0; x < dev.MaxColumns; x++)
                leds.Add(dev.LedAt(x, y));
        return [.. leds];
    }
}
