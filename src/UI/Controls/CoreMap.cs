using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using GHelper.Linux.Helpers;
using GHelper.Linux.I18n;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.UI.Controls;

/// <summary>
/// The CPU as the SMU numbers it: one box per CCD with a tile per core slot, also for the slots AMD
/// turned off. A tile shows and changes the Curve Optimizer offset of its core.
/// </summary>
public sealed class CoreMap : StackPanel
{
    private const string CpuPath = "/sys/devices/system/cpu/cpu";

    private readonly Dictionary<int, int> _offsets;
    private readonly Action _changed;
    private readonly List<(string? Temp, string L3, TextBlock Text)> _ccds = [];
    private readonly List<(string[] Threads, TextBlock Text)> _clocks = [];

    /// <param name="cores">From <see cref="RyzenSmu.FindCores"/>.</param>
    /// <param name="offsets">Offset by slot. The map writes changes to it.</param>
    /// <param name="changed">Called after each change.</param>
    public CoreMap(IReadOnlyList<RyzenSmu.CpuCore> cores, Dictionary<int, int> offsets, Action changed)
    {
        _offsets = offsets;
        _changed = changed;
        Spacing = 8;

        var ranks = cores.ToDictionary(c => c.Slot, c => SystemInfoCollector.ReadIntFromFile(CpuFile(c.Cpu, "cpufreq/amd_pstate_prefcore_ranking")));
        bool ranked = ranks.Values.Distinct().Count() > 1;
        foreach (var ccd in cores.GroupBy(c => c.Ccd))
        {
            var info = new TextBlock { Classes = { "label-dim" }, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(info, 1);
            long l3 = SystemInfoCollector.ParseCacheSize(SysfsHelper.ReadAttributeSilent(CpuFile(ccd.First().Cpu, "cache/index3/size")) ?? "");
            _ccds.Add((FindCcdTemp(ccd.Key), l3 > 0 ? $"L3 {SystemInfoCollector.FormatBytes(l3)}" : "", info));

            var tiles = new UniformGrid { Columns = RyzenSmu.SlotsPerCcd / 2 };
            for (int slot = ccd.Key * RyzenSmu.SlotsPerCcd; slot < (ccd.Key + 1) * RyzenSmu.SlotsPerCcd; slot++)
            {
                var core = ccd.Where(c => c.Slot == slot).ToList();
                tiles.Children.Add(core.Count == 0 ? OffTile()
                    : CoreTile(core[0], fastest: ranked && ranks[slot] == ranks.Values.Max()));
            }

            Children.Add(new Border
            {
                Background = Brush.Parse("#1F1F1F"),
                BorderBrush = Brush.Parse("#3A3A3A"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new Grid
                        {
                            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                            Margin = new Thickness(2, 0),
                            Children = { new TextBlock { Text = $"CCD {ccd.Key}", FontWeight = FontWeight.SemiBold }, info },
                        },
                        tiles,
                    },
                },
            });
        }
        RefreshLive();
    }

    /// <summary>Update the clock of each core and the temperature of each CCD.</summary>
    public void RefreshLive()
    {
        foreach (var (threads, text) in _clocks)
        {
            // An idle thread can show the minimum clock while the other one runs at full speed.
            int khz = threads.Max(SystemInfoCollector.ReadIntFromFile);
            text.Text = khz > 0 ? $"{khz / 1e6:0.00} GHz" : "";
        }
        foreach (var (sensor, l3, text) in _ccds)
        {
            int temp = sensor == null ? -1 : SystemInfoCollector.ReadIntFromFile(sensor);
            text.Text = temp > 0 ? $"{l3}   {TempHelper.FormatTemp(temp / 1000.0)}" : l3;
        }
    }

    private static string CpuFile(object cpu, string file) => SysfsHelper.HostPath($"{CpuPath}{cpu}/{file}");

    /// <summary>The clock of each thread of a core. The list is "0,12" or "0-1".</summary>
    private static string[] ClockFiles(int cpu) =>
        (SysfsHelper.ReadAttributeSilent(CpuFile(cpu, "topology/thread_siblings_list")) ?? $"{cpu}").Split(',', '-')
            .Select(thread => CpuFile(thread, "cpufreq/scaling_cur_freq")).ToArray();

    /// <summary>In millidegrees. Null without a sensor. k10temp counts the CCDs from 1.</summary>
    private static string? FindCcdTemp(int ccd)
    {
        if (SysfsHelper.FindHwmonByName("k10temp") is not { } dir)
            return null;
        // temp1 is Tctl, temp2 is Tdie, Tccd1 is temp3.
        string sensor = Path.Combine(dir, $"temp{ccd + 3}_");
        return SysfsHelper.ReadAttributeSilent(sensor + "label") == $"Tccd{ccd + 1}" ? sensor + "input" : null;
    }

    private static Border Tile(Control child) => new()
    {
        Margin = new Thickness(2),
        Height = 74,
        CornerRadius = new CornerRadius(6),
        ClipToBounds = true,
        Child = child,
    };

    private static Border OffTile()
    {
        var tile = Tile(new TextBlock
        {
            Text = Labels.Get("off"),
            Classes = { "label-dim" },
            Opacity = 0.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        tile.BorderBrush = Brush.Parse("#2C2C2C");
        tile.BorderThickness = new Thickness(1);
        return tile;
    }

    private Border CoreTile(RyzenSmu.CpuCore core, bool fastest)
    {
        int min = RyzenSmu.MinCPUUV, max = RyzenSmu.MaxCPUUV;

        var name = new TextBlock
        {
            Text = $"{Labels.Get("undervolt_cpu")} {core.Cpu}{(fastest ? " \u2605" : "")}",
            Classes = { "label-dim" },
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
        };
        if (fastest)
            ToolTip.SetTip(name, Labels.Get("undervolt_fastest_core"));

        var box = new TextBox
        {
            Name = "coreUV",
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Brush.Parse("#4CC2FF"),
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        // Same direction as the bar: the button on the right goes deeper.
        var less = StepButton("+");
        var more = StepButton("\u2212");
        var bar = new ProgressBar
        {
            Maximum = max - min,
            MinWidth = 0,
            MinHeight = 0,
            Height = 3,
            Foreground = Brush.Parse("#0078D7"),
            Background = Brushes.Transparent,
        };

        void Show(int offset)
        {
            box.Text = offset.ToString(CultureInfo.InvariantCulture);
            bar.Value = max - offset;
            less.Opacity = offset < max ? 1 : 0.3; // not disabled: that has a bright background
            more.Opacity = offset > min ? 1 : 0.3;
        }

        void Set(int offset)
        {
            offset = Math.Clamp(offset, min, max);
            Show(offset);
            if (_offsets[core.Slot] == offset)
                return;
            _offsets[core.Slot] = offset;
            _changed();
        }

        void SetTyped()
        {
            // "30" means -30, unless the config allows offsets above 0.
            if (int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int typed))
                Set(typed > 0 && max <= 0 ? -typed : typed);
            else
                Set(_offsets[core.Slot]);
        }

        less.Click += (_, _) => Set(_offsets[core.Slot] + 1);
        more.Click += (_, _) => Set(_offsets[core.Slot] - 1);
        box.LostFocus += (_, _) => SetTyped();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                SetTyped();
        };
        Show(_offsets[core.Slot]);

        var clock = new TextBlock { Classes = { "label-dim" }, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center };
        _clocks.Add((ClockFiles(core.Cpu), clock));

        Grid.SetColumn(box, 1);
        Grid.SetColumn(more, 2);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*,22"), Children = { less, box, more } };
        Grid.SetRow(row, 1);
        Grid.SetRow(clock, 2);
        Grid.SetRow(bar, 3);
        var tile = Tile(new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,5"), Children = { name, row, clock, bar } });
        tile.Background = Brush.Parse("#303030");
        return tile;
    }

    private static Button StepButton(string text) => new Button
    {
        Name = "coreUV",
        Content = text,
        FontSize = 15,
        Padding = new Thickness(0),
        Background = Brushes.Transparent,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
    };
}
