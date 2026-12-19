using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using GHelper.Linux.AnimeMatrix;
using SkiaSharp;

namespace GHelper.Linux.UI;

/// <summary>
/// Paints the LEDs of an AnimeMatrix grid as dots, with rows offset by half a
/// dot like the LEDs on the lid, and finds the LED under a point of that image.
/// </summary>
public sealed class LedPreview : IDisposable
{
    // Size of one LED in the bitmap.
    private const int Cell = 12;
    private const int Row = 4;

    private WriteableBitmap? _bitmap;

    /// <summary>Paints the LEDs of dev into the one bitmap that this preview keeps, and returns it.</summary>
    public Bitmap Paint(AnimeMatrixDevice dev)
    {
        var size = new PixelSize(dev.MaxColumns * Cell + Cell, dev.MaxRows * Row + Row);
        if (_bitmap?.PixelSize != size)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }

        using var buffer = _bitmap.Lock();
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info, buffer.Address, buffer.RowBytes);
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(10, 10, 26));

        using var paint = new SKPaint { IsAntialias = true };
        for (int y = 0; y < dev.MaxRows; y++)
        {
            for (int x = dev.FirstX(y); x < Math.Min(dev.Width(y), dev.MaxColumns); x++)
            {
                byte v = dev.LedAt(x, y);
                paint.Color = v > 0 ? new SKColor(v, v, v) : new SKColor(35, 35, 35);
                float left = x * Cell + (y % 2) * Cell / 2;
                canvas.DrawOval(new SKRect(left, y * Row, left + Cell / 2 + 1, y * Row + Row - 1), paint);
            }
        }

        return _bitmap;
    }

    /// <summary>The planar LED under (x, y) of the image, shown at <paramref name="scale"/> times the bitmap size.</summary>
    public static (int x, int y) LedAt(double x, double y, double scale)
    {
        int row = (int)Math.Floor(y / scale / Row);
        int column = (int)Math.Floor((x / scale - Math.Abs(row) % 2 * Cell / 2) / Cell);
        return (column, row);
    }

    public void Dispose()
    {
        _bitmap?.Dispose();
        _bitmap = null;
    }
}
