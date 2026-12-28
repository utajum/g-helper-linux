using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using GHelper.Linux.I18n;

namespace GHelper.Linux.UI.Controls;

/// <summary>
/// Custom fan curve chart control.
/// Replaces G-Helper's WinForms Chart-based fan curve editor.
/// 
/// Features:
///   - 8 draggable points (temperature → fan speed %)
///   - X axis: temperature 20-100°C
///   - Y axis: fan speed 0-100%
///   - Drag a point or click to pick it up and click again to place it
///   - Grid lines matching G-Helper's chartMain/chartGrid colors
///   - Color-coded per fan (CPU=blue, GPU=red, Mid=green)
/// </summary>
public class FanCurveChart : Control
{
    // Dependency Properties

    public static readonly StyledProperty<byte[]?> CurveDataProperty =
        AvaloniaProperty.Register<FanCurveChart, byte[]?>(nameof(CurveData));

    public static readonly StyledProperty<IBrush> LineColorProperty =
        AvaloniaProperty.Register<FanCurveChart, IBrush>(nameof(LineColor),
            new SolidColorBrush(Color.Parse("#3AAEEF")));

    public static readonly StyledProperty<string> FanLabelProperty =
        AvaloniaProperty.Register<FanCurveChart, string>(nameof(FanLabel), "CPU");

    public static readonly StyledProperty<bool> DisabledProperty =
        AvaloniaProperty.Register<FanCurveChart, bool>(nameof(Disabled), false);

    /// <summary>
    /// 16-byte fan curve: bytes 0-7 = temperatures (°C), bytes 8-15 = fan speeds (%)
    /// </summary>
    public byte[]? CurveData
    {
        get => GetValue(CurveDataProperty);
        set => SetValue(CurveDataProperty, value);
    }

    public IBrush LineColor
    {
        get => GetValue(LineColorProperty);
        set => SetValue(LineColorProperty, value);
    }

    public string FanLabel
    {
        get => GetValue(FanLabelProperty);
        set => SetValue(FanLabelProperty, value);
    }

    /// <summary>
    /// When true, draws a dark overlay with "Firmware control" text and suppresses drag interaction.
    /// </summary>
    public bool Disabled
    {
        get => GetValue(DisabledProperty);
        set => SetValue(DisabledProperty, value);
    }

    // Constants

    private const int PointCount = 8;
    private const int TempMin = 20;
    private const int TempMax = 100;
    private const int FanMin = 0;
    private const int FanMax = 100;
    private const double PointRadius = 6;
    private const double ChartMargin = 40; // Space for axis labels

    // State

    private int _activeIndex = -1;
    private Point? _dragStart;
    private byte[]? _preview;
    private readonly Cursor _moveCursor = new(StandardCursorType.SizeAll);

    // Colors matching G-Helper
    private static readonly IBrush BackgroundBrush = new SolidColorBrush(Color.Parse("#232323"));
    private static readonly IBrush GridBrush = new SolidColorBrush(Color.Parse("#464646"));
    private static readonly IBrush AxisBrush = new SolidColorBrush(Color.Parse("#666666"));
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.Parse("#A0A0A0"));
    private static readonly Pen GridPen = new(GridBrush, 1);
    private static readonly Pen AxisPen = new(AxisBrush, 1);
    private static readonly Pen PointPen = new(BackgroundBrush, 1);
    private static readonly Pen ActivePen = new(Brushes.White, 2);

    public event EventHandler<byte[]>? CurveChanged;

    public FanCurveChart()
    {
        ClipToBounds = true;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CurveDataProperty || change.Property == DisabledProperty)
            ResetEdit();
    }

    // Rendering

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var chartArea = new Rect(ChartMargin, 10, bounds.Width - ChartMargin - 10, bounds.Height - ChartMargin - 10);

        // Background
        context.FillRectangle(BackgroundBrush, bounds);

        // Grid
        DrawGrid(context, chartArea);

        // Axis labels
        DrawAxisLabels(context, chartArea);

        // Fan label
        var labelText = new FormattedText(FanLabel,
            System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface("Segoe UI, Ubuntu, sans-serif", FontStyle.Normal, FontWeight.SemiBold),
            13, LabelBrush);
        context.DrawText(labelText, new Point(chartArea.Left + 5, 12));

        // Fan curve
        if ((_preview ?? CurveData) is { Length: 16 } data)
        {
            DrawCurve(context, chartArea, data);
            DrawPoints(context, chartArea, data);
        }

        // Disabled overlay - drawn when firmware is controlling fans (pwm_enable != 1)
        if (Disabled)
        {
            var overlayBrush = new SolidColorBrush(Color.Parse("#CC1C1C1C")); // 80% opaque dark
            context.FillRectangle(overlayBrush, bounds);

            var overlayText = new FormattedText(Labels.Get("firmware_control"),
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Segoe UI, Ubuntu, sans-serif", FontStyle.Normal, FontWeight.SemiBold),
                16, new SolidColorBrush(Color.Parse("#888888")));
            context.DrawText(overlayText,
                new Point((bounds.Width - overlayText.Width) / 2,
                          (bounds.Height - overlayText.Height) / 2));
        }
    }

    private void DrawGrid(DrawingContext context, Rect area)
    {
        // Vertical lines (temperature every 10°C)
        for (int t = TempMin; t <= TempMax; t += 10)
        {
            double x = MapTempToX(t, area);
            context.DrawLine(GridPen, new Point(x, area.Top), new Point(x, area.Bottom));
        }

        // Horizontal lines (fan speed every 20%)
        for (int f = FanMin; f <= FanMax; f += 20)
        {
            double y = MapFanToY(f, area);
            context.DrawLine(GridPen, new Point(area.Left, y), new Point(area.Right, y));
        }

        // Axis border
        context.DrawLine(AxisPen, new Point(area.Left, area.Top), new Point(area.Left, area.Bottom));
        context.DrawLine(AxisPen, new Point(area.Left, area.Bottom), new Point(area.Right, area.Bottom));
    }

    private void DrawAxisLabels(DrawingContext context, Rect area)
    {
        var typeface = new Typeface("Segoe UI, Ubuntu, sans-serif");

        // X axis: Temperature labels
        for (int t = TempMin; t <= TempMax; t += 20)
        {
            double x = MapTempToX(t, area);
            var text = new FormattedText($"{t}°",
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, 10, LabelBrush);
            context.DrawText(text, new Point(x - text.Width / 2, area.Bottom + 4));
        }

        // Y axis: Fan speed labels
        for (int f = FanMin; f <= FanMax; f += 20)
        {
            double y = MapFanToY(f, area);
            var text = new FormattedText($"{f}%",
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, 10, LabelBrush);
            context.DrawText(text, new Point(area.Left - text.Width - 4, y - text.Height / 2));
        }
    }

    private void DrawCurve(DrawingContext context, Rect area, byte[] data)
    {
        var pen = new Pen(LineColor, 2);

        for (int i = 0; i < PointCount - 1; i++)
        {
            double x1 = MapTempToX(data[i], area);
            double y1 = MapFanToY(data[8 + i], area);
            double x2 = MapTempToX(data[i + 1], area);
            double y2 = MapFanToY(data[8 + i + 1], area);
            context.DrawLine(pen, new Point(x1, y1), new Point(x2, y2));
        }
    }

    private void DrawPoints(DrawingContext context, Rect area, byte[] data)
    {
        for (int i = 0; i < PointCount; i++)
        {
            context.DrawEllipse(LineColor, PointPen, MapPoint(data, i, area), PointRadius, PointRadius);
        }

        int index = _activeIndex;
        if (index < 0)
            return;

        var point = MapPoint(data, index, area);
        context.DrawEllipse(_preview == null ? LineColor : Brushes.White, ActivePen,
            point, PointRadius + 2, PointRadius + 2);

        var tip = new FormattedText(
            $"{Helpers.TempHelper.FormatTemp(data[index])}, {data[8 + index]}%",
            System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI, Ubuntu, sans-serif"), 12, Brushes.White);
        double left = Math.Max(4, Math.Min(point.X - tip.Width / 2, Bounds.Width - tip.Width - 4));
        double top = point.Y - tip.Height - 14;
        if (top < area.Top + 20)
            top = point.Y + 18;
        context.FillRectangle(BackgroundBrush, new Rect(left - 4, top - 2, tip.Width + 8, tip.Height + 4));
        context.DrawText(tip, new Point(left, top));
    }

    // Mouse interaction

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (CurveData is not { Length: 16 } || Disabled)
            return;

        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
        {
            ResetEdit();
            return;
        }

        if (_preview != null)
        {
            CommitEdit();
            e.Handled = true;
            return;
        }

        var pos = e.GetPosition(this);
        _activeIndex = FindClosestPoint(pos, GetChartArea());
        if (_activeIndex < 0)
            return;

        _dragStart = pos;
        _preview = CurveData;
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Disabled || CurveData is not { Length: 16 })
            return;

        if (_preview != null)
        {
            UpdatePreview(e);
            return;
        }

        int index = FindClosestPoint(e.GetPosition(this), GetChartArea());
        if (index != _activeIndex)
        {
            _activeIndex = index;
            Cursor = index < 0 ? null : _moveCursor;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragStart == null || e.InitialPressMouseButton != MouseButton.Left)
            return;

        UpdatePreview(e);
        _dragStart = null;
        // A click leaves the point attached to the mouse until the next click.
        if (_preview != CurveData || e.Pointer.Type != PointerType.Mouse)
            CommitEdit();
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_dragStart == null)
            ResetEdit();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_dragStart != null)
            ResetEdit();
    }

    private void ResetEdit()
    {
        _activeIndex = -1;
        _dragStart = null;
        _preview = null;
        Cursor = null;
        InvalidateVisual();
    }

    private void CommitEdit()
    {
        if (_preview is { } data && !data.AsSpan().SequenceEqual(CurveData))
        {
            CurveData = data;
            CurveChanged?.Invoke(this, data);
        }
        else
            ResetEdit();
    }

    private void UpdatePreview(PointerEventArgs e)
    {
        var pos = e.GetPosition(this);
        var area = GetChartArea();
        var curve = CurveData!;
        if (_dragStart is { } start)
        {
            Vector delta = pos - start;
            if (_preview == curve && delta.Length < 3)
                return;

            // Keep the grab offset so a drag near a point does not make it jump.
            pos = MapPoint(curve, _activeIndex, area) + delta;
        }

        _preview = MovePoint(curve, _activeIndex, XToTemp(pos.X, area), YToFan(pos.Y, area),
            (e.KeyModifiers & KeyModifiers.Shift) != 0);
        InvalidateVisual();
    }

    internal static byte[] MovePoint(byte[] curve, int index, int temp, int fan, bool shiftHeld)
    {
        var data = (byte[])curve.Clone();
        // A speed-only move keeps the temperatures, also equal ones from the firmware.
        if (temp != data[index])
        {
            // Leave one degree for each point on either side.
            temp = Math.Clamp(temp, TempMin + index, TempMax - (PointCount - 1 - index));
            MoveLevel(data.AsSpan(0, PointCount), index, temp, 1);
        }
        fan = Math.Clamp(fan, FanMin, FanMax);

        // SHIFT-drag: move all fan points by the same delta (upstream 667a3ea5)
        if (shiftHeld)
        {
            int delta = fan - data[8 + index];
            for (int i = 0; i < PointCount; i++)
            {
                int newFan = Math.Clamp(data[8 + i] + delta, FanMin, FanMax);
                data[8 + i] = (byte)newFan;
            }
        }
        else
            MoveLevel(data.AsSpan(PointCount), index, fan, 0);

        return data;
    }

    private static void MoveLevel(Span<byte> levels, int index, int value, int gap)
    {
        levels[index] = (byte)value;
        for (int i = index - 1; i >= 0 && levels[i] > levels[i + 1] - gap; i--)
            levels[i] = (byte)(levels[i + 1] - gap);
        for (int i = index + 1; i < levels.Length && levels[i] < levels[i - 1] + gap; i++)
            levels[i] = (byte)(levels[i - 1] + gap);
    }

    // Coordinate mapping

    private Rect GetChartArea()
    {
        return new Rect(ChartMargin, 10, Bounds.Width - ChartMargin - 10, Bounds.Height - ChartMargin - 10);
    }

    private static Point MapPoint(byte[] data, int index, Rect area) =>
        new(MapTempToX(data[index], area), MapFanToY(data[8 + index], area));

    private static double MapTempToX(int temp, Rect area)
    {
        double ratio = (temp - TempMin) / (double)(TempMax - TempMin);
        return area.Left + ratio * area.Width;
    }

    private static double MapFanToY(int fan, Rect area)
    {
        double ratio = (fan - FanMin) / (double)(FanMax - FanMin);
        return area.Bottom - ratio * area.Height; // Y is inverted
    }

    private static int XToTemp(double x, Rect area)
    {
        double ratio = (x - area.Left) / area.Width;
        return (int)Math.Round(TempMin + ratio * (TempMax - TempMin));
    }

    private static int YToFan(double y, Rect area)
    {
        double ratio = (area.Bottom - y) / area.Height;
        return (int)Math.Round(FanMin + ratio * (FanMax - FanMin));
    }

    private int FindClosestPoint(Point mouse, Rect area)
    {
        if (CurveData is not { Length: 16 })
            return -1;

        double minDist = PointRadius * 4; // Max grab distance
        int closest = -1;

        for (int i = 0; i < PointCount; i++)
        {
            double px = MapTempToX(CurveData[i], area);
            double py = MapFanToY(CurveData[8 + i], area);

            double dist = Math.Sqrt(Math.Pow(mouse.X - px, 2) + Math.Pow(mouse.Y - py, 2));
            if (dist < minDist)
            {
                minDist = dist;
                closest = i;
            }
        }

        return closest;
    }
}
