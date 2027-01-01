using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using GHelper.Linux.Helpers;

namespace GHelper.Linux.UI.Controls;

/// <summary>
/// 2D HSV Saturation (horizontal, 0..1) × Value (vertical, 1..0) gradient canvas,
/// matching the Google Color Picker square. Supports mouse drag, pointer capture,
/// and keyboard arrow-key navigation.
/// </summary>
public sealed class ColorSvCanvas : Control
{
    private static readonly LinearGradientBrush ValueOverlay = new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.0),
            new GradientStop(Colors.Black, 1.0),
        },
    };

    private static readonly Pen OuterRingPen = new(new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)), 1.5);
    private static readonly Pen InnerRingPen = new(Brushes.White, 2.0);
    private static readonly Pen FocusRingPen = new(new SolidColorBrush(Color.Parse("#4CC2FF")), 2.0);

    private double _hue;
    private double _saturation;
    private double _value = 1.0;
    private IPointer? _capturedPointer;

    public ColorSvCanvas()
    {
        Focusable = true;
        ClipToBounds = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Cursor ??= new Cursor(StandardCursorType.Cross);
    }

    /// <summary>Optional right-side corner radius to match an enclosing rounded card.</summary>
    public double RightCornerRadius { get; set; } = 7.0;

    /// <summary>Base hue in [0, 1].</summary>
    public double Hue
    {
        get => _hue;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 1.0);
            if (Math.Abs(_hue - clamped) < 1e-9)
                return;
            _hue = clamped;
            InvalidateVisual();
        }
    }

    /// <summary>Saturation in [0, 1] (left = 0, right = 1).</summary>
    public double Saturation
    {
        get => _saturation;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 1.0);
            if (Math.Abs(_saturation - clamped) < 1e-9)
                return;
            _saturation = clamped;
            InvalidateVisual();
        }
    }

    /// <summary>Value/brightness in [0, 1] (top = 1, bottom = 0).</summary>
    public double Value
    {
        get => _value;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 1.0);
            if (Math.Abs(_value - clamped) < 1e-9)
                return;
            _value = clamped;
            InvalidateVisual();
        }
    }

    /// <summary>Fires whenever the user interacts with the SV square via pointer or keyboard.</summary>
    public event Action<double, double>? SvChanged;

    protected override AutomationPeer OnCreateAutomationPeer() => new ColorSvCanvasAutomationPeer(this);

    private sealed class ColorSvCanvasAutomationPeer(ColorSvCanvas owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }

    public override void Render(DrawingContext context)
    {
        Rect rect = new(Bounds.Size);
        if (rect.Width <= 0 || rect.Height <= 0)
            return;

        Color pureHue = new ColorUtils.HSV { Hue = _hue, Saturation = 1.0, Value = 1.0 }.ToRGB();
        var satBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Colors.White, 0.0),
                new GradientStop(pureHue, 1.0),
            },
        };

        // Clip only the gradient fill to the right-side card corners so the selector
        // ring remains fully visible even at pure-white/black/hue corners.
        var clipRect = new RoundedRect(rect, 0, RightCornerRadius, RightCornerRadius, 0);
        using (context.PushClip(clipRect))
        {
            // White->Hue horizontally, then Transparent->Black vertically produces exact HSV(H, S, V).
            context.DrawRectangle(satBrush, null, rect);
            context.DrawRectangle(ValueOverlay, null, rect);
        }

        if (IsFocused)
            context.DrawRectangle(null, FocusRingPen, rect.Deflate(1));

        double cx = _saturation * rect.Width;
        double cy = (1.0 - _value) * rect.Height;
        Point center = new(cx, cy);

        // Dark outer halo + crisp white selector ring stays readable on both white and black corners.
        context.DrawEllipse(null, OuterRingPen, center, 8.0, 8.0);
        context.DrawEllipse(null, InnerRingPen, center, 6.5, 6.5);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.10 : 0.02;
        double s = _saturation;
        double v = _value;

        switch (e.Key)
        {
            case Key.Left:
                s = Math.Clamp(s - step, 0.0, 1.0);
                break;
            case Key.Right:
                s = Math.Clamp(s + step, 0.0, 1.0);
                break;
            case Key.Up:
                v = Math.Clamp(v + step, 0.0, 1.0);
                break;
            case Key.Down:
                v = Math.Clamp(v - step, 0.0, 1.0);
                break;
            case Key.Home:
                s = 0.0;
                break;
            case Key.End:
                s = 1.0;
                break;
            default:
                return;
        }

        _saturation = s;
        _value = v;
        InvalidateVisual();
        SvChanged?.Invoke(s, v);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        Focus();
        _capturedPointer = e.Pointer;
        e.Pointer.Capture(this);
        UpdateFromPoint(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer != _capturedPointer)
            return;

        UpdateFromPoint(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != _capturedPointer)
            return;

        UpdateFromPoint(e.GetPosition(this));
        _capturedPointer = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (e.Pointer == _capturedPointer)
            _capturedPointer = null;
    }

    private void UpdateFromPoint(Point point)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        double s = Math.Clamp(point.X / Bounds.Width, 0.0, 1.0);
        double v = Math.Clamp(1.0 - (point.Y / Bounds.Height), 0.0, 1.0);

        _saturation = s;
        _value = v;
        InvalidateVisual();
        SvChanged?.Invoke(s, v);
    }
}

/// <summary>
/// Horizontal rainbow Hue slider with a Google-style circular color-filled thumb.
/// Supports mouse drag, pointer capture, mouse wheel, and keyboard arrow-key navigation.
/// </summary>
public sealed class ColorHueSlider : Control
{
    private const double TrackHeight = 8.0;
    private const double ThumbRadius = 8.5;
    private const double HorizontalPadding = 10.0;

    private static readonly LinearGradientBrush SpectrumBrush = new()
    {
        StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.FromRgb(255, 0, 0), 0.0 / 6.0),
            new GradientStop(Color.FromRgb(255, 255, 0), 1.0 / 6.0),
            new GradientStop(Color.FromRgb(0, 255, 0), 2.0 / 6.0),
            new GradientStop(Color.FromRgb(0, 255, 255), 3.0 / 6.0),
            new GradientStop(Color.FromRgb(0, 0, 255), 4.0 / 6.0),
            new GradientStop(Color.FromRgb(255, 0, 255), 5.0 / 6.0),
            new GradientStop(Color.FromRgb(255, 0, 0), 6.0 / 6.0),
        },
    };

    private static readonly Pen TrackBorderPen = new(new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)), 0.75);
    private static readonly Pen ThumbShadowPen = new(new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)), 1.5);
    private static readonly Pen ThumbBorderPen = new(Brushes.White, 2.2);
    private static readonly Pen FocusRingPen = new(new SolidColorBrush(Color.Parse("#4CC2FF")), 2.0);

    private double _hue;
    private IPointer? _capturedPointer;

    public ColorHueSlider()
    {
        Focusable = true;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Cursor ??= new Cursor(StandardCursorType.Hand);
    }

    /// <summary>Hue in [0, 1] (0 = red, 1/3 = green, 2/3 = blue, 1 = red).</summary>
    public double Hue
    {
        get => _hue;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 1.0);
            if (Math.Abs(_hue - clamped) < 1e-9)
                return;
            _hue = clamped;
            InvalidateVisual();
        }
    }

    /// <summary>Fires whenever the user drags, clicks, scrolls, or uses arrow keys on the Hue slider.</summary>
    public event Action<double>? HueChanged;

    protected override AutomationPeer OnCreateAutomationPeer() => new ColorHueSliderAutomationPeer(this);

    private sealed class ColorHueSliderAutomationPeer(ColorHueSlider owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }

    public override void Render(DrawingContext context)
    {
        double width = Bounds.Width;
        double height = Bounds.Height;
        double trackWidth = width - (HorizontalPadding * 2.0);
        if (trackWidth <= 0 || height <= 0)
            return;

        // Invisible hit-test fill so pointer clicks anywhere in the 24px bar register smoothly.
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));

        double trackY = (height - TrackHeight) / 2.0;
        Rect trackRect = new(HorizontalPadding, trackY, trackWidth, TrackHeight);
        double corner = TrackHeight / 2.0;
        context.DrawRectangle(SpectrumBrush, TrackBorderPen, trackRect, corner, corner);

        double cx = HorizontalPadding + (_hue * trackWidth);
        double cy = height / 2.0;
        Point center = new(cx, cy);

        Color pureHue = new ColorUtils.HSV { Hue = _hue, Saturation = 1.0, Value = 1.0 }.ToRGB();
        if (IsFocused)
            context.DrawEllipse(null, FocusRingPen, center, ThumbRadius + 2.5, ThumbRadius + 2.5);
        context.DrawEllipse(null, ThumbShadowPen, center, ThumbRadius + 1.0, ThumbRadius + 1.0);
        context.DrawEllipse(new SolidColorBrush(pureHue), ThumbBorderPen, center, ThumbRadius, ThumbRadius);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 1.0 / 24.0 : 1.0 / 120.0;
        double next;

        switch (e.Key)
        {
            case Key.Left:
            case Key.Down:
                next = (_hue - step) % 1.0;
                if (next < 0)
                    next += 1.0;
                break;
            case Key.Right:
            case Key.Up:
                next = (_hue + step) % 1.0;
                break;
            case Key.Home:
                next = 0.0;
                break;
            case Key.End:
                next = 1.0;
                break;
            default:
                return;
        }

        _hue = next;
        InvalidateVisual();
        HueChanged?.Invoke(next);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        Focus();
        _capturedPointer = e.Pointer;
        e.Pointer.Capture(this);
        UpdateFromPoint(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer != _capturedPointer)
            return;

        UpdateFromPoint(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != _capturedPointer)
            return;

        UpdateFromPoint(e.GetPosition(this));
        _capturedPointer = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (e.Pointer == _capturedPointer)
            _capturedPointer = null;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Math.Abs(e.Delta.Y) < 1e-9)
            return;

        double step = e.Delta.Y > 0 ? 1.0 / 120.0 : -1.0 / 120.0;
        double next = (_hue + step) % 1.0;
        if (next < 0)
            next += 1.0;

        _hue = next;
        InvalidateVisual();
        HueChanged?.Invoke(next);
        e.Handled = true;
    }

    private void UpdateFromPoint(Point point)
    {
        double trackWidth = Bounds.Width - (HorizontalPadding * 2.0);
        if (trackWidth <= 0)
            return;

        double h = Math.Clamp((point.X - HorizontalPadding) / trackWidth, 0.0, 1.0);
        _hue = h;
        InvalidateVisual();
        HueChanged?.Invoke(h);
    }
}
