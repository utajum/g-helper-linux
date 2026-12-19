using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using GHelper.Linux.Helpers;
using GHelper.Linux.I18n;
using GHelper.Linux.Peripherals.Keyboard;
using GHelper.Linux.UI.Controls;
using GHelper.Linux.USB;

namespace GHelper.Linux.UI.Views;

/// <summary>
/// Paints each key of the laptop keyboard for the Custom lighting mode.
/// Colors go to the keyboard at once and are kept in aura_keys.
/// </summary>
public partial class AuraKeysWindow : Window
{
    // Key colors reach the keyboard one after another, in the order they were painted.
    private readonly OrderedQueue _commands = new("Aura keys");

    // Regional legends of the desktop keyboard layout; -1 shows US legends.
    private int _legends = -1;

    public AuraKeysWindow()
    {
        InitializeComponent();

        keyGrid.Paintable = true;
        keyGrid.PaintColor = Color.FromRgb(Aura.ColorR, Aura.ColorG, Aura.ColorB);
        keyGrid.Painted += KeyGrid_Painted;
        KeyGrid.AddPalette(panelPalette, SetPaintColor);
        ShowPaintColor();
        BuildGrid();

        // The desktop layout comes from KDE, GNOME or localectl; reading it can take a second.
        Task.Run(() =>
        {
            int legends = AuraKeyboardLayouts.DesktopLayout(Speech.KeyboardLayout.Desktop.Active());
            if (legends >= 0)
                Dispatcher.UIThread.Post(() =>
                {
                    _legends = legends;
                    BuildGrid();
                });
        });

        // A layout set by hand can be changed here; Auto goes back to the model layout.
        if (Aura.KeyLayoutName is { } layout)
        {
            comboAuraLayout.Items.Add(Labels.Get("backlight_auto"));
            foreach (var name in AuraKeyboardLayouts.LaptopNames)
                comboAuraLayout.Items.Add(name);
            comboAuraLayout.SelectedItem = layout;
            comboAuraLayout.SelectionChanged += ComboLayout_Changed;
            rowLayout.IsVisible = true;
        }
    }

    private void BuildGrid()
    {
        var (rows, targets) = Aura.KeyLayout();
        keyGrid.Targets = targets;
        keyGrid.Build(rows, _legends);
        keyGrid.Colors = Aura.KeyColors();
        keyGrid.InvalidateVisual();
    }

    private void ComboLayout_Changed(object? sender, SelectionChangedEventArgs e)
    {
        Aura.KeyLayoutName = comboAuraLayout.SelectedIndex > 0 ? (string)comboAuraLayout.SelectedItem! : null;
        BuildGrid();
    }

    private void KeyGrid_Painted()
    {
        var colors = keyGrid.Colors.ToArray();
        Aura.StoreKeyColors(colors);
        if (Aura.Mode == AuraMode.Custom)
            _commands.Run(() => Aura.ApplyKeyColors(colors));
    }

    private void ButtonPaint_Click(object? sender, RoutedEventArgs e)
    {
        var color = keyGrid.PaintColor;
        ColorPicker.Show(this, color.R, color.G, color.B, (r, g, b) => SetPaintColor(Color.FromRgb(r, g, b)));
    }

    private void SetPaintColor(Color color)
    {
        keyGrid.PaintColor = color;
        ShowPaintColor();
    }

    private void ShowPaintColor() => KeyGrid.ShowSwatch(buttonAuraPaint, keyGrid.PaintColor);

    private void ButtonFill_Click(object? sender, RoutedEventArgs e) => keyGrid.Fill();
}
