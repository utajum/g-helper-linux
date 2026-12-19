using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GHelper.Linux.AnimeMatrix;
using GHelper.Linux.Helpers;
using SkiaSharp;

namespace GHelper.Linux.UI.Views;

/// <summary>
/// Settings window for the AnimeMatrix picture and text.
/// Loads an image/GIF with SkiaSharp, applies zoom/contrast/gamma,
/// and renders a greyscale preview simulating the LED matrix.
/// In Text and Clock modes the preview shows the LEDs as the matrix draws them,
/// and a text line or the clock can be dragged to a new place.
/// </summary>
public partial class MatrixWindow : Window
{
    private bool _suppressEvents = true;
    private SKBitmap? _sourceBitmap;

    // Sends text changes to the matrix after typing stops.
    private readonly DispatcherTimer _applyTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    // Steps the scrolling text, or the clock each second, in the preview.
    private readonly DispatcherTimer _previewTimer = new();
    private AnimeMatrixDevice? _previewDevice;
    private readonly LedPreview _ledPreview = new();

    // Text line or clock being dragged in the preview with its new offset, the LED where the drag started, and the offset then.
    private LineOffset? _drag;
    private (int x, int y) _dragStart;
    private LineOffset _dragBase;

    public MatrixWindow()
    {
        InitializeComponent();

        _applyTimer.Tick += (_, _) => ApplyText();
        _previewTimer.Tick += (_, _) =>
        {
            if (_previewDevice is null)
                return;
            if (AppConfig.Get("matrix_running", 0) == AniMatrixControl.ModeClock)
                MatrixText.DrawClock(_previewDevice, _drag);
            else
                _previewDevice.PresentNextFrame();
            ShowLeds(_previewDevice);
        };

        numTextSize1.Minimum = numTextSize2.Minimum = MatrixText.MinSize;
        numTextSize1.Maximum = numTextSize2.Maximum = MatrixText.MaxSize;

        previewImage.PointerPressed += PreviewImage_PointerPressed;
        previewImage.PointerMoved += PreviewImage_PointerMoved;
        previewImage.PointerReleased += PreviewImage_PointerReleased;

        Loaded += (_, _) =>
        {
            _suppressEvents = true;

            trackZoom.Value = AppConfig.Get("matrix_zoom", 100);
            trackContrast.Value = AppConfig.Get("matrix_contrast", 100);
            trackGamma.Value = AppConfig.Get("matrix_gamma", 0);
            comboScaling.SelectedIndex = Math.Clamp(AppConfig.Get("matrix_quality", 0), 0, 5);
            comboRotation.SelectedIndex = Math.Clamp(AppConfig.Get("matrix_rotation", 0), 0, 1);

            textMatrixLine1.Text = MatrixText.Text(1);
            textMatrixLine2.Text = MatrixText.Text(2);
            numTextSize1.Value = MatrixText.Size(1);
            numTextSize2.Value = MatrixText.Size(2);
            checkTextRunning.IsChecked = MatrixText.Running;
            checkMatrixFlip.IsChecked = MatrixText.Rotated;

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _suppressEvents = false;
                LoadSourceImage();
                RefreshMode();
            }, Avalonia.Threading.DispatcherPriority.Background);
        };

        Closed += (_, _) =>
        {
            if (_applyTimer.IsEnabled)
                ApplyText();
            _previewTimer.Stop();
            _previewDevice?.Dispose();
            _previewDevice = null;
            _ledPreview.Dispose();
            _sourceBitmap?.Dispose();
            _sourceBitmap = null;
        };
    }

    /// <summary>Shows the controls of the current matrix mode and redraws the preview.</summary>
    public void RefreshMode()
    {
        int mode = AppConfig.Get("matrix_running", 0);
        bool text = mode == AniMatrixControl.ModeText;

        panelText.IsVisible = text;
        panelPicture.IsVisible = !text;
        panelButtons.IsVisible = !text;
        labelImageInfo.IsVisible = !text;
        checkMatrixFlip.IsVisible = text || mode == AniMatrixControl.ModeClock;

        RenderPreview();
    }

    // Text handlers

    private void TextMatrix_Changed(object? sender, TextChangedEventArgs e)
    {
        if (_suppressEvents)
            return;
        MatrixText.SetText(1, textMatrixLine1.Text ?? "");
        MatrixText.SetText(2, textMatrixLine2.Text ?? "");
        TextSettingsChanged();
    }

    private void TextSize_Changed(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_suppressEvents)
            return;
        MatrixText.SetSize(1, (int)(numTextSize1.Value ?? MatrixText.Size(1)));
        MatrixText.SetSize(2, (int)(numTextSize2.Value ?? MatrixText.Size(2)));
        TextSettingsChanged();
    }

    private void CheckTextRunning_Changed(object? sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
            return;
        MatrixText.Running = checkTextRunning.IsChecked == true;
        TextSettingsChanged();
    }

    private void CheckMatrixFlip_Changed(object? sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
            return;
        MatrixText.Rotated = checkMatrixFlip.IsChecked == true;
        TextSettingsChanged();
    }

    private void TextSettingsChanged()
    {
        RenderPreview();
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    private void ApplyText()
    {
        _applyTimer.Stop();
        App.AnimeMatrix?.SetDevice();
    }

    // Dragging a text line or the clock in the preview

    private void PreviewImage_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_previewDevice is null)
            return;

        var led = PointerLed(e);
        int? line = AppConfig.Get("matrix_running", 0) switch
        {
            AniMatrixControl.ModeText => MatrixText.NearestLine(_previewDevice, led.x, led.y),
            AniMatrixControl.ModeClock => MatrixText.Clock,
            _ => null,
        };
        if (line is not { } dragged)
            return;

        _dragStart = led;
        _dragBase = MatrixText.Offset(dragged);
        _drag = _dragBase;
        e.Pointer.Capture(previewImage);
        RenderPreview();
    }

    private void PreviewImage_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_drag is null || _previewDevice is not { } dev)
            return;

        // It can move at most one grid size away, so it can always be dragged back.
        var led = PointerLed(e);
        var offset = _dragBase with
        {
            X = Math.Clamp(_dragBase.X + led.x - _dragStart.x, -dev.MaxColumns, dev.MaxColumns),
            Y = Math.Clamp(_dragBase.Y + led.y - _dragStart.y, -dev.MaxRows, dev.MaxRows),
        };
        if (offset == _drag)
            return;

        _drag = offset;
        RenderPreview();
    }

    private void PreviewImage_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_drag is not { } offset)
            return;

        MatrixText.SetOffset(offset);
        _drag = null;
        e.Pointer.Capture(null);
        TextSettingsChanged();
    }

    /// <summary>The planar LED under the pointer, from its place on the scaled preview image.</summary>
    private (int x, int y) PointerLed(PointerEventArgs e)
    {
        var bitmap = previewImage.Source as Bitmap;
        var pos = e.GetPosition(previewImage);
        double scale = bitmap is null || previewImage.Bounds.Width <= 0 ? 1 : previewImage.Bounds.Width / bitmap.PixelSize.Width;
        return LedPreview.LedAt(pos.X, pos.Y, scale);
    }

    // Slider/combo handlers

    private void TrackZoom_ValueChanged(object? sender,
        Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents)
            return;
        AppConfig.Set("matrix_zoom", (int)e.NewValue);
        RenderPreview();
        ApplyToDevice();
    }

    private void TrackContrast_ValueChanged(object? sender,
        Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents)
            return;
        AppConfig.Set("matrix_contrast", (int)e.NewValue);
        RenderPreview();
        ApplyToDevice();
    }

    private void TrackGamma_ValueChanged(object? sender,
        Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents)
            return;
        AppConfig.Set("matrix_gamma", (int)e.NewValue);
        RenderPreview();
        ApplyToDevice();
    }

    private void ComboScaling_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents)
            return;
        AppConfig.Set("matrix_quality", comboScaling.SelectedIndex);
        RenderPreview();
        ApplyToDevice();
    }

    private void ComboRotation_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents)
            return;
        AppConfig.Set("matrix_rotation", comboRotation.SelectedIndex);
        RenderPreview();
        ApplyToDevice();
    }

    // Button handlers

    private async void ButtonPicture_Click(object? sender, RoutedEventArgs e)
    {
        var options = new FilePickerOpenOptions
        {
            Title = "Select Image or GIF",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Images")
                {
                    Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif"]
                }
            ]
        };

        var files = await StorageProvider.OpenFilePickerAsync(options);
        if (files.Count > 0)
        {
            string path = files[0].Path.LocalPath;
            AppConfig.Set("matrix_picture", path);
            Logger.WriteLine($"MatrixWindow: selected {path}");
            LoadSourceImage();
            RenderPreview();
            ApplyToDevice();
        }
    }

    private void ButtonReset_Click(object? sender, RoutedEventArgs e)
    {
        _suppressEvents = true;

        trackZoom.Value = 100;
        trackContrast.Value = 100;
        trackGamma.Value = 0;
        comboScaling.SelectedIndex = 0;
        comboRotation.SelectedIndex = 0;

        AppConfig.Set("matrix_zoom", 100);
        AppConfig.Set("matrix_contrast", 100);
        AppConfig.Set("matrix_gamma", 0);
        AppConfig.Set("matrix_quality", 0);
        AppConfig.Set("matrix_rotation", 0);

        _suppressEvents = false;

        RenderPreview();
        ApplyToDevice();
    }

    // Image loading

    private void LoadSourceImage()
    {
        _sourceBitmap?.Dispose();
        _sourceBitmap = null;

        string? path = AppConfig.GetString("matrix_picture");
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            labelImageInfo.Text = "";
            return;
        }

        try
        {
            using var stream = File.OpenRead(path);
            using var codec = SKCodec.Create(stream);
            var info = codec.Info;
            _sourceBitmap = SKBitmap.Decode(codec);

            int frameCount = codec.FrameCount;
            string name = Path.GetFileName(path);
            string frameInfo = frameCount > 1 ? $", {frameCount} frames" : "";
            labelImageInfo.Text = $"{name} ({info.Width}x{info.Height}{frameInfo})";
        }
        catch (Exception ex)
        {
            labelImageInfo.Text = $"Error: {ex.Message}";
            Logger.WriteLine($"MatrixWindow: load failed: {ex.Message}");
        }
    }

    // Preview rendering

    private void RenderPreview()
    {
        _previewTimer.Stop();

        int mode = AppConfig.Get("matrix_running", 0);
        if (mode == AniMatrixControl.ModeText || mode == AniMatrixControl.ModeClock)
        {
            RenderLedPreview(mode);
            return;
        }

        if (_sourceBitmap == null)
        {
            previewImage.Source = null;
            return;
        }

        try
        {
            int zoom = (int)trackZoom.Value;
            int contrast = (int)trackContrast.Value;
            int gamma = (int)trackGamma.Value;

            // Target size for the AnimeMatrix LED grid preview.
            // The actual LED grid is ~34x61 (GA402) but we render at a higher
            // resolution so the preview looks good in the 200px-tall border.
            int previewW = 340;
            int previewH = 200;

            float scale = zoom / 100f;
            int srcW = _sourceBitmap.Width;
            int srcH = _sourceBitmap.Height;

            // Fit image into preview, then apply zoom
            float fitScale = Math.Min((float)previewW / srcW, (float)previewH / srcH);
            float totalScale = fitScale * scale;

            int drawW = (int)(srcW * totalScale);
            int drawH = (int)(srcH * totalScale);
            int drawX = (previewW - drawW) / 2;
            int drawY = (previewH - drawH) / 2;

            using var output = new SKBitmap(previewW, previewH, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(output);
            canvas.Clear(new SKColor(10, 10, 26)); // match border background

            // Scaling quality from combo
            var sampling = comboScaling.SelectedIndex switch
            {
                1 => new SKSamplingOptions(SKFilterMode.Linear),
                2 => new SKSamplingOptions(SKCubicResampler.Mitchell),
                3 => new SKSamplingOptions(SKFilterMode.Linear),            // bilinear
                4 => new SKSamplingOptions(SKCubicResampler.CatmullRom),    // bicubic
                5 => new SKSamplingOptions(SKFilterMode.Nearest),           // nearest
                _ => new SKSamplingOptions(SKFilterMode.Linear),
            };

            using var paint = new SKPaint
            {
                IsAntialias = comboScaling.SelectedIndex != 5,
            };

            // Apply contrast + gamma via color matrix filter.
            // Contrast scales RGB around 0.5 midpoint. Gamma shifts brightness.
            float c = contrast / 100f;
            float g = gamma / 255f;
            float translate = 0.5f * (1f - c) + g;

            // Convert to greyscale and apply contrast/gamma in one pass.
            // Greyscale weights: R=0.299, G=0.587, B=0.114
            float rw = 0.299f * c;
            float gw = 0.587f * c;
            float bw = 0.114f * c;

            var colorMatrix = new float[]
            {
                rw, gw, bw, 0, translate,
                rw, gw, bw, 0, translate,
                rw, gw, bw, 0, translate,
                0,  0,  0,  1, 0,
            };
            paint.ColorFilter = SKColorFilter.CreateColorMatrix(colorMatrix);

            var destRect = new SKRect(drawX, drawY, drawX + drawW, drawY + drawH);
            var srcRect = new SKRect(0, 0, srcW, srcH);
            using var srcImage = SKImage.FromBitmap(_sourceBitmap);
            canvas.DrawImage(srcImage, srcRect, destRect, sampling, paint);

            // Convert SKBitmap to Avalonia Bitmap via PNG encode
            using var image = SKImage.FromBitmap(output);
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            using var ms = new MemoryStream(data.ToArray());
            previewImage.Source = new Bitmap(ms);
        }
        catch (Exception ex)
        {
            Logger.WriteLine($"MatrixWindow: render preview failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Draws the text or the clock as LED dots, the way the matrix shows them.
    /// Scrolling text moves in the preview too, but stands still while a line is dragged.
    /// </summary>
    private void RenderLedPreview(int mode)
    {
        _previewDevice?.Dispose();
        _previewDevice = AnimeMatrixDevice.ForPreview();
        var dev = _previewDevice;

        try
        {
            if (mode == AniMatrixControl.ModeClock)
            {
                MatrixText.DrawClock(dev, _drag);
                _previewTimer.Interval = TimeSpan.FromSeconds(1);
                _previewTimer.Start();
            }
            else if (MatrixText.Draw(dev, _drag))
            {
                dev.PresentNextFrame();
                _previewTimer.Interval = TimeSpan.FromMilliseconds(MatrixText.FrameTime);
                _previewTimer.Start();
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine($"MatrixWindow: LED preview failed: {ex.Message}");
        }

        ShowLeds(dev);
    }

    private void ShowLeds(AnimeMatrixDevice dev)
    {
        try
        {
            previewImage.Source = _ledPreview.Paint(dev);
            previewImage.InvalidateVisual();
        }
        catch (Exception ex)
        {
            Logger.WriteLine($"MatrixWindow: LED preview failed: {ex.Message}");
        }
    }

    // Send to AnimeMatrix device (if connected)

    private void ApplyToDevice()
    {
        string? path = AppConfig.GetString("matrix_picture");
        if (string.IsNullOrEmpty(path))
            return;

        Task.Run(() =>
        {
            try
            { App.AnimeMatrix?.SetMatrixPicture(path); }
            catch (Exception ex)
            {
                Logger.WriteLine($"MatrixWindow: device apply failed: {ex.Message}");
            }
        });
    }
}
