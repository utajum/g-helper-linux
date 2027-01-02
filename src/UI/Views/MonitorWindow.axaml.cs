using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using GHelper.Linux.Helpers;
using GHelper.Linux.I18n;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Drawing;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using LiveChartsCore.SkiaSharpView.VisualElements;
using SkiaSharp;

namespace GHelper.Linux.UI.Views;

/// <summary>
/// Real-time hardware monitoring window with LiveCharts2 graphs.
/// Shows temperature, fan speed, power/load and memory over a rolling 5-minute window.
/// </summary>
public partial class MonitorWindow : Window
{
    private const int MaxPoints = 300; // 5 minutes at 1-second interval

    private readonly DispatcherTimer _timer;

    // Temperature series data
    private readonly ObservableCollection<ObservableValue> _cpuTempValues = [];
    private readonly ObservableCollection<ObservableValue> _gpuTempValues = [];

    // Fan speed series data
    private readonly ObservableCollection<ObservableValue> _cpuFanValues = [];
    private readonly ObservableCollection<ObservableValue> _gpuFanValues = [];
    private readonly ObservableCollection<ObservableValue> _midFanValues = [];

    // Power & load series data
    private readonly ObservableCollection<ObservableValue> _gpuLoadValues = [];
    private readonly ObservableCollection<ObservableValue> _gpuPowerValues = [];
    private readonly ObservableCollection<ObservableValue> _batteryPowerValues = [];

    // Memory usage series data
    private readonly ObservableCollection<ObservableValue> _ramValues = [];
    private readonly ObservableCollection<ObservableValue> _vramValues = [];

    // Chart layout: panels in display order, their checkboxes and config keys
    private const string HeightsKey = "monitor_heights";
    private const double SplitterHeight = 6;
    private const double MinChartHeight = 80;
    private static readonly string[] ShowKeys =
        ["monitor_show_temperature", "monitor_show_fan_speed", "monitor_show_power", "monitor_show_memory"];
    private readonly Border[] _panels;
    private readonly CheckBox[] _checks;
    private readonly GridSplitter[] _splitters;

    // Series references for relabeling on language change
    private LineSeries<ObservableValue> _cpuTempSeries = null!;
    private LineSeries<ObservableValue> _gpuTempSeries = null!;
    private LineSeries<ObservableValue> _cpuFanSeries = null!;
    private LineSeries<ObservableValue> _gpuFanSeries = null!;
    private LineSeries<ObservableValue> _midFanSeries = null!;
    private LineSeries<ObservableValue> _gpuLoadSeries = null!;
    private LineSeries<ObservableValue> _gpuPowerSeries = null!;
    private LineSeries<ObservableValue> _batteryPowerSeries = null!;

    // G-Helper palette
    private static readonly SKColor BlueCpu = SKColor.Parse("#3AAEEF");
    private static readonly SKColor RedGpu = SKColor.Parse("#FF6B6B");
    private static readonly SKColor GreenMid = SKColor.Parse("#50C878");
    private static readonly SKColor Turquoise = SKColor.Parse("#00CED1");
    private static readonly SKColor Orange = SKColor.Parse("#FFA500");
    private static readonly SKColor Gold = SKColor.Parse("#FFD700");

    // Shared dark theme paints
    private static readonly SKTypeface SansSerif = SKTypeface.FromFamilyName("sans-serif");
    private static readonly SolidColorPaint LegendText = new(SKColors.LightGray) { SKTypeface = SansSerif };
    private static readonly SolidColorPaint LegendBg = new(SKColors.Transparent);
    private static readonly SolidColorPaint TooltipText = new(SKColors.White) { SKTypeface = SansSerif };
    private static readonly SolidColorPaint TooltipBg = new(new SKColor(50, 50, 50));
    private static readonly SolidColorPaint AxisLabels = new(new SKColor(160, 160, 160)) { SKTypeface = SansSerif };
    private static readonly SolidColorPaint GridLines = new(new SKColor(60, 60, 60))
    {
        StrokeThickness = 1,
        PathEffect = new DashEffect([3, 3]),
    };

    public MonitorWindow()
    {
        InitializeComponent();

        _panels = [borderTemperature, borderFanSpeed, borderPower, borderMemory];
        _checks = [checkTemperature, checkFanSpeed, checkPower, checkMemory];
        _splitters = [splitter1, splitter2, splitter3];
        for (int i = 0; i < _checks.Length; i++)
        {
            _checks[i].IsChecked = AppConfig.IsNotFalse(ShowKeys[i]);
            _checks[i].IsCheckedChanged += CheckChart_Changed;
        }
        foreach (var splitter in _splitters)
            splitter.DragCompleted += Splitter_DragCompleted;
        LayoutCharts();

        SetupCharts();
        ApplyLabels();

        Labels.LanguageChanged += OnLanguageChanged;

        Helpers.SystemTelemetry.ResetCpuSample();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => PollSensors();
        _timer.Start();

        Closed += (_, _) =>
        {
            _timer.Stop();
            Labels.LanguageChanged -= OnLanguageChanged;
        };

        // Initial poll
        PollSensors();
    }

    private void OnLanguageChanged()
    {
        Dispatcher.UIThread.Post(ApplyLabels);
    }

    private void ApplyLabels()
    {
        // Chart titles
        SetChartTitle(chartTemperature, Labels.Get("monitor_temperature"));
        SetChartTitle(chartFanSpeed, Labels.Get("monitor_fan_speed"));
        SetChartTitle(chartPower, Labels.Get("monitor_power_load"));
        SetChartTitle(chartMemory, Labels.Get("monitor_memory"));

        // Series legend names
        _cpuTempSeries.Name = "CPU";
        _gpuTempSeries.Name = "GPU";
        _cpuFanSeries.Name = Labels.Get("cpu_fan");
        _gpuFanSeries.Name = Labels.Get("gpu_fan");
        _midFanSeries.Name = Labels.Get("mid_fan");
        _gpuLoadSeries.Name = Labels.Get("monitor_gpu_load");
        _gpuPowerSeries.Name = Labels.Get("monitor_gpu_power");
        _batteryPowerSeries.Name = Labels.Get("monitor_battery_power");
    }

    private static void SetChartTitle(LiveChartsCore.SkiaSharpView.Avalonia.CartesianChart chart, string title)
    {
#pragma warning disable CS0618 // LabelVisual is deprecated but DrawnLabelVisual has different API
        chart.Title = new LabelVisual
        {
            Text = title,
            TextSize = 13,
            Paint = new SolidColorPaint(new SKColor(240, 240, 240)) { SKTypeface = SansSerif },
            Padding = new Padding(0, 0, 0, 4),
        };
#pragma warning restore CS0618
    }

    private void SetupCharts()
    {
        // --- Temperature Chart ---
        _cpuTempSeries = CreateLineSeries(_cpuTempValues, "CPU", BlueCpu);
        _gpuTempSeries = CreateLineSeries(_gpuTempValues, "GPU", RedGpu);
        chartTemperature.Series = new ISeries[] { _cpuTempSeries, _gpuTempSeries };
        chartTemperature.YAxes = [CreateYAxis(0, 105)];
        chartTemperature.XAxes = [CreateTimeAxis()];
        ApplyChartTheme(chartTemperature);

        // --- Fan Speed Chart ---
        _cpuFanSeries = CreateLineSeries(_cpuFanValues, "CPU Fan", BlueCpu);
        _gpuFanSeries = CreateLineSeries(_gpuFanValues, "GPU Fan", RedGpu);
        _midFanSeries = CreateLineSeries(_midFanValues, "Mid Fan", GreenMid);
        chartFanSpeed.Series = new ISeries[] { _cpuFanSeries, _gpuFanSeries, _midFanSeries };
        chartFanSpeed.YAxes = [CreateYAxis(0, null)];
        chartFanSpeed.XAxes = [CreateTimeAxis()];
        ApplyChartTheme(chartFanSpeed);

        // --- Power & Load Chart ---
        _gpuLoadSeries = CreateLineSeries(_gpuLoadValues, "GPU Load %", Turquoise);
        _gpuPowerSeries = CreateLineSeries(_gpuPowerValues, "GPU Power W", Orange);
        _batteryPowerSeries = CreateLineSeries(_batteryPowerValues, "Battery W", Gold);
        chartPower.Series = new ISeries[] { _gpuLoadSeries, _gpuPowerSeries, _batteryPowerSeries };
        chartPower.YAxes = [CreateYAxis(0, null)];
        chartPower.XAxes = [CreateTimeAxis()];
        ApplyChartTheme(chartPower);

        // --- Memory Chart ---
        chartMemory.Series = new ISeries[]
        {
            CreateLineSeries(_ramValues, "RAM", BlueCpu),
            CreateLineSeries(_vramValues, "VRAM", RedGpu),
        };
        chartMemory.YAxes = [CreateYAxis(0, 100)];
        chartMemory.XAxes = [CreateTimeAxis()];
        ApplyChartTheme(chartMemory);
    }

    /// <summary>
    /// Put the checked charts in star rows with their saved heights, and a
    /// splitter between each two.
    /// </summary>
    private void LayoutCharts()
    {
        double[] heights = LoadHeights();
        var rows = gridCharts.RowDefinitions;
        rows.Clear();
        int s = 0;
        for (int i = 0; i < _panels.Length; i++)
        {
            _panels[i].IsVisible = _checks[i].IsChecked == true;
            if (!_panels[i].IsVisible)
                continue;
            if (rows.Count > 0)
            {
                Grid.SetRow(_splitters[s], rows.Count);
                _splitters[s++].IsVisible = true;
                rows.Add(new RowDefinition(SplitterHeight, GridUnitType.Pixel));
            }
            Grid.SetRow(_panels[i], rows.Count);
            rows.Add(new RowDefinition(heights[i], GridUnitType.Star) { MinHeight = MinChartHeight });
        }
        for (; s < _splitters.Length; s++)
            _splitters[s].IsVisible = false;
    }

    private void CheckChart_Changed(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        int i = Array.IndexOf(_checks, sender);
        AppConfig.Set(ShowKeys[i], _checks[i].IsChecked == true ? 1 : 0);
        LayoutCharts();
    }

    // Save the new heights. Scale them to the old sum of the shown charts, so
    // a hidden chart keeps its share when it shows again.
    private void Splitter_DragCompleted(object? sender, Avalonia.Input.VectorEventArgs e)
    {
        double[] heights = LoadHeights();
        double oldSum = 0, newSum = 0;
        for (int i = 0; i < _panels.Length; i++)
        {
            if (!_panels[i].IsVisible)
                continue;
            oldSum += heights[i];
            newSum += _panels[i].Bounds.Height;
        }
        if (newSum <= 0)
            return;
        for (int i = 0; i < _panels.Length; i++)
            if (_panels[i].IsVisible)
                heights[i] = Math.Round(_panels[i].Bounds.Height * oldSum / newSum, 3);
        AppConfig.Set(HeightsKey, string.Join(",", heights.Select(h => h.ToString(CultureInfo.InvariantCulture))));
        LayoutCharts();
    }

    private double[] LoadHeights()
    {
        double[] heights = Enumerable.Repeat(1.0, _panels.Length).ToArray();
        string[] saved = (AppConfig.GetString(HeightsKey) ?? "").Split(',');
        for (int i = 0; i < heights.Length && i < saved.Length; i++)
            if (double.TryParse(saved[i], CultureInfo.InvariantCulture, out double h) && h > 0)
                heights[i] = h;
        return heights;
    }

    private static void ApplyChartTheme(LiveChartsCore.SkiaSharpView.Avalonia.CartesianChart chart)
    {
        chart.LegendPosition = LegendPosition.Top;
        chart.LegendTextPaint = LegendText;
        chart.LegendBackgroundPaint = LegendBg;
        chart.LegendTextSize = 12;

        chart.TooltipPosition = TooltipPosition.Top;
        chart.TooltipTextPaint = TooltipText;
        chart.TooltipBackgroundPaint = TooltipBg;
        chart.TooltipTextSize = 12;

        chart.DrawMargin = new Margin(42, 4, 8, 8);
        chart.ZoomMode = LiveChartsCore.Measure.ZoomAndPanMode.None;

        chart.AnimationsSpeed = TimeSpan.FromMilliseconds(200);
        chart.EasingFunction = LiveChartsCore.EasingFunctions.QuadraticOut;
    }

    private static LineSeries<ObservableValue> CreateLineSeries(
        ObservableCollection<ObservableValue> values, string name, SKColor color)
    {
        return new LineSeries<ObservableValue>
        {
            Values = values,
            Name = name,
            Stroke = new SolidColorPaint(color, 2.5f),
            Fill = new SolidColorPaint(color.WithAlpha(30)),
            GeometrySize = 0,
            GeometryStroke = null,
            LineSmoothness = 0.4,
            AnimationsSpeed = TimeSpan.FromMilliseconds(200),
            IsHoverable = true,
        };
    }

    private static Axis CreateYAxis(double? min, double? max)
    {
        return new Axis
        {
            MinLimit = min,
            MaxLimit = max,
            LabelsPaint = AxisLabels,
            SeparatorsPaint = GridLines,
            MinStep = 1,
            Labeler = v => $"{v:0}",
        };
    }

    private static Axis CreateTimeAxis()
    {
        return new Axis
        {
            LabelsPaint = null,
            SeparatorsPaint = null,
            ShowSeparatorLines = false,
        };
    }

    private bool _pollBusy;

    private async void PollSensors()
    {
        var wmi = App.Wmi;
        if (wmi == null || _pollBusy)
            return;
        _pollBusy = true;
        try
        {
            // The GPU values can come from nvidia-smi, which can take seconds: never on the UI thread.
            var (cpuTemp, gpuTemp, cpuFan, gpuFan, midFan, (gpuLoad, gpuPower, vramUsage)) = await Task.Run(() => (
                wmi.DeviceGet(0x00120094),
                wmi.DeviceGet(0x00120097),
                wmi.GetFanRpm(0),
                wmi.GetFanRpm(1),
                wmi.GetFanRpm(2),
                ReadGpuStats(wmi)));

            // Temperatures
            AddValue(_cpuTempValues, cpuTemp > 0 ? cpuTemp : null);
            AddValue(_gpuTempValues, gpuTemp > 0 ? gpuTemp : null);

            // Fan RPMs
            AddValue(_cpuFanValues, cpuFan > 0 ? cpuFan : 0);
            AddValue(_gpuFanValues, gpuFan > 0 ? gpuFan : (gpuFan <= -2 ? -(gpuFan + 2) : 0));
            AddValue(_midFanValues, midFan > 0 ? midFan : null);

            // GPU load, power & VRAM (only when dGPU is active)
            AddValue(_gpuLoadValues, gpuLoad.HasValue && gpuLoad.Value >= 0 ? gpuLoad.Value : 0);
            AddValue(_gpuPowerValues, gpuPower.HasValue && gpuPower.Value >= 0 ? gpuPower.Value : 0);
            AddValue(_vramValues, vramUsage ?? 0);

            // Battery power (show 0 when idle so line stays visible)
            double batteryW = 0;
            try
            {
                int drainMw = App.Power?.GetBatteryDrainRate() ?? 0;
                batteryW = Math.Round(Math.Abs(drainMw) / 1000.0);
            }
            catch { }
            AddValue(_batteryPowerValues, batteryW);

            // procfs counters - no firmware equivalent, so read here.
            int cpuUsage = Helpers.SystemTelemetry.GetCpuUsagePercent();
            int cpuMhz = Helpers.SystemTelemetry.GetCpuFrequencyMhz();
            int ramUsage = Helpers.SystemTelemetry.GetRamUsagePercent();
            AddValue(_ramValues, ramUsage >= 0 ? ramUsage : null);

            // Update header with live summary
            string stats = $"CPU: {(cpuTemp > 0 ? Helpers.TempHelper.FormatTemp(cpuTemp) : "--")}  " +
                           $"GPU: {(gpuTemp > 0 ? Helpers.TempHelper.FormatTemp(gpuTemp) : "--")}  " +
                           $"Fans: {Fan.FanSensorControl.FormatFan(0, cpuFan)}/{Fan.FanSensorControl.FormatFan(1, gpuFan)}";
            if (cpuUsage >= 0)
                stats += $"  Usage: {cpuUsage}%";
            if (cpuMhz > 0)
                stats += $"  Clock: {cpuMhz} MHz";
            if (ramUsage >= 0)
                stats += $"  RAM: {ramUsage}%";
            if (vramUsage.HasValue)
                stats += $"  VRAM: {vramUsage.Value}%";
            if (gpuLoad.HasValue && gpuLoad.Value >= 0)
                stats += $"  Load: {gpuLoad.Value}%";
            if (batteryW > 0)
                stats += $"  Battery: {batteryW:0}W";
            labelLiveStats.Text = stats;
        }
        catch (Exception ex)
        {
            Logger.WriteLine("MonitorWindow poll error", ex);
        }
        finally
        {
            _pollBusy = false;
        }
    }

    private static (int? load, int? power, int? vram) ReadGpuStats(Platform.IHardwareControl wmi)
    {
        if (wmi.GetGpuEco() || App.GpuControl is not { } gpu || !gpu.IsAvailable())
            return default;
        try
        {
            return (gpu.GetGpuUse(), gpu.GetCurrentPower(), gpu.GetVramUse());
        }
        catch
        {
            return default;
        }
    }

    private static void AddValue(ObservableCollection<ObservableValue> series, double? value)
    {
        series.Add(new ObservableValue(value));
        if (series.Count > MaxPoints)
            series.RemoveAt(0);
    }
}
