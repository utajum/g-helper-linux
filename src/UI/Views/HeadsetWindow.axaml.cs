using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using GHelper.Linux.Helpers;
using GHelper.Linux.I18n;
using GHelper.Linux.Peripherals.Headset;

namespace GHelper.Linux.UI.Views;

/// <summary>
/// ASUS headset settings: lighting, equalizer, sidetone, noise cancelling and power.
/// Headset writes run in order on one background queue: a lighting change
/// can take 40 USB exchanges, so they stay off the UI thread.
/// </summary>
public partial class HeadsetWindow : Window
{
    private static readonly int[] VoicePrompts = [1, 2, 0];
    private static readonly string[] BandLabels = ["32", "64", "125", "250", "500", "1K", "2K", "4K", "8K", "16K"];

    private readonly AsusHeadset _headset;
    private readonly List<HeadsetLightingMode> _lightingModes = [HeadsetLightingMode.Off];
    private readonly (string Name, byte[] Gains)[] _presets;
    private readonly int[] _sleepTimers;
    private readonly List<Slider> _bands = [];
    private readonly Dictionary<string, DispatcherTimer> _debounce = [];
    private readonly Dictionary<string, Action> _pending = [];
    private Task _queue = Task.CompletedTask;
    private bool _loading = true;

    /// <summary>Opens the first connected headset; the XAML loader needs this constructor.</summary>
    public HeadsetWindow()
        : this(HeadsetList.Snapshot().FirstOrDefault() ?? throw new InvalidOperationException("No ASUS headset is connected."))
    {
    }

    public HeadsetWindow(AsusHeadset headset)
    {
        _headset = headset;
        InitializeComponent();

        Title = headset.GetDisplayName();

        _lightingModes.AddRange(headset.SupportedLightingModes());
        comboHeadsetLightingMode.ItemsSource = _lightingModes.Select(LightingModeName).ToList();

        _presets = headset.EqualizerPresets;
        comboHeadsetEqPreset.ItemsSource = _presets.Select(p => p.Name)
            .Concat(Enumerable.Range(1, AsusHeadset.CustomPresets).Select(i => Labels.Get("mouse_eq_custom") + " " + i))
            .ToList();
        BuildBands(headset.MaxEqualizerGain());

        comboHeadsetMic.ItemsSource = new[] { Labels.Get("headset_mic_boom"), Labels.Get("headset_mic_inline"), Labels.Get("headset_mic_external") };
        comboHeadsetNoise.ItemsSource = new[] { Labels.Get("mouse_low"), Labels.Get("mouse_medium"), Labels.Get("mouse_high") };
        comboHeadsetVoice.ItemsSource = new[] { Labels.Get("headset_prompt_english"), Labels.Get("headset_prompt_chinese"), Labels.Get("headset_prompt_sound") };
        comboHeadsetAnc.ItemsSource = new[] { Labels.Get("off"), Labels.Get("on"), Labels.Get("headset_ambient") };
        comboHeadsetAncLevel.ItemsSource = new[] { Labels.Get("backlight_auto"), Labels.Get("mouse_low"), Labels.Get("mouse_medium"), Labels.Get("mouse_high") };

        _sleepTimers = headset.SleepTimers();
        comboHeadsetPowerOff.ItemsSource = _sleepTimers
            .Select(m => m == 0 ? Labels.Get("mouse_never") : Labels.Format("mouse_minutes_fmt", m)).ToList();

        panelBattery.IsVisible = headset.HasBattery();
        panelLighting.IsVisible = headset.HasRGB();
        sliderHeadsetBrightness.IsVisible = headset.HasBrightness();
        sliderHeadsetSidetone.Maximum = headset.MaxSidetone();
        rowEqualizer.IsVisible = gridBands.IsVisible = headset.HasEqualizer();
        rowSidetone.IsVisible = headset.HasSidetone();
        rowNoise.IsVisible = headset.HasNoiseReduction();
        comboHeadsetNoise.IsVisible = headset.HasNoiseReductionLevel();
        rowMic.IsVisible = headset.HasMicrophoneType();
        rowVoice.IsVisible = headset.HasVoicePrompt();
        panelAudio.IsVisible = headset.HasEqualizer() || headset.HasSidetone() || headset.HasNoiseReduction()
            || headset.HasVoicePrompt() || headset.HasMicrophoneType();
        panelAnc.IsVisible = headset.HasAnc();
        checkHeadsetDirac.IsVisible = headset.HasDirac();
        panelPower.IsVisible = headset.HasPowerSettings();
        rowLowBattery.IsVisible = headset.HasLowBatteryWarning();
        buttonHeadsetReset.IsVisible = headset.HasReset();

        headset.Disconnect += Headset_Gone;
        headset.HeadsetReadyChanged += Headset_ReadyChanged;
        headset.BatteryUpdated += Headset_BatteryUpdated;
        HeadsetList.Changed += Devices_Changed;
        Closed += (_, _) =>
        {
            headset.Disconnect -= Headset_Gone;
            headset.HeadsetReadyChanged -= Headset_ReadyChanged;
            headset.BatteryUpdated -= Headset_BatteryUpdated;
            HeadsetList.Changed -= Devices_Changed;
        };

        Enqueue(h => h.SynchronizeDevice(), refresh: true);
    }

    private static string LightingModeName(HeadsetLightingMode mode) => mode switch
    {
        HeadsetLightingMode.Off => Labels.Get("off"),
        HeadsetLightingMode.Static => Labels.Get("aura_static"),
        HeadsetLightingMode.Breathing => Labels.Get("aura_breathe"),
        HeadsetLightingMode.Strobing => Labels.Get("aura_strobe"),
        HeadsetLightingMode.ColorCycle => Labels.Get("aura_color_cycle"),
        HeadsetLightingMode.Rainbow => Labels.Get("aura_rainbow"),
        HeadsetLightingMode.MqaIndicator => Labels.Get("headset_light_mqa"),
        HeadsetLightingMode.Music => Labels.Get("headset_light_music"),
        _ => mode.ToString(),
    };

    private void BuildBands(int max)
    {
        for (int i = 0; i < BandLabels.Length; i++)
        {
            int band = i;
            var slider = new Slider
            {
                Name = "sliderHeadsetBand",
                Orientation = Orientation.Vertical,
                Minimum = 0,
                Maximum = max,
                TickFrequency = 1,
                IsSnapToTickEnabled = true,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            slider.ValueChanged += (_, _) =>
            {
                if (!_loading)
                    Debounced("band" + band, () => BandChanged(band, (int)slider.Value));
            };
            Grid.SetColumn(slider, i);
            gridBands.Children.Add(slider);
            _bands.Add(slider);

            var label = new TextBlock
            {
                Text = BandLabels[i],
                FontSize = 10,
                Classes = { "label-dim" },
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            Grid.SetColumn(label, i);
            Grid.SetRow(label, 1);
            gridBands.Children.Add(label);
        }
    }

    /// <summary>Runs a headset write after the ones before it; refresh shows the new state.</summary>
    private void Enqueue(Action<AsusHeadset> write, bool refresh = false)
    {
        var headset = _headset;
        _queue = _queue.ContinueWith(_ =>
        {
            try
            {
                write(headset);
            }
            catch (Exception ex)
            {
                Logger.WriteLine(headset.GetDisplayName() + " (GUI): " + ex.Message);
            }
            if (refresh)
                Dispatcher.UIThread.Post(Visualize);
        }, TaskScheduler.Default);
    }

    // Slider moves are written 300 ms after the last one, not on every step.
    private void Debounced(string key, Action action)
    {
        _pending[key] = action;
        if (!_debounce.TryGetValue(key, out var timer))
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            var t = timer;
            t.Tick += (_, _) =>
            {
                t.Stop();
                if (_pending.Remove(key, out var pending))
                    pending();
            };
            _debounce[key] = t;
        }
        timer.Stop();
        timer.Start();
    }

    private void Headset_Gone(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Close);

    // Headset support turned off in Extra drops the headset without a disconnect event.
    private void Devices_Changed()
    {
        if (!HeadsetList.Snapshot().Any(h => ReferenceEquals(h, _headset)))
            Dispatcher.UIThread.Post(Close);
    }

    private void Headset_ReadyChanged(object? sender, EventArgs e)
    {
        if (_headset is { IsDeviceReady: false })
            Dispatcher.UIThread.Post(Close);
    }

    private void Headset_BatteryUpdated(object? sender, EventArgs e) => Dispatcher.UIThread.Post(VisualizeBattery);

    private void Visualize()
    {
        var h = _headset;
        if (!h.IsDeviceReady)
        {
            Logger.WriteLine(h.GetDisplayName() + " (GUI): Headset is not ready. Closing view.");
            Close();
            return;
        }
        _loading = true;
        VisualizeBattery();
        VisualizeLighting();
        VisualizeAudio();
        VisualizeEnergy();
        _loading = false;
    }

    private void VisualizeBattery()
    {
        var h = _headset;
        if (!h.HasBattery())
            return;
        labelBattery.Text = h.BatteryText();
        labelCharging.Text = $"({Labels.Get("mouse_charging")})";
        labelCharging.IsVisible = h.Charging;
    }

    private void VisualizeLighting()
    {
        var h = _headset;
        if (!h.HasRGB())
            return;
        checkHeadsetSyncAura.IsChecked = HeadsetList.AuraSync;
        comboHeadsetLightingMode.SelectedIndex = Math.Max(0, _lightingModes.IndexOf(h.LightingMode));
        sliderHeadsetBrightness.Value = h.Brightness;
        buttonHeadsetColor.Background = new SolidColorBrush(Color.FromRgb(h.LightingColor.R, h.LightingColor.G, h.LightingColor.B));
        rowColor.IsVisible = h.LightingMode is HeadsetLightingMode.Static or HeadsetLightingMode.Breathing or HeadsetLightingMode.Strobing;
    }

    private void VisualizeAudio()
    {
        var h = _headset;
        checkHeadsetEqualizer.IsChecked = h.EqualizerEnabled;
        comboHeadsetEqPreset.SelectedIndex = FindPreset();
        for (int i = 0; i < _bands.Count; i++)
            _bands[i].Value = h.EqualizerGains[i];

        checkHeadsetSidetone.IsChecked = h.SidetoneEnabled;
        sliderHeadsetSidetone.Value = h.Sidetone;
        labelSidetoneValue.Text = h.Sidetone.ToString();

        checkHeadsetNoise.IsChecked = h.NoiseReductionEnabled;
        comboHeadsetNoise.SelectedIndex = h.NoiseReduction;
        comboHeadsetMic.SelectedIndex = h.MicrophoneType;

        comboHeadsetVoice.SelectedIndex = Array.IndexOf(VoicePrompts, h.VoicePrompt);
        comboHeadsetAnc.SelectedIndex = h.AncMode;
        checkHeadsetAdaptiveAnc.IsChecked = h.AdaptiveAnc;
        comboHeadsetAncLevel.SelectedIndex = h.AncLevel;
        rowAncLevel.IsEnabled = h.AncMode == 1;
        checkHeadsetDirac.IsChecked = h.Dirac;
    }

    private void VisualizeEnergy()
    {
        var h = _headset;
        comboHeadsetPowerOff.SelectedIndex = Math.Max(0, Array.IndexOf(_sleepTimers, h.SleepTimer));
        sliderHeadsetLowBattery.Value = Math.Min(h.LowBatteryWarning, sliderHeadsetLowBattery.Maximum);
        labelLowBatteryValue.Text = (int)sliderHeadsetLowBattery.Value + "%";
    }

    private byte[] PresetGains(int index) =>
        index < _presets.Length ? _presets[index].Gains : _headset.GetCustomPreset(index - _presets.Length + 1);

    private int FindPreset()
    {
        for (int i = 0; i < _presets.Length + AsusHeadset.CustomPresets; i++)
            if (PresetGains(i).SequenceEqual(_headset.EqualizerGains))
                return i;
        return -1;
    }

    private void ComboLightingMode_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || comboHeadsetLightingMode.SelectedIndex < 0)
            return;
        var mode = _lightingModes[comboHeadsetLightingMode.SelectedIndex];
        int brightness = (int)sliderHeadsetBrightness.Value;
        Enqueue(h =>
        {
            if (mode != h.LightingMode)
                h.SetLighting(mode, h.HasBrightness() ? brightness : h.Brightness, h.LightingColor);
        }, refresh: true);
    }

    private void SliderBrightness_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading)
            return;
        int brightness = (int)sliderHeadsetBrightness.Value;
        Debounced("brightness", () => Enqueue(h =>
        {
            if (h.LightingMode != HeadsetLightingMode.Off)
                h.SetLighting(h.LightingMode, brightness, h.LightingColor);
        }));
    }

    private void ButtonColor_Click(object? sender, RoutedEventArgs e)
    {
        var h = _headset;
        ColorPicker.Show(this, h.LightingColor.R, h.LightingColor.G, h.LightingColor.B, (r, g, b) =>
        {
            int brightness = (int)sliderHeadsetBrightness.Value;
            buttonHeadsetColor.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
            Enqueue(hs => hs.SetLighting(hs.LightingMode, brightness, System.Drawing.Color.FromArgb(r, g, b)));
        });
    }

    private void CheckSyncAura_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        bool on = checkHeadsetSyncAura.IsChecked == true;
        HeadsetList.AuraSync = on;
        if (on)
            Enqueue(h =>
            {
                // The setting covers every headset.
                foreach (var hs in HeadsetList.Snapshot().Where(x => x != h).Prepend(h))
                    hs.SyncFromLaptopAura();
            }, refresh: true);
    }

    private void CheckEqualizer_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        bool on = checkHeadsetEqualizer.IsChecked == true;
        Enqueue(h => h.SetEqualizer(on));
    }

    private void ComboEqPreset_Changed(object? sender, SelectionChangedEventArgs e)
    {
        int index = comboHeadsetEqPreset.SelectedIndex;
        if (_loading || index < 0)
            return;
        var gains = PresetGains(index);
        Enqueue(h => h.SetEqualizerGains(gains), refresh: true);
    }

    private void BandChanged(int band, int gain)
    {
        int index = comboHeadsetEqPreset.SelectedIndex;
        _loading = true;
        checkHeadsetEqualizer.IsChecked = true;
        _loading = false;
        Enqueue(h =>
        {
            h.SetEqualizerBand(band, gain);
            if (index >= _presets.Length)
                h.SaveCustomPreset(index - _presets.Length + 1, h.EqualizerGains);
        }, refresh: index < _presets.Length);
    }

    private void CheckSidetone_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        bool on = checkHeadsetSidetone.IsChecked == true;
        int level = (int)sliderHeadsetSidetone.Value;
        Enqueue(h => h.SetSidetone(on, level));
    }

    private void SliderSidetone_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {
        labelSidetoneValue.Text = ((int)sliderHeadsetSidetone.Value).ToString();
        if (_loading)
            return;
        Debounced("sidetone", () =>
        {
            bool on = checkHeadsetSidetone.IsChecked == true;
            int level = (int)sliderHeadsetSidetone.Value;
            Enqueue(h => h.SetSidetone(on, level));
        });
    }

    private void CheckNoise_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        bool on = checkHeadsetNoise.IsChecked == true;
        int level = Math.Max(0, comboHeadsetNoise.SelectedIndex);
        Enqueue(h => h.SetNoiseReduction(on, level));
    }

    private void ComboNoise_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || comboHeadsetNoise.SelectedIndex < 0)
            return;
        bool on = checkHeadsetNoise.IsChecked == true;
        int level = comboHeadsetNoise.SelectedIndex;
        Enqueue(h => h.SetNoiseReduction(on, level));
    }

    private void ComboMic_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || comboHeadsetMic.SelectedIndex < 0)
            return;
        int type = comboHeadsetMic.SelectedIndex;
        Enqueue(h => h.SetMicrophoneType(type));
    }

    private void ComboVoice_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || comboHeadsetVoice.SelectedIndex < 0)
            return;
        int prompt = VoicePrompts[comboHeadsetVoice.SelectedIndex];
        Enqueue(h => h.SetVoicePrompt(prompt));
    }

    private void ComboAnc_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || comboHeadsetAnc.SelectedIndex < 0)
            return;
        int mode = comboHeadsetAnc.SelectedIndex;
        rowAncLevel.IsEnabled = mode == 1;
        Enqueue(h => h.SetAnc(mode));
    }

    private void CheckAdaptiveAnc_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        bool adaptive = checkHeadsetAdaptiveAnc.IsChecked == true;
        int level = Math.Max(0, comboHeadsetAncLevel.SelectedIndex);
        Enqueue(h => h.SetAncLevel(adaptive, level));
    }

    private void ComboAncLevel_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || comboHeadsetAncLevel.SelectedIndex < 0)
            return;
        bool adaptive = checkHeadsetAdaptiveAnc.IsChecked == true;
        int level = comboHeadsetAncLevel.SelectedIndex;
        Enqueue(h => h.SetAncLevel(adaptive, level));
    }

    private void CheckDirac_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        bool on = checkHeadsetDirac.IsChecked == true;
        Enqueue(h => h.SetDirac(on));
    }

    private void ComboPowerOff_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || comboHeadsetPowerOff.SelectedIndex < 0)
            return;
        int sleep = _sleepTimers[comboHeadsetPowerOff.SelectedIndex];
        int warning = (int)sliderHeadsetLowBattery.Value;
        Enqueue(h => h.SetEnergySettings(warning, sleep));
    }

    private void SliderLowBattery_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {
        labelLowBatteryValue.Text = (int)sliderHeadsetLowBattery.Value + "%";
        if (_loading)
            return;
        Debounced("lowbattery", () =>
        {
            int warning = (int)sliderHeadsetLowBattery.Value;
            Enqueue(h => h.SetEnergySettings(warning, h.SleepTimer));
        });
    }

    private void ButtonReset_Click(object? sender, RoutedEventArgs e) =>
        Enqueue(h =>
        {
            h.ResetToDefaults();
            h.SynchronizeDevice();
        }, refresh: true);
}
