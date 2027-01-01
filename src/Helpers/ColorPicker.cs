using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using GHelper.Linux.I18n;
using GHelper.Linux.I18n.HelpText;
using GHelper.Linux.UI.Controls;

namespace GHelper.Linux.Helpers;

/// <summary>
/// Modal HSV/RGB color picker dialog modeled after Google's Color Picker.
///
/// Avalonia 12.x has no built-in color dialog on Linux, so we render our own:
/// side-by-side color preview + 2D Saturation/Value square, horizontal rainbow
/// Hue slider, editable HEX (with copy button) &amp; RGB inputs, 8 quick presets,
/// and Cancel / Apply (plus optional Random) buttons.
///
/// Two overloads:
/// <list type="bullet">
///   <item><see cref="Show(Window, byte, byte, byte, Action{byte, byte, byte}, bool)"/> -
///         RGB callback, used by Aura / peripheral colors which store ARGB ints in config.</item>
///   <item><see cref="Show(Window, string, Action{string})"/> -
///         hex-string callback, used by tray-icon BG/text colors which
///         store HTML hex strings ("#RRGGBB") in config.</item>
/// </list>
/// </summary>
public static class ColorPicker
{
    private static readonly Geometry CopyIconGeometry =
        Geometry.Parse("M 5,5 L 12,5 L 12,13 L 5,13 Z M 2,9 L 2,2 L 9,2");

    private static readonly Geometry CheckIconGeometry =
        Geometry.Parse("M 2.5,7.5 L 6,11 L 12,3.5");

    private static readonly (byte R, byte G, byte B)[] Presets =
    [
        (255, 255, 255), (255, 0, 0), (0, 255, 0), (0, 0, 255),
        (255, 255, 0), (0, 255, 255), (255, 0, 255), (255, 128, 0),
    ];

    /// <summary>
    /// Show a modal Google-style HSV color picker dialog. Returns immediately;
    /// <paramref name="onColorSet"/> fires on the UI thread when the user clicks
    /// Apply or presses Enter (with valid input), or immediately with (0, 0, 0)
    /// when clicking Random (when <paramref name="allowRandom"/> is true). Never
    /// fires on Cancel, Escape, or window close.
    /// </summary>
    public static void Show(Window owner, byte initR, byte initG, byte initB,
        Action<byte, byte, byte> onColorSet, bool allowRandom = false)
    {
        byte currentR = initR;
        byte currentG = initG;
        byte currentB = initB;

        double hue = 0.0;
        ColorUtils.RgbToHsvPreservingHue(initR, initG, initB, ref hue, out double saturation, out double value);

        var pickerWindow = new Window
        {
            Title = Labels.Get("pick_color"),
            Width = 376,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#1C1C1C")),
            CanResize = false,
            WindowDecorations = WindowDecorations.Full,
        };

        // Top Google-style card: solid color preview (~30%) beside 2D SV square (~70%).
        // Preview clips its left corners and SV clips its gradient fill to the right
        // corners so the SV selector ring stays unclipped even at pure-color corners.
        var preview = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(initR, initG, initB)),
            CornerRadius = new CornerRadius(7, 0, 0, 7),
        };

        var svCanvas = new ColorSvCanvas
        {
            Name = "colorSvCanvas",
            Hue = hue,
            Saturation = saturation,
            Value = value,
            RightCornerRadius = 7.0,
        };
        AutomationProperties.SetName(svCanvas, Help.Get(Labels.CurrentLanguage, "colorSvCanvas") ?? "Color saturation and brightness");

        var topGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("3*,7*"),
            Height = 168,
        };
        Grid.SetColumn(preview, 0);
        Grid.SetColumn(svCanvas, 1);
        topGrid.Children.Add(preview);
        topGrid.Children.Add(svCanvas);

        var topCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            ClipToBounds = false,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.Parse("#383838")),
            Child = topGrid,
        };

        // Horizontal rainbow Hue bar directly underneath.
        var hueSlider = new ColorHueSlider
        {
            Name = "colorHueSlider",
            Hue = hue,
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(hueSlider, Help.Get(Labels.CurrentLanguage, "colorHueSlider") ?? "Color hue");

        // Editable HEX (+ Copy button) and RGB fields side-by-side.
        var mutedBrush = new SolidColorBrush(Color.Parse("#9A9A9A"));
        var inputBg = new SolidColorBrush(Color.Parse("#262626"));
        var inputBorder = new SolidColorBrush(Color.Parse("#3C3C3C"));
        var invalidBorder = new SolidColorBrush(Color.Parse("#E84B2C"));

        string hexCaption = Labels.Get("hex_label").TrimEnd(':', '：', ' ').ToUpperInvariant();
        var hexLabel = new TextBlock
        {
            Text = hexCaption,
            Foreground = mutedBrush,
            FontSize = 10,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(2, 0, 0, 3),
        };

        var hexInput = new TextBox
        {
            Name = "textColorHex",
            Text = ColorUtils.FormatHex(initR, initG, initB),
            Height = 32,
            MinHeight = 32,
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8, 0, 8, 0),
            Background = inputBg,
            BorderBrush = inputBorder,
            Foreground = Brushes.White,
        };

        var copyIcon = new Avalonia.Controls.Shapes.Path
        {
            Data = CopyIconGeometry,
            Stroke = new SolidColorBrush(Color.Parse("#D0D0D0")),
            StrokeThickness = 1.4,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var btnCopy = new Button
        {
            Name = "buttonColorCopy",
            Content = copyIcon,
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Margin = new Thickness(4, 0, 0, 0),
            Background = new SolidColorBrush(Color.Parse("#2A2A2A")),
            BorderBrush = inputBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        AutomationProperties.SetName(btnCopy, Help.Get(Labels.CurrentLanguage, "buttonColorCopy") ?? "Copy hex color");

        var hexValidationFrame = new Border
        {
            BorderThickness = new Thickness(1.5),
            BorderBrush = Brushes.Transparent,
            CornerRadius = new CornerRadius(5),
            Child = hexInput,
        };

        var hexInputRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
        };
        Grid.SetColumn(hexValidationFrame, 0);
        Grid.SetColumn(btnCopy, 1);
        hexInputRow.Children.Add(hexValidationFrame);
        hexInputRow.Children.Add(btnCopy);

        var hexColumn = new StackPanel();
        hexColumn.Children.Add(hexLabel);
        hexColumn.Children.Add(hexInputRow);

        var rgbLabel = new TextBlock
        {
            Text = "RGB",
            Foreground = mutedBrush,
            FontSize = 10,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(2, 0, 0, 3),
        };

        var rgbInput = new TextBox
        {
            Name = "textColorRgb",
            Text = ColorUtils.FormatRgb(initR, initG, initB),
            Height = 32,
            MinHeight = 32,
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8, 0, 8, 0),
            Background = inputBg,
            BorderBrush = inputBorder,
            Foreground = Brushes.White,
        };

        var rgbValidationFrame = new Border
        {
            BorderThickness = new Thickness(1.5),
            BorderBrush = Brushes.Transparent,
            CornerRadius = new CornerRadius(5),
            Child = rgbInput,
        };

        var rgbColumn = new StackPanel();
        rgbColumn.Children.Add(rgbLabel);
        rgbColumn.Children.Add(rgbValidationFrame);

        var fieldsGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,10,*"),
        };
        Grid.SetColumn(hexColumn, 0);
        Grid.SetColumn(rgbColumn, 2);
        fieldsGrid.Children.Add(hexColumn);
        fieldsGrid.Children.Add(rgbColumn);

        // Bottom buttons declared early so validation & keyboard routing can reference them.
        Button? btnRandom = null;
        if (allowRandom)
        {
            btnRandom = new Button
            {
                Name = "buttonColorRandom",
                Content = Labels.Get("aura_random_color"),
                MinWidth = 84,
                Height = 34,
                Padding = new Thickness(12, 0),
                Background = new SolidColorBrush(Color.Parse("#373737")),
                Foreground = new SolidColorBrush(Color.Parse("#F0F0F0")),
                CornerRadius = new CornerRadius(5),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = new Cursor(StandardCursorType.Hand),
            };
        }

        var btnCancel = new Button
        {
            Name = "buttonColorCancel",
            Content = Labels.Get("cancel"),
            MinWidth = 84,
            Height = 34,
            Padding = new Thickness(12, 0),
            Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(Color.Parse("#373737")),
            Foreground = new SolidColorBrush(Color.Parse("#F0F0F0")),
            CornerRadius = new CornerRadius(5),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };

        var btnApply = new Button
        {
            Name = "buttonColorApply",
            Content = Labels.Get("apply"),
            MinWidth = 92,
            Height = 34,
            Padding = new Thickness(14, 0),
            Background = new SolidColorBrush(Color.Parse("#4CC2FF")),
            Foreground = Brushes.Black,
            FontWeight = FontWeight.Bold,
            CornerRadius = new CornerRadius(5),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };

        // State synchronization & validation helpers.
        // We subscribe to TextChanging (synchronous in Avalonia 12) rather than
        // TextChanged (dispatched asynchronously) so suppressTextEvents prevents
        // feedback loops and HSV re-quantization.
        bool suppressTextEvents = false;
        bool hexValid = true;
        bool rgbValid = true;

        void UpdateValidationVisuals()
        {
            hexValidationFrame.BorderBrush = hexValid ? Brushes.Transparent : invalidBorder;
            rgbValidationFrame.BorderBrush = rgbValid ? Brushes.Transparent : invalidBorder;
            btnApply.IsEnabled = hexValid && rgbValid;
        }

        void SetTextSilently(TextBox box, string nextText)
        {
            if (box.Text == nextText)
                return;
            suppressTextEvents = true;
            try
            {
                box.Text = nextText;
            }
            finally
            {
                suppressTextEvents = false;
            }
        }

        void RefreshVisuals(bool updateHex, bool updateRgb)
        {
            preview.Background = new SolidColorBrush(Color.FromRgb(currentR, currentG, currentB));
            svCanvas.Hue = hue;
            svCanvas.Saturation = saturation;
            svCanvas.Value = value;
            hueSlider.Hue = hue;

            if (updateHex)
            {
                hexValid = true;
                SetTextSilently(hexInput, ColorUtils.FormatHex(currentR, currentG, currentB));
            }
            if (updateRgb)
            {
                rgbValid = true;
                SetTextSilently(rgbInput, ColorUtils.FormatRgb(currentR, currentG, currentB));
            }
            UpdateValidationVisuals();
        }

        void UpdateFromHsv()
        {
            Color rgb = new ColorUtils.HSV
            {
                Hue = hue,
                Saturation = saturation,
                Value = value,
            }.ToRGB();
            currentR = rgb.R;
            currentG = rgb.G;
            currentB = rgb.B;
            RefreshVisuals(updateHex: true, updateRgb: true);
        }

        void SetFromRgb(byte r, byte g, byte b, bool updateHex = true, bool updateRgb = true)
        {
            currentR = r;
            currentG = g;
            currentB = b;
            ColorUtils.RgbToHsvPreservingHue(r, g, b, ref hue, out saturation, out value);
            RefreshVisuals(updateHex, updateRgb);
        }

        svCanvas.SvChanged += (s, v) =>
        {
            saturation = s;
            value = v;
            UpdateFromHsv();
        };

        hueSlider.HueChanged += h =>
        {
            hue = h;
            UpdateFromHsv();
        };

        hexInput.TextChanging += (_, _) =>
        {
            if (suppressTextEvents)
                return;

            if (ColorUtils.TryParseHex(hexInput.Text, out byte r, out byte g, out byte b))
            {
                hexValid = true;
                SetFromRgb(r, g, b, updateHex: false, updateRgb: true);
            }
            else
            {
                hexValid = false;
                UpdateValidationVisuals();
            }
        };

        hexInput.LostFocus += (_, _) =>
        {
            hexValid = true;
            SetTextSilently(hexInput, ColorUtils.FormatHex(currentR, currentG, currentB));
            UpdateValidationVisuals();
        };

        rgbInput.TextChanging += (_, _) =>
        {
            if (suppressTextEvents)
                return;

            if (ColorUtils.TryParseRgb(rgbInput.Text, out byte r, out byte g, out byte b))
            {
                rgbValid = true;
                SetFromRgb(r, g, b, updateHex: true, updateRgb: false);
            }
            else
            {
                rgbValid = false;
                UpdateValidationVisuals();
            }
        };

        rgbInput.LostFocus += (_, _) =>
        {
            rgbValid = true;
            SetTextSilently(rgbInput, ColorUtils.FormatRgb(currentR, currentG, currentB));
            UpdateValidationVisuals();
        };

        // Copy HEX button with brief checkmark confirmation.
        int copySeq = 0;
        bool closed = false;
        pickerWindow.Closed += (_, _) => closed = true;

        void ResetCopyIcon()
        {
            copyIcon.Data = CopyIconGeometry;
            copyIcon.Stroke = new SolidColorBrush(Color.Parse("#D0D0D0"));
        }

        bool copyPointerClick = false;
        btnCopy.AddHandler(InputElement.PointerPressedEvent, (_, _) => copyPointerClick = true, RoutingStrategies.Tunnel);
        btnCopy.AddHandler(InputElement.KeyDownEvent, (_, _) => copyPointerClick = false, RoutingStrategies.Tunnel);

        btnCopy.Click += async (_, _) =>
        {
            if (copyPointerClick)
            {
                copyPointerClick = false;
                if (btnApply.IsEnabled)
                    btnApply.Focus();
            }

            var clipboard = TopLevel.GetTopLevel(pickerWindow)?.Clipboard;
            if (clipboard == null)
                return;

            int seq = ++copySeq;
            try
            {
                await clipboard.SetTextAsync(ColorUtils.FormatHex(currentR, currentG, currentB));
            }
            catch
            {
                if (!closed && seq == copySeq)
                    ResetCopyIcon();
                return;
            }

            if (closed || seq != copySeq)
                return;

            copyIcon.Data = CheckIconGeometry;
            copyIcon.Stroke = new SolidColorBrush(Color.Parse("#50C878"));
            await Task.Delay(1200);
            if (!closed && seq == copySeq)
                ResetCopyIcon();
        };

        // Quick preset colors (8 swatches aligned flush across the dialog width).
        var presetGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*,*,*"),
        };
        for (int i = 0; i < Presets.Length; i++)
        {
            var (pr, pg, pb) = Presets[i];
            var swatchFill = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(pr, pg, pb)),
                CornerRadius = new CornerRadius(3),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            var btn = new Button
            {
                Name = "buttonColorPreset",
                Height = 26,
                Padding = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                Background = new SolidColorBrush(Color.Parse("#3C3C3C")),
                BorderThickness = new Thickness(0),
                Margin = new Thickness(i == 0 ? 0 : 3, 0, i == Presets.Length - 1 ? 0 : 3, 0),
                CornerRadius = new CornerRadius(5),
                Cursor = new Cursor(StandardCursorType.Hand),
                Content = swatchFill,
            };
            string presetPrefix = Help.Get(Labels.CurrentLanguage, "buttonColorPreset") ?? "Preset color";
            AutomationProperties.SetName(btn, $"{presetPrefix} {ColorUtils.FormatHex(pr, pg, pb)}");
            bool presetPointerClick = false;
            btn.AddHandler(InputElement.PointerPressedEvent, (_, _) => presetPointerClick = true, RoutingStrategies.Tunnel);
            btn.AddHandler(InputElement.KeyDownEvent, (_, _) => presetPointerClick = false, RoutingStrategies.Tunnel);
            byte cr = pr, cg = pg, cb = pb;
            btn.Click += (_, _) =>
            {
                SetFromRgb(cr, cg, cb);
                if (presetPointerClick)
                {
                    presetPointerClick = false;
                    btnApply.Focus();
                }
            };
            Grid.SetColumn(btn, i);
            presetGrid.Children.Add(btn);
        }

        // Bottom action row: [Random (optional)]   [Cancel] [Apply]
        var actionGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            Margin = new Thickness(0, 4, 0, 0),
        };

        bool committed = false;
        void CommitAndClose()
        {
            if (committed || closed || !hexValid || !rgbValid)
                return;
            committed = true;
            onColorSet(currentR, currentG, currentB);
            pickerWindow.Close();
        }

        // Black = firmware-random color in Star/Highlight/Laser/Ripple.
        if (btnRandom != null)
        {
            btnRandom.Click += (_, _) =>
            {
                if (committed || closed)
                    return;
                committed = true;
                onColorSet(0, 0, 0);
                pickerWindow.Close();
            };
            Grid.SetColumn(btnRandom, 0);
            actionGrid.Children.Add(btnRandom);
        }

        btnCancel.Click += (_, _) => pickerWindow.Close();
        btnApply.Click += (_, _) => CommitAndClose();

        Grid.SetColumn(btnCancel, 2);
        Grid.SetColumn(btnApply, 3);
        actionGrid.Children.Add(btnCancel);
        actionGrid.Children.Add(btnApply);

        // Tunneling KeyDown so Escape always cancels and Enter commits from inputs,
        // HSV controls, or initial focus (while preserving keyboard Enter activation
        // on any explicitly focused non-Apply button such as Cancel, Random, Copy, or presets).
        pickerWindow.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                pickerWindow.Close();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter)
            {
                IInputElement? focused = TopLevel.GetTopLevel(pickerWindow)?.FocusManager?.GetFocusedElement();
                if (focused is Button focusedButton && !ReferenceEquals(focusedButton, btnApply))
                    return;

                CommitAndClose();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        var stack = new StackPanel
        {
            Margin = new Thickness(14, 12, 14, 14),
            Spacing = 12,
        };
        stack.Children.Add(topCard);
        stack.Children.Add(hueSlider);
        stack.Children.Add(fieldsGrid);
        stack.Children.Add(presetGrid);
        stack.Children.Add(actionGrid);

        pickerWindow.Content = stack;
        pickerWindow.ShowDialog(owner);
    }

    /// <summary>
    /// Hex-string convenience overload. Parses <paramref name="initHex"/>
    /// (#RRGGBB, RRGGBB, or any Avalonia-supported config color string),
    /// opens the picker, and on Apply invokes <paramref name="onColorSet"/>
    /// with the chosen color formatted as "#RRGGBB" (uppercase).
    ///
    /// On parse failure (malformed hex), falls back to white. Useful for
    /// new config keys that have never been set.
    /// </summary>
    public static void Show(Window owner, string initHex, Action<string> onColorSet)
    {
        if (!ColorUtils.TryParseInitialColor(initHex, out byte r, out byte g, out byte b))
        {
            r = 255;
            g = 255;
            b = 255;
        }

        Show(owner, r, g, b, (nr, ng, nb) =>
        {
            onColorSet(ColorUtils.FormatHex(nr, ng, nb));
        });
    }
}
