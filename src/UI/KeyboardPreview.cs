using Avalonia.Media;
using GHelper.Linux.Peripherals.Keyboard;
using GHelper.Linux.UI.Controls;
using GHelper.Linux.USB;

namespace GHelper.Linux.UI;

/// <summary>
/// Animates the lighting effects of an external keyboard on the key grid, so the
/// window shows what the keyboard does. Each step returns one color per LED.
/// </summary>
public sealed class KeyboardPreview
{
    private readonly Random _random = new();
    private float _phase;
    private float[] _glow = [];
    private Color[] _glowColor = [];
    private float _rippleX, _rippleY, _rippleR;

    /// <summary>Starts again for a grid of <paramref name="leds"/> LEDs.</summary>
    public void Reset(int leds)
    {
        _phase = 0;
        _glow = new float[leds];
        _glowColor = new Color[leds];
        _rippleR = 0;
    }

    /// <summary>The colors of the next frame of <paramref name="mode"/>.</summary>
    public Color[] Step(KeyboardLightingMode mode, AuraSpeed speed, Color color1, Color color2, Color background, KeyGrid grid)
    {
        _phase = (_phase + StepSize(speed) + 1f) % 1f;
        var color2Shown = color2 != Colors.Black ? color2 : color1;

        if (mode is KeyboardLightingMode.Reactive or KeyboardLightingMode.StarryNight or KeyboardLightingMode.Current or KeyboardLightingMode.RainDrop)
        {
            for (int i = 0; i < _glow.Length; i++)
                _glow[i] = Math.Max(0, _glow[i] - 0.09f);
            int sparks = mode == KeyboardLightingMode.StarryNight ? 3 : 1;
            for (int i = 0; i < sparks && _glow.Length > 0; i++)
            {
                if (_random.NextDouble() < 0.7)
                {
                    int led = _random.Next(_glow.Length);
                    _glow[led] = 1f;
                    _glowColor[led] = _random.Next(2) == 0 ? color1 : color2Shown;
                }
            }
        }

        if (mode == KeyboardLightingMode.Ripple)
        {
            _rippleR += 0.06f;
            if (_rippleR > 1.3f)
            {
                _rippleR = 0;
                _rippleX = (float)_random.NextDouble();
                _rippleY = (float)_random.NextDouble();
            }
        }

        var colors = new Color[_glow.Length];
        double width = Math.Max(1, grid.Keys.Max(k => k.Bounds.Right));
        double height = Math.Max(1, grid.Keys.Max(k => k.Bounds.Bottom));
        foreach (var key in grid.Keys)
        {
            float x = (float)(key.Bounds.Center.X / width);
            float y = (float)(key.Bounds.Center.Y / height);
            for (int led = key.FirstLed; led < key.FirstLed + key.LedCount && led < colors.Length; led++)
            {
                colors[led] = mode switch
                {
                    KeyboardLightingMode.Breathing => Lerp(color2, color1, Triangle(_phase)),
                    KeyboardLightingMode.ColorCycle => Hue(_phase),
                    KeyboardLightingMode.Wave => Hue(_phase + x),
                    KeyboardLightingMode.Quicksand => Hue(y - _phase),
                    KeyboardLightingMode.Ripple => Ripple(color1, x, y),
                    KeyboardLightingMode.Reactive or KeyboardLightingMode.StarryNight or KeyboardLightingMode.Current or KeyboardLightingMode.RainDrop
                        => Lerp(background, _glowColor[led], _glow[led]),
                    _ => color1,
                };
            }
        }
        return colors;
    }

    private static float StepSize(AuraSpeed speed) => speed switch
    {
        AuraSpeed.Slow => 0.02f,
        AuraSpeed.Fast => 0.09f,
        _ => 0.045f,
    };

    private static float Triangle(float t) => t < 0.5f ? t * 2 : 2 - t * 2;

    private static Color Lerp(Color a, Color b, float t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static Color Dim(Color c, float f) => Color.FromRgb((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));

    private static Color Hue(float hue)
    {
        float h = (hue % 1f + 1f) % 1f * 6f;
        int i = (int)h;
        byte rise = (byte)(255 * (h - i)), fall = (byte)(255 * (1 - (h - i)));
        return i switch
        {
            0 => Color.FromRgb(255, rise, 0),
            1 => Color.FromRgb(fall, 255, 0),
            2 => Color.FromRgb(0, 255, rise),
            3 => Color.FromRgb(0, fall, 255),
            4 => Color.FromRgb(rise, 0, 255),
            _ => Color.FromRgb(255, 0, fall),
        };
    }

    private Color Ripple(Color color, float x, float y)
    {
        float distance = (float)Math.Sqrt((x - _rippleX) * (x - _rippleX) + (y - _rippleY) * (y - _rippleY));
        float band = Math.Abs(distance - _rippleR);
        return Dim(color, band < 0.12f ? 0.15f + 0.85f * (1 - band / 0.12f) : 0.15f);
    }
}
