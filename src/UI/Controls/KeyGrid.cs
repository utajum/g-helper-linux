using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using GHelper.Linux.Peripherals.Keyboard;

namespace GHelper.Linux.UI.Controls;

/// <summary>
/// Draws a keyboard layout as keys with a colored border. A click selects a key
/// and, when <see cref="Paintable"/> is set, paints it with <see cref="PaintColor"/>.
/// Keys next to each other with the same legend are one key over several LEDs;
/// lightbar parts stay apart.
/// </summary>
public sealed class KeyGrid : Control
{
    /// <summary>The paint palette of the keyboard windows.</summary>
    private static readonly Color[] Palette =
    [
        Color.FromRgb(0, 0, 0), Color.FromRgb(255, 255, 255), Color.FromRgb(255, 0, 0), Color.FromRgb(255, 128, 0),
        Color.FromRgb(255, 255, 0), Color.FromRgb(128, 255, 0), Color.FromRgb(0, 255, 0), Color.FromRgb(0, 255, 255),
        Color.FromRgb(0, 128, 255), Color.FromRgb(0, 0, 255), Color.FromRgb(128, 0, 255), Color.FromRgb(255, 0, 255),
        Color.FromRgb(255, 0, 128), Color.FromRgb(128, 128, 128),
    ];

    /// <summary>One drawn key: its place in units, legend, and the LEDs it covers.</summary>
    public sealed record Key(Rect Bounds, string Name, string Legend, int FirstLed, int LedCount);

    private const double Unit = 28;
    private const double KeyGap = 2;

    private readonly List<Key> _keys = new();
    private Size _size;

    /// <summary>Colors that painting changes, indexed by <see cref="Targets"/>.</summary>
    public Color[] Colors { get; set; } = [];

    /// <summary>For each LED of the grid, its index in <see cref="Colors"/>; null keeps the LED order.</summary>
    public int[]? Targets { get; set; }

    /// <summary>Colors to show instead of <see cref="Colors"/>, for the effect preview; null shows the painted colors.</summary>
    public Color[]? Display { get; set; }

    public Color PaintColor { get; set; } = Avalonia.Media.Colors.Red;

    public bool Paintable { get; set; }

    /// <summary>First LED of the selected key, or -1.</summary>
    public int SelectedLed { get; set; } = -1;

    /// <summary>LEDs of keys that have a binding; their legend is underlined.</summary>
    public HashSet<int> Bound { get; } = new();

    public IReadOnlyList<Key> Keys => _keys;

    /// <summary>Fires when a key is clicked, before it is painted.</summary>
    public event Action<Key>? KeyClick;

    /// <summary>Fires after a click or a fill changed <see cref="Colors"/>.</summary>
    public event Action? Painted;

    /// <summary>Lays out the rows; legends follow the factory layout id of the keyboard.</summary>
    public void Build(IReadOnlyList<KeyDef[]> rows, int multiLayout)
    {
        _keys.Clear();
        int led = 0;
        double width = 0, y = 0;

        foreach (var row in rows)
        {
            double x = 0;
            foreach (var def in row)
            {
                x += def.Gap;
                string legend = AuraKeyboardLayouts.Legend(def.Name, multiLayout);
                var prev = _keys.Count > 0 ? _keys[^1] : null;

                // Split keys (space, right shift) are one key over several LEDs; lightbar parts stay apart.
                if (prev is not null && def.Gap == 0 && prev.Legend != "" && def.Name != "Lightbar" && prev.Legend == legend
                    && prev.Bounds.Y == y + def.Top && prev.FirstLed + prev.LedCount == led)
                {
                    _keys[^1] = prev with { Bounds = prev.Bounds.WithWidth(x + def.Width - prev.Bounds.X), LedCount = prev.LedCount + 1 };
                }
                else
                {
                    _keys.Add(new Key(new Rect(x, y + def.Top, def.Width, def.Height), def.Name, legend, led, 1));
                }

                x += def.Width;
                led++;
            }
            width = Math.Max(width, x);
            y += Math.Min(1, row.Max(def => def.Top + def.Height));
        }

        _size = new Size(width * Unit, y * Unit);
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>Paints every LED with <see cref="PaintColor"/>.</summary>
    public void Fill()
    {
        if (!Paintable)
            return;
        Array.Fill(Colors, PaintColor);
        InvalidateVisual();
        Painted?.Invoke();
    }

    /// <summary>Adds the palette swatches to <paramref name="panel"/>; a click picks the color.</summary>
    public static void AddPalette(Panel panel, Action<Color> pick)
    {
        foreach (var color in Palette)
        {
            var swatch = new Button
            {
                Name = "keyboardSwatch",
                Width = 20,
                Height = 20,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(color),
                BorderBrush = Brushes.Gray,
                BorderThickness = new Thickness(1),
            };
            swatch.Click += (_, _) => pick(color);
            panel.Children.Add(swatch);
        }
    }

    /// <summary>Shows a color as the bottom border of a color button.</summary>
    public static void ShowSwatch(Button button, Color color)
    {
        button.BorderBrush = new SolidColorBrush(color);
        button.BorderThickness = new Thickness(0, 0, 0, 3);
    }

    private int Target(int led) => Targets is { } targets ? (led < targets.Length ? targets[led] : int.MaxValue) : led;

    /// <summary>The key at a point of the control, or null.</summary>
    public Key? KeyAt(Point point) =>
        _keys.FirstOrDefault(k => Scaled(k.Bounds).Contains(point));

    protected override Size MeasureOverride(Size availableSize) => _size;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (KeyAt(e.GetPosition(this)) is { } key)
            Click(key);
    }

    /// <summary>Selects a key and, when <see cref="Paintable"/> is set, paints it.</summary>
    public void Click(Key key)
    {
        SelectedLed = key.FirstLed;
        KeyClick?.Invoke(key);

        bool changed = false;
        if (Paintable)
        {
            for (int led = key.FirstLed; led < key.FirstLed + key.LedCount; led++)
            {
                int target = Target(led);
                if (target < Colors.Length && Colors[target] != PaintColor)
                {
                    Colors[target] = PaintColor;
                    changed = true;
                }
            }
        }

        InvalidateVisual();
        if (changed)
            Painted?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        var face = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2A));
        var text = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD));
        foreach (var key in _keys)
        {
            var rect = Scaled(key.Bounds);
            int index = Display is null ? Target(key.FirstLed) : key.FirstLed;
            var colors = Display ?? Colors;
            var color = index < colors.Length ? colors[index] : Avalonia.Media.Colors.Gray;
            bool selected = key.FirstLed == SelectedLed;
            var pen = new Pen(new SolidColorBrush(color), selected ? 4 : 2);
            context.DrawRectangle(face, pen, rect.Deflate(selected ? 2 : 1), 4, 4);

            if (key.Legend.Length == 0 || key.Legend == "Lightbar")
                continue;

            var label = Legend(AuraKeyboardLayouts.ShortLabel(key.Legend), rect, text);
            if (Bound.Contains(key.FirstLed))
                label.SetTextDecorations(TextDecorations.Underline);
            context.DrawText(label, new Point(rect.X + (rect.Width - label.Width) / 2, rect.Y + (rect.Height - label.Height) / 2));
        }
    }

    // The legend shrinks until it fits the key.
    private static FormattedText Legend(string legend, Rect rect, IBrush brush)
    {
        double size = Math.Min(10, rect.Height * 0.6);
        while (true)
        {
            var label = new FormattedText(legend, System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, Typeface.Default, size, brush);
            if (label.Width <= rect.Width - 4 || size <= 6)
                return label;
            size -= 0.5;
        }
    }

    private static Rect Scaled(Rect units) =>
        new Rect(units.X * Unit, units.Y * Unit, units.Width * Unit - KeyGap, units.Height * Unit - KeyGap);
}
