using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using GHelper.Linux.Helpers;
using GHelper.Linux.I18n;
using GHelper.Linux.Peripherals.Keyboard;
using GHelper.Linux.Peripherals.Keyboard.Models;
using GHelper.Linux.Peripherals.Mouse;
using GHelper.Linux.UI.Controls;
using GHelper.Linux.USB;
using DColor = System.Drawing.Color;

namespace GHelper.Linux.UI.Views;

/// <summary>
/// Settings of one ASUS external keyboard: lighting, per-key colors, key
/// bindings, profiles, the OLED screen of the Azoth, and power settings.
/// Changes go to the keyboard at once and are saved on the keyboard.
/// </summary>
public partial class KeyboardWindow : Window
{
    private static readonly PowerOffSetting[] PowerOffValues =
    [
        PowerOffSetting.Minutes1, PowerOffSetting.Minutes2, PowerOffSetting.Minutes3,
        PowerOffSetting.Minutes5, PowerOffSetting.Minutes10, PowerOffSetting.Never,
    ];

    private static readonly Color[] Palette =
    [
        Color.FromRgb(0, 0, 0), Color.FromRgb(255, 255, 255), Color.FromRgb(255, 0, 0), Color.FromRgb(255, 128, 0),
        Color.FromRgb(255, 255, 0), Color.FromRgb(128, 255, 0), Color.FromRgb(0, 255, 0), Color.FromRgb(0, 255, 255),
        Color.FromRgb(0, 128, 255), Color.FromRgb(0, 0, 255), Color.FromRgb(128, 0, 255), Color.FromRgb(255, 0, 255),
        Color.FromRgb(255, 0, 128), Color.FromRgb(128, 128, 128),
    ];

    private readonly AsusKeyboard _kb;
    private readonly KeyboardLightingMode[] _modes;
    private readonly Dictionary<int, ushort> _keyCodes = new();
    private bool _loading = true;
    private bool _changed;
    private DColor _color1, _color2, _color3;
    private ushort _selectedCode;

    // Applies brightness, low battery and OLED brightness after the slider stops.
    private readonly DispatcherTimer _brightnessTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _lowBatteryTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _oledTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    private readonly KeyboardPreview _preview = new();

    // Keyboard commands run one after another, in the order the user made them.
    private Task _commands = Task.CompletedTask;

    /// <summary>One target of the binding list: a key, a media key, a mouse button or a shortcut.</summary>
    private sealed record BindingItem(ushort Code, string Name, ushort[]? Keys);
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    /// <summary>Opens the first connected keyboard; the XAML loader needs this constructor.</summary>
    public KeyboardWindow()
        : this(KeyboardList.Snapshot().FirstOrDefault() ?? throw new InvalidOperationException("No ASUS keyboard is connected."))
    {
    }

    public KeyboardWindow(AsusKeyboard kb)
    {
        InitializeComponent();
        _kb = kb;
        _modes = kb.SupportedLightingModes();

        Title = kb.GetDisplayName();
        labelDevice.Text = kb.GetDisplayName();
        rowBattery.IsVisible = kb.HasBattery();
        rowProfile.IsVisible = kb.HasProfiles();
        panelLighting.IsVisible = kb.HasRGB();
        panelKeys.IsVisible = kb.HasPerKeyRGB();
        rowBinding.IsVisible = kb.HasPerKeyRGB() && kb.HasKeyBindings();
        panelOled.IsVisible = kb is Azoth;
        panelEnergy.IsVisible = kb.HasAutoPowerOff() || kb.HasLowBatteryWarning();
        rowPowerOff.IsVisible = kb.HasAutoPowerOff();
        rowLowBattery.IsVisible = kb.HasLowBatteryWarning();

        foreach (var mode in _modes)
            comboKeyboardMode.Items.Add(ModeName(mode));
        foreach (var speed in new[] { "speed_slow", "speed_normal", "speed_fast" })
            comboKeyboardSpeed.Items.Add(Labels.Get(speed));
        sliderKeyboardBrightness.Maximum = kb.MaxBrightness();
        sliderKeyboardLowBattery.Maximum = kb.LowBatteryWarningMax();
        sliderKeyboardLowBattery.TickFrequency = kb.LowBatteryWarningStep();
        foreach (var value in PowerOffValues)
            comboKeyboardPowerOff.Items.Add(value == PowerOffSetting.Never
                ? Labels.Get("mouse_never")
                : string.Format(Labels.Get("mouse_minutes_fmt"), MinutesOf(value)));

        if (kb is Azoth azoth)
        {
            comboKeyboardOled.Items.Add(Labels.Get("mouse_off"));
            for (int i = 1; i <= azoth.OledAnimationCount(); i++)
                comboKeyboardOled.Items.Add(string.Format(Labels.Get("kbd_oled_animation_fmt"), i));
            comboKeyboardOled.Items.Add(Labels.Get("kbd_oled_clock"));
        }

        if (kb.HasPerKeyRGB())
            BuildKeys();

        _brightnessTimer.Tick += (_, _) => { _brightnessTimer.Stop(); ApplyBrightness(); };
        _lowBatteryTimer.Tick += (_, _) => { _lowBatteryTimer.Stop(); ApplyEnergy(); };
        _oledTimer.Tick += (_, _) => { _oledTimer.Stop(); ApplyOledBrightness(); };
        sliderKeyboardOledBrightness.ValueChanged += (_, _) =>
        {
            labelOledBrightnessValue.Text = (int)sliderKeyboardOledBrightness.Value + "%";
            if (_loading)
                return;
            _oledTimer.Stop();
            _oledTimer.Start();
        };
        _previewTimer.Tick += (_, _) => ShowPreview();

        kb.BatteryUpdated += Keyboard_BatteryUpdated;
        KeyboardList.Changed += KeyboardList_Changed;
        kb.ProfileChanged += Keyboard_ProfileChanged;
        kb.StartEventListener();

        Opened += (_, _) => Run(k =>
        {
            int oled = -1;
            try
            {
                k.ReadProfile();
                oled = k is Azoth a ? a.ReadOledShow() : -1;
            }
            finally
            {
                Dispatcher.UIThread.Post(() =>
                {
                    LoadSettings(oled);
                    _loading = false;
                });
            }
        });
        Closed += (_, _) => OnClosed();
    }

    private static int MinutesOf(PowerOffSetting value) => value switch
    {
        PowerOffSetting.Minutes1 => 1,
        PowerOffSetting.Minutes2 => 2,
        PowerOffSetting.Minutes3 => 3,
        PowerOffSetting.Minutes5 => 5,
        _ => 10,
    };

    private static string ModeName(KeyboardLightingMode mode) => mode switch
    {
        KeyboardLightingMode.Static => Labels.Get("aura_static"),
        KeyboardLightingMode.Breathing => Labels.Get("aura_breathe"),
        KeyboardLightingMode.ColorCycle => Labels.Get("aura_color_cycle"),
        KeyboardLightingMode.Reactive => Labels.Get("mouse_lightmode_react"),
        KeyboardLightingMode.Wave => Labels.Get("mouse_effect_wave"),
        KeyboardLightingMode.Ripple => Labels.Get("aura_ripple"),
        KeyboardLightingMode.StarryNight => Labels.Get("kbd_mode_starry_night"),
        KeyboardLightingMode.Quicksand => Labels.Get("kbd_mode_quicksand"),
        KeyboardLightingMode.Current => Labels.Get("kbd_mode_current"),
        KeyboardLightingMode.RainDrop => Labels.Get("kbd_mode_rain_drop"),
        _ => Labels.Get("kbd_mode_custom"),
    };

    // Layout

    private void BuildKeys()
    {
        keyGrid.Build(_kb.KeyLayout(), _kb.MultiLayout);

        foreach (var key in keyGrid.Keys)
        {
            ushort code = AuraKeyboardLayouts.Code(key.Name);
            if (code != 0)
                _keyCodes[key.FirstLed] = code;
        }

        foreach (var color in Palette)
        {
            var swatch = new Button
            {
                Name = "keyboardSwatch",
                Width = 20,
                Height = 20,
                Padding = new Avalonia.Thickness(0),
                Background = new SolidColorBrush(color),
                BorderBrush = Brushes.Gray,
                BorderThickness = new Avalonia.Thickness(1),
            };
            swatch.Click += (_, _) => SetPaintColor(color);
            panelPalette.Children.Add(swatch);
        }

        keyGrid.KeyClick += SelectKey;
        keyGrid.Painted += () =>
        {
            _changed = true;
            var colors = keyGrid.Colors.Select(ToDrawing).ToArray();
            Run(k => k.SetLedColors(colors));
        };

        if (_kb.HasKeyBindings())
            FillBindings();
    }

    private void FillBindings()
    {
        var region = AuraKeyboardLayouts.RegionalLegends.GetValueOrDefault(_kb.MultiLayout);
        AddGroup(Labels.Get("kbd_keyboard"), AuraKeyboardLayouts.Keys.Select(k => new BindingItem(k.Value, region?.GetValueOrDefault(k.Key) ?? k.Key, null)));
        AddGroup(Labels.Get("kbd_bind_multimedia"), AuraKeyboardLayouts.MultimediaTargets.Select(k => new BindingItem(k.Value, k.Key, null)));
        AddGroup(Labels.Get("kbd_bind_mouse"), AuraKeyboardLayouts.MouseTargets.Select(k => new BindingItem(k.Value, k.Key, null)));
        AddGroup(Labels.Get("kbd_bind_shortcuts"), KeyboardShortcuts.All.Select(s => new BindingItem(s.Code, s.Name, s.Keys)));
    }

    private void AddGroup(string header, IEnumerable<BindingItem> items)
    {
        comboKeyboardBinding.Items.Add(new ComboBoxItem { Content = header, IsEnabled = false, FontWeight = FontWeight.Bold });
        foreach (var item in items)
            comboKeyboardBinding.Items.Add(new ComboBoxItem { Content = "   " + item.Name, Tag = item });
    }

    // Settings

    private void LoadSettings(int oledShow)
    {
        _loading = true;

        if (_kb.HasProfiles())
        {
            comboKeyboardProfile.Items.Clear();
            comboKeyboardProfile.Items.Add(Labels.Get("kbd_profile_default"));
            for (int i = 1; i < _kb.ProfileCount(); i++)
                comboKeyboardProfile.Items.Add(string.Format(Labels.Get("mouse_profile_fmt"), i));
            comboKeyboardProfile.SelectedIndex = Math.Clamp(_kb.Profile, 0, comboKeyboardProfile.ItemCount - 1);
        }

        checkKeyboardSyncAura.IsChecked = KeyboardList.AuraSync;
        var lighting = _kb.StoredLighting;
        int mode = Array.IndexOf(_modes, lighting.Mode);
        comboKeyboardMode.SelectedIndex = mode >= 0 ? mode : 0;
        comboKeyboardSpeed.SelectedIndex = Math.Clamp((int)lighting.Speed, 0, comboKeyboardSpeed.ItemCount - 1);
        sliderKeyboardBrightness.Value = Math.Clamp(lighting.Brightness, 0, _kb.MaxBrightness());
        labelBrightnessValue.Text = (int)sliderKeyboardBrightness.Value + "%";
        _color1 = lighting.Color;
        _color2 = lighting.Color2;
        _color3 = lighting.Color3;

        if (_kb.HasPerKeyRGB())
        {
            keyGrid.Colors = _kb.StoredKeyColors().Select(ToAvalonia).ToArray();
            keyGrid.PaintColor = ToAvalonia(lighting.Color);
            ShowPaintColor();
            RefreshBound();
        }

        LoadEnergy();
        LoadOled(oledShow);
        VisualizeBattery();
        VisualizeControls();
        _loading = false;
    }

    private void LoadEnergy()
    {
        comboKeyboardPowerOff.SelectedIndex = Math.Max(0, Array.IndexOf(PowerOffValues, _kb.PowerOffSetting));
        sliderKeyboardLowBattery.Value = Math.Clamp(_kb.LowBatteryWarning, 0, _kb.LowBatteryWarningMax());
        labelLowBatteryValue.Text = LowBatteryText(_kb.LowBatteryWarning);
    }

    // The combo index is the OLED show value; -1 keeps the combo (the OLED is not per profile).
    private void LoadOled(int show)
    {
        if (_kb is not Azoth azoth)
            return;
        sliderKeyboardOledBrightness.Value = azoth.OledBrightness < 0 ? 100 : azoth.OledBrightness;
        if (show >= 0)
            comboKeyboardOled.SelectedIndex = show;
    }

    private static string LowBatteryText(int percent) => percent == 0 ? Labels.Get("mouse_never") : percent + "%";

    private KeyboardLightingMode SelectedMode()
    {
        int index = comboKeyboardMode.SelectedIndex;
        return index >= 0 && index < _modes.Length ? _modes[index] : KeyboardLightingMode.Static;
    }

    private void VisualizeControls()
    {
        bool manual = checkKeyboardSyncAura.IsChecked != true;
        var mode = SelectedMode();

        comboKeyboardMode.IsEnabled = manual;
        comboKeyboardSpeed.IsEnabled = manual;
        buttonKeyboardColor.IsVisible = _kb.SupportsColorSetting(mode);
        buttonKeyboardColor2.IsVisible = _kb.SupportsColor2Setting(mode);
        buttonKeyboardColor3.IsVisible = _kb.SupportsColor3Setting(mode);
        rowColors.IsVisible = buttonKeyboardColor.IsVisible || buttonKeyboardColor2.IsVisible || buttonKeyboardColor3.IsVisible;
        rowColors.IsEnabled = manual;
        rowSpeed.IsVisible = _kb.SupportsAnimationSpeed(mode);
        SetSwatch(buttonKeyboardColor, _color1);
        SetSwatch(buttonKeyboardColor2, _color2);
        SetSwatch(buttonKeyboardColor3, _color3);

        bool paint = manual && mode == KeyboardLightingMode.Direct;
        keyGrid.Paintable = paint;
        rowPaint.IsVisible = paint;

        _preview.Reset(keyGrid.Keys.Count > 0 ? keyGrid.Keys.Max(k => k.FirstLed + k.LedCount) : 0);
        if (_kb.HasPerKeyRGB() && manual && mode is not KeyboardLightingMode.Static and not KeyboardLightingMode.Direct)
            _previewTimer.Start();
        else
            _previewTimer.Stop();
        ShowPreview();
    }

    // The key grid shows the colors of the current mode; animated modes move.
    private void ShowPreview()
    {
        var mode = SelectedMode();
        if (mode == KeyboardLightingMode.Direct)
            keyGrid.Display = null;
        else if (_previewTimer.IsEnabled)
            keyGrid.Display = _preview.Step(mode, (AuraSpeed)Math.Max(0, comboKeyboardSpeed.SelectedIndex),
                ToAvalonia(_color1), ToAvalonia(_color2), _kb.SupportsColor3Setting(mode) ? ToAvalonia(_color3) : Colors.Black, keyGrid);
        else
            keyGrid.Display = Enumerable.Repeat(_kb.SupportsColorSetting(mode) ? ToAvalonia(_color1) : Colors.Gray,
                keyGrid.Colors.Length).ToArray();
        keyGrid.InvalidateVisual();
    }

    private static void SetSwatch(Button button, DColor color)
    {
        button.BorderBrush = new SolidColorBrush(ToAvalonia(color));
        button.BorderThickness = new Avalonia.Thickness(0, 0, 0, 3);
    }

    private void StoreSettings()
    {
        _kb.StoredLighting = new KeyboardLighting(SelectedMode(), _color1, _color2, _color3,
            (AuraSpeed)Math.Max(0, comboKeyboardSpeed.SelectedIndex), (int)sliderKeyboardBrightness.Value);
        if (keyGrid.Colors.Length > 0)
            _kb.StoreKeyColors(keyGrid.Colors.Select(ToDrawing).ToArray());
        _changed = true;
    }

    private void ApplySettings()
    {
        if (_loading || checkKeyboardSyncAura.IsChecked == true)
            return;
        VisualizeControls();
        StoreSettings();
        Run(k =>
        {
            k.ApplyStoredLighting();
            k.SaveLighting();
        });
    }

    private void ApplyBrightness()
    {
        StoreSettings();
        if (checkKeyboardSyncAura.IsChecked == true)
            Run(k => k.SyncFromLaptopAura());
        else
            Run(k =>
            {
                k.ApplyStoredLighting();
                k.SaveLighting();
            });
    }

    private void ApplyEnergy()
    {
        int lowBattery = (int)sliderKeyboardLowBattery.Value;
        var powerOff = comboKeyboardPowerOff.SelectedIndex >= 0 ? PowerOffValues[comboKeyboardPowerOff.SelectedIndex] : _kb.PowerOffSetting;
        Run(k => k.SetEnergySettings(lowBattery, powerOff));
    }

    private void ApplyOledBrightness()
    {
        int brightness = (int)sliderKeyboardOledBrightness.Value;
        Run(k => (k as Azoth)?.SetOledBrightness(brightness));
    }

    /// <summary>Queues a keyboard command off the UI thread, after the earlier ones; HID errors are logged.</summary>
    private void Run(Action<AsusKeyboard> command)
    {
        _commands = _commands.ContinueWith(_ =>
        {
            try
            { command(_kb); }
            catch (Exception ex) { Logger.WriteLine(_kb.GetDisplayName() + ": " + ex.Message); }
        }, TaskScheduler.Default);
    }

    // Handlers

    private void ComboProfile_Changed(object? sender, SelectionChangedEventArgs e)
    {
        int profile = comboKeyboardProfile.SelectedIndex;
        if (_loading || profile < 0 || profile == _kb.Profile)
            return;

        // Save pending edits while the old profile is still active on the keyboard.
        if (_changed)
        {
            if (keyGrid.Colors.Length > 0)
                _kb.StoreKeyColors(keyGrid.Colors.Select(ToDrawing).ToArray());
            _changed = false;
        }

        bool wasDirect = _kb.HasTransientLighting;
        Run(k =>
        {
            try
            {
                k.SaveLighting();
                k.SetProfile(profile);
                if (wasDirect || k.HasTransientLighting)
                    k.ApplyStoredLighting();
                k.ReadBattery();
            }
            finally { Dispatcher.UIThread.Post(() => LoadSettings(-1)); }
        });
    }

    private void ComboMode_Changed(object? sender, SelectionChangedEventArgs e) => ApplySettings();

    private void ComboSpeed_Changed(object? sender, SelectionChangedEventArgs e) => ApplySettings();

    private void SliderBrightness_Changed(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        labelBrightnessValue.Text = (int)sliderKeyboardBrightness.Value + "%";
        if (_loading)
            return;
        _brightnessTimer.Stop();
        _brightnessTimer.Start();
    }

    private void ButtonColor_Click(object? sender, RoutedEventArgs e)
    {
        var color = sender == buttonKeyboardColor2 ? _color2 : sender == buttonKeyboardColor3 ? _color3 : _color1;
        ColorPicker.Show(this, color.R, color.G, color.B, (r, g, b) =>
        {
            var picked = DColor.FromArgb(r, g, b);
            if (sender == buttonKeyboardColor2)
                _color2 = picked;
            else if (sender == buttonKeyboardColor3)
                _color3 = picked;
            else
                _color1 = picked;
            ApplySettings();
        });
    }

    private void CheckSyncAura_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        KeyboardList.AuraSync = checkKeyboardSyncAura.IsChecked == true;
        VisualizeControls();
        if (KeyboardList.AuraSync)
            KeyboardList.SyncWithAura();
        else
            ApplySettings();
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

    private void ShowPaintColor() => SetSwatch(buttonKeyboardPaint, ToDrawing(keyGrid.PaintColor));

    private void ButtonFill_Click(object? sender, RoutedEventArgs e) => keyGrid.Fill();

    private void SelectKey(KeyGrid.Key key)
    {
        bool known = _keyCodes.TryGetValue(key.FirstLed, out ushort code);
        _selectedCode = known ? code : (ushort)0;
        labelBinding.Text = string.Format(Labels.Get("kbd_key_bindings_fmt"), key.Legend);
        comboKeyboardBinding.IsEnabled = known && _kb.HasKeyBindings();

        bool loading = _loading;
        _loading = true;
        comboKeyboardBinding.SelectedIndex = -1;
        if (known)
        {
            ushort current = _kb.GetKeyBinding(code);
            if (current == 0)
                current = code;
            for (int i = 0; i < comboKeyboardBinding.ItemCount; i++)
            {
                if (comboKeyboardBinding.Items[i] is ComboBoxItem { Tag: BindingItem item } && item.Code == current)
                {
                    comboKeyboardBinding.SelectedIndex = i;
                    break;
                }
            }
        }
        _loading = loading;
    }

    private void ComboBinding_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || _selectedCode == 0)
            return;
        if (comboKeyboardBinding.SelectedItem is not ComboBoxItem { Tag: BindingItem item })
            return;

        ushort source = _selectedCode;
        _changed = true;
        Run(k =>
        {
            try
            {
                if (item.Keys is null)
                    k.SetKeyBinding(source, item.Code);
                else
                    k.SetKeyCombo(source, item.Code, item.Keys);
                k.SaveLighting();
            }
            finally { Dispatcher.UIThread.Post(RefreshBound); }
        });
    }

    private void ButtonResetBindings_Click(object? sender, RoutedEventArgs e)
    {
        _changed = true;
        Run(k =>
        {
            try
            { k.ResetAllBindings(); }
            finally
            {
                Dispatcher.UIThread.Post(() =>
                {
                    RefreshBound();
                    if (keyGrid.Keys.FirstOrDefault(key => key.FirstLed == keyGrid.SelectedLed) is { } selected)
                        SelectKey(selected);
                });
            }
        });
    }

    private void RefreshBound()
    {
        keyGrid.Bound.Clear();
        foreach (var (led, code) in _keyCodes)
            if (_kb.GetKeyBinding(code) != 0)
                keyGrid.Bound.Add(led);
        keyGrid.InvalidateVisual();
    }

    private void ComboPowerOff_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_loading)
            ApplyEnergy();
    }

    private void SliderLowBattery_Changed(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        labelLowBatteryValue.Text = LowBatteryText((int)sliderKeyboardLowBattery.Value);
        if (_loading)
            return;
        _lowBatteryTimer.Stop();
        _lowBatteryTimer.Start();
    }

    private void ComboOled_Changed(object? sender, SelectionChangedEventArgs e)
    {
        int index = comboKeyboardOled.SelectedIndex;
        if (_loading || index < 0 || _kb is not Azoth azoth)
            return;
        Run(_ => azoth.SetOledShow(index));
    }

    // Keyboard events

    private void VisualizeBattery()
    {
        if (!_kb.HasBattery())
            return;
        labelBattery.Text = !_kb.IsDeviceReady || _kb.Battery < 0 ? "--"
            : _kb.Battery + "%" + (_kb.Charging ? " (" + Labels.Get("mouse_charging") + ")" : "");
    }

    private void Keyboard_BatteryUpdated(object? sender, EventArgs e) => Dispatcher.UIThread.Post(VisualizeBattery);

    // Closes when the keyboard leaves the list: unplugged, or ASUS peripherals turned off.
    private void KeyboardList_Changed()
    {
        if (!KeyboardList.Snapshot().Any(k => ReferenceEquals(k, _kb)))
            Dispatcher.UIThread.Post(Close);
    }

    private void Keyboard_ProfileChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (comboKeyboardProfile.SelectedIndex != _kb.Profile)
            LoadSettings(-1);
    });

    private void OnClosed()
    {
        _previewTimer.Stop();
        _kb.StopEventListener();
        _kb.ProfileChanged -= Keyboard_ProfileChanged;
        _kb.BatteryUpdated -= Keyboard_BatteryUpdated;
        KeyboardList.Changed -= KeyboardList_Changed;

        if (_brightnessTimer.IsEnabled)
        {
            _brightnessTimer.Stop();
            ApplyBrightness();
        }
        if (_lowBatteryTimer.IsEnabled)
        {
            _lowBatteryTimer.Stop();
            ApplyEnergy();
        }
        if (_oledTimer.IsEnabled)
        {
            _oledTimer.Stop();
            ApplyOledBrightness();
        }
        if (!_changed)
            return;

        // Painted colors go to the keyboard at once; the config gets them here.
        if (keyGrid.Colors.Length > 0)
            _kb.StoreKeyColors(keyGrid.Colors.Select(ToDrawing).ToArray());
        Run(k => k.SaveLighting());
    }

    private static Color ToAvalonia(DColor c) => Color.FromRgb(c.R, c.G, c.B);

    private static DColor ToDrawing(Color c) => DColor.FromArgb(c.R, c.G, c.B);
}
