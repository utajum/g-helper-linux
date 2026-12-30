using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Media;

namespace GHelper.Linux.Helpers;

/// <summary>Color math utilities using Avalonia's <see cref="Color"/>.</summary>
public class ColorUtils
{
    /// <summary>Linear interpolation between two colors. Weight 0 = color1, 1 = color2.</summary>
    public static Color GetWeightedAverage(Color color1, Color color2, float weight)
    {
        int red = (int)Math.Round(color1.R * (1 - weight) + color2.R * weight);
        int green = (int)Math.Round(color1.G * (1 - weight) + color2.G * weight);
        int blue = (int)Math.Round(color1.B * (1 - weight) + color2.B * weight);

        red = Math.Clamp(red, 0, 255);
        green = Math.Clamp(green, 0, 255);
        blue = Math.Clamp(blue, 0, 255);

        return Color.FromRgb((byte)red, (byte)green, (byte)blue);
    }

    /// <summary>Midpoint average of two colors.</summary>
    public static Color GetMidColor(Color color1, Color color2)
    {
        return Color.FromRgb(
            (byte)((color1.R + color2.R) / 2),
            (byte)((color1.G + color2.G) / 2),
            (byte)((color1.B + color2.B) / 2));
    }

    /// <summary>
    /// Parse a strict 6-digit hex color string ("#RRGGBB" or "RRGGBB", case-insensitive,
    /// leading/trailing whitespace ignored).
    /// </summary>
    public static bool TryParseHex(string? text, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        ReadOnlySpan<char> span = text.AsSpan().Trim();
        if (span.Length == 7 && span[0] == '#')
            span = span[1..];
        else if (span.Length != 6)
            return false;

        if (!byte.TryParse(span[..2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte pr) ||
            !byte.TryParse(span[2..4], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte pg) ||
            !byte.TryParse(span[4..6], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte pb))
        {
            return false;
        }

        r = pr;
        g = pg;
        b = pb;
        return true;
    }

    /// <summary>
    /// Parse an initial color string loaded from config. Accepts strict 6-digit hex
    /// ("#RRGGBB" or "RRGGBB") as well as any Avalonia <see cref="Color.TryParse"/>
    /// format (such as "#RGB" shorthand or "#AARRGGBB") for backward compatibility.
    /// </summary>
    public static bool TryParseInitialColor(string? text, out byte r, out byte g, out byte b)
    {
        if (TryParseHex(text, out r, out g, out b))
            return true;

        if (!string.IsNullOrWhiteSpace(text) && Color.TryParse(text.Trim(), out Color parsed))
        {
            r = parsed.R;
            g = parsed.G;
            b = parsed.B;
            return true;
        }

        r = g = b = 0;
        return false;
    }

    /// <summary>
    /// Parse an RGB triple such as "50, 168, 82", "50 168 82", or "rgb(50, 168, 82)".
    /// Comma-separated input must have exactly 3 non-empty components; space-separated
    /// input must have exactly 3 integer components in 0..255.
    /// </summary>
    public static bool TryParseRgb(string? text, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string trimmed = text.Trim();
        if (trimmed.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith(')'))
            trimmed = trimmed[4..^1].Trim();

        string[] parts;
        if (trimmed.Contains(','))
        {
            parts = trimmed.Split(',');
            if (parts.Length != 3)
                return false;
            for (int i = 0; i < 3; i++)
                parts[i] = parts[i].Trim();
        }
        else
        {
            parts = trimmed.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3)
                return false;
        }

        if (!byte.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out byte pr) ||
            !byte.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out byte pg) ||
            !byte.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out byte pb))
        {
            return false;
        }

        r = pr;
        g = pg;
        b = pb;
        return true;
    }

    /// <summary>Format RGB bytes as uppercase "#RRGGBB".</summary>
    public static string FormatHex(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";

    /// <summary>Format RGB bytes as "R, G, B" (Google Color Picker style).</summary>
    public static string FormatRgb(byte r, byte g, byte b) => $"{r}, {g}, {b}";

    /// <summary>
    /// Convert RGB to HSV while keeping <paramref name="hue"/> unchanged for
    /// achromatic colors (white, black, grays where R == G == B).
    /// </summary>
    public static void RgbToHsvPreservingHue(byte r, byte g, byte b, ref double hue, out double saturation, out double value)
    {
        HSV hsv = HSV.ToHSV(Color.FromRgb(r, g, b));
        if (r != g || g != b)
            hue = hsv.Hue;
        saturation = hsv.Saturation;
        value = hsv.Value;
    }

    /// <summary>HSV color model with RGB conversions. H, S, V are all in [0,1].</summary>
    public class HSV
    {
        public double Hue { get; set; }
        public double Saturation { get; set; }
        public double Value { get; set; }

        /// <summary>Convert to RGB.</summary>
        public Color ToRGB()
        {
            double normalizedHue = Hue % 1.0;
            if (normalizedHue < 0)
                normalizedHue += 1.0;

            double hue = normalizedHue * 6.0;
            double saturation = Math.Clamp(Saturation, 0.0, 1.0);
            double value = Math.Clamp(Value, 0.0, 1.0);

            double red, green, blue;

            if (saturation == 0)
            {
                red = green = blue = value;
            }
            else
            {
                int i = (int)Math.Floor(hue);
                double f = hue - i;
                double p = value * (1 - saturation);
                double q = value * (1 - saturation * f);
                double t = value * (1 - saturation * (1 - f));
                int mod = ((i % 6) + 6) % 6;

                (red, green, blue) = mod switch
                {
                    0 => (value, t, p),
                    1 => (q, value, p),
                    2 => (p, value, t),
                    3 => (p, q, value),
                    4 => (t, p, value),
                    _ => (value, p, q),
                };
            }

            return Color.FromRgb(
                (byte)Math.Clamp((int)Math.Round(red * 255.0), 0, 255),
                (byte)Math.Clamp((int)Math.Round(green * 255.0), 0, 255),
                (byte)Math.Clamp((int)Math.Round(blue * 255.0), 0, 255));
        }

        /// <summary>Convert RGB to HSV.</summary>
        public static HSV ToHSV(Color rgb)
        {
            double red = rgb.R / 255.0;
            double green = rgb.G / 255.0;
            double blue = rgb.B / 255.0;
            var min = Math.Min(red, Math.Min(green, blue));
            var max = Math.Max(red, Math.Max(green, blue));
            var delta = max - min;
            double hue;
            double saturation = 0;
            var value = max;

            if (max != 0)
                saturation = delta / max;

            if (delta == 0)
                hue = 0;
            else
            {
                if (red == max)
                    hue = (green - blue) / delta + (green < blue ? 6 : 0);
                else if (green == max)
                    hue = 2 + (blue - red) / delta;
                else
                    hue = 4 + (red - green) / delta;

                hue /= 6;
            }

            return new HSV { Hue = hue, Saturation = saturation, Value = value };
        }

        /// <summary>Increase saturation of a color. No-op for grey (R==G==B).</summary>
        public static Color UpSaturation(Color rgb, float increase = 0.2f)
        {
            if (rgb.R == rgb.G && rgb.G == rgb.B)
                return rgb;
            var hsv = ToHSV(rgb);
            hsv.Saturation = Math.Min(hsv.Saturation + increase, 1.0);
            return hsv.ToRGB();
        }
    }

    /// <summary>Exponentially smoothed color for smooth transitions (e.g. ambient lighting).</summary>
    public class SmoothColor
    {
        public Color RGB
        {
            get { return Interpolate(); }
            set { _target = value; }
        }

        private Color Interpolate()
        {
            _current = ColorInterpolator.InterpolateBetween(_target, _current, _smooth);
            return _current;
        }

        private float _smooth = 0.65f;
        private Color _target = Colors.Black;
        private Color _current = Colors.Black;

        internal static class ColorInterpolator
        {
            delegate byte ComponentSelector(Color color);
            static readonly ComponentSelector _redSelector = color => color.R;
            static readonly ComponentSelector _greenSelector = color => color.G;
            static readonly ComponentSelector _blueSelector = color => color.B;

            public static Color InterpolateBetween(Color endPoint1, Color endPoint2, double lambda)
            {
                if (lambda < 0 || lambda > 1)
                    throw new ArgumentOutOfRangeException(nameof(lambda));

                if (endPoint1 != endPoint2)
                {
                    return Color.FromRgb(
                        InterpolateComponent(endPoint1, endPoint2, lambda, _redSelector),
                        InterpolateComponent(endPoint1, endPoint2, lambda, _greenSelector),
                        InterpolateComponent(endPoint1, endPoint2, lambda, _blueSelector));
                }

                return endPoint1;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            static byte InterpolateComponent(Color end1, Color end2, double lambda, ComponentSelector selector)
            {
                return (byte)(selector(end1) + (selector(end2) - selector(end1)) * lambda);
            }
        }
    }
}
