using Avalonia.Automation.Peers;
using Avalonia.Media;
using GHelper.Linux.Helpers;
using GHelper.Linux.UI.Controls;

namespace GHelper.Linux.Tests;

public static class ColorPickerTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Color picker math & parsing ---");

        Harness.Scenario("ColorPicker_TryParseHex_ValidFormats", _sb =>
        {
            Harness.Assert(ColorUtils.TryParseHex("#32a852", out byte r, out byte g, out byte b), "lowercase with #");
            Harness.Assert(r == 50 && g == 168 && b == 82, $"expected 50,168,82 got {r},{g},{b}");

            Harness.Assert(ColorUtils.TryParseHex("  FF8000 ", out r, out g, out b), "uppercase without # and whitespace");
            Harness.Assert(r == 255 && g == 128 && b == 0, $"expected 255,128,0 got {r},{g},{b}");

            Harness.Assert(ColorUtils.TryParseHex("#000000", out r, out g, out b), "black");
            Harness.Assert(r == 0 && g == 0 && b == 0, "expected black");

            Harness.Assert(ColorUtils.TryParseHex("#FFFFFF", out r, out g, out b), "white");
            Harness.Assert(r == 255 && g == 255 && b == 255, "expected white");
        });

        Harness.Scenario("ColorPicker_TryParseHex_RejectsInvalid", _sb =>
        {
            Harness.Assert(!ColorUtils.TryParseHex(null, out _, out _, out _), "null");
            Harness.Assert(!ColorUtils.TryParseHex("", out _, out _, out _), "empty");
            Harness.Assert(!ColorUtils.TryParseHex("#FFF", out _, out _, out _), "3-digit shorthand");
            Harness.Assert(!ColorUtils.TryParseHex("#12345", out _, out _, out _), "5 digits");
            Harness.Assert(!ColorUtils.TryParseHex("#1234567", out _, out _, out _), "7 digits");
            Harness.Assert(!ColorUtils.TryParseHex("#GGGGGG", out _, out _, out _), "non-hex");
            Harness.Assert(!ColorUtils.TryParseHex("##FFFFFF", out _, out _, out _), "double #");
        });

        Harness.Scenario("ColorPicker_TryParseInitialColor_CompatFormats", _sb =>
        {
            // Strict 6-digit with and without '#'
            Harness.Assert(ColorUtils.TryParseInitialColor("32A852", out byte r, out byte g, out byte b), "bare 6-digit");
            Harness.Assert(r == 50 && g == 168 && b == 82, $"bare 6-digit got {r},{g},{b}");

            // Shorthand #RGB and #AARRGGBB compatibility for existing config values
            Harness.Assert(ColorUtils.TryParseInitialColor("#ABC", out r, out g, out b), "3-digit shorthand");
            Harness.Assert(r == 0xAA && g == 0xBB && b == 0xCC, $"#ABC got {r},{g},{b}");

            Harness.Assert(ColorUtils.TryParseInitialColor("#FF32A852", out r, out g, out b), "8-digit ARGB");
            Harness.Assert(r == 50 && g == 168 && b == 82, $"#FF32A852 got {r},{g},{b}");

            Harness.Assert(!ColorUtils.TryParseInitialColor("not-a-color", out _, out _, out _), "rejects garbage");
        });

        Harness.Scenario("ColorPicker_TryParseRgb_ValidFormats", _sb =>
        {
            Harness.Assert(ColorUtils.TryParseRgb("50, 168, 82", out byte r, out byte g, out byte b), "comma separated");
            Harness.Assert(r == 50 && g == 168 && b == 82, $"expected 50,168,82 got {r},{g},{b}");

            Harness.Assert(ColorUtils.TryParseRgb("255 128 0", out r, out g, out b), "space separated");
            Harness.Assert(r == 255 && g == 128 && b == 0, $"expected 255,128,0 got {r},{g},{b}");

            Harness.Assert(ColorUtils.TryParseRgb("  RGB(12, 34, 56) ", out r, out g, out b), "css rgb(...) wrapper");
            Harness.Assert(r == 12 && g == 34 && b == 56, $"expected 12,34,56 got {r},{g},{b}");

            Harness.Assert(ColorUtils.TryParseRgb("0,0,0", out r, out g, out b), "tight zeros");
            Harness.Assert(r == 0 && g == 0 && b == 0, "expected 0,0,0");
        });

        Harness.Scenario("ColorPicker_TryParseRgb_RejectsInvalid", _sb =>
        {
            Harness.Assert(!ColorUtils.TryParseRgb(null, out _, out _, out _), "null");
            Harness.Assert(!ColorUtils.TryParseRgb("", out _, out _, out _), "empty");
            Harness.Assert(!ColorUtils.TryParseRgb("50, 168", out _, out _, out _), "only 2 components");
            Harness.Assert(!ColorUtils.TryParseRgb("50, 168, 82, 255", out _, out _, out _), "4 components");
            Harness.Assert(!ColorUtils.TryParseRgb("1,,2,3", out _, out _, out _), "empty comma slot");
            Harness.Assert(!ColorUtils.TryParseRgb(",1,2,3", out _, out _, out _), "leading comma");
            Harness.Assert(!ColorUtils.TryParseRgb("1,2,3,", out _, out _, out _), "trailing comma");
            Harness.Assert(!ColorUtils.TryParseRgb("1, 2 3", out _, out _, out _), "mixed comma and space");
            Harness.Assert(!ColorUtils.TryParseRgb("256, 0, 0", out _, out _, out _), "above 255");
            Harness.Assert(!ColorUtils.TryParseRgb("-1, 0, 0", out _, out _, out _), "negative");
            Harness.Assert(!ColorUtils.TryParseRgb("50, abc, 82", out _, out _, out _), "non-numeric");
        });

        Harness.Scenario("ColorPicker_FormatHexAndRgb", _sb =>
        {
            Harness.Assert(ColorUtils.FormatHex(50, 168, 82) == "#32A852", "format hex");
            Harness.Assert(ColorUtils.FormatHex(0, 5, 15) == "#00050F", "format hex zero-padded");
            Harness.Assert(ColorUtils.FormatRgb(50, 168, 82) == "50, 168, 82", "format rgb");
        });

        Harness.Scenario("ColorPicker_HsvRoundTripAndBounds", _sb =>
        {
            // Google Color Picker example (#32a852 -> 50, 168, 82)
            Color green = Color.FromRgb(50, 168, 82);
            ColorUtils.HSV hsv = ColorUtils.HSV.ToHSV(green);
            Color roundTripped = hsv.ToRGB();
            Harness.Assert(roundTripped == green, $"expected {green}, got {roundTripped}");

            // All 6 hue primaries + hue wrap-around at 1.0 and negative hue
            Color red0 = new ColorUtils.HSV { Hue = 0.0, Saturation = 1.0, Value = 1.0 }.ToRGB();
            Color red1 = new ColorUtils.HSV { Hue = 1.0, Saturation = 1.0, Value = 1.0 }.ToRGB();
            Color yellow = new ColorUtils.HSV { Hue = 1.0 / 6.0, Saturation = 1.0, Value = 1.0 }.ToRGB();
            Color pureGreen = new ColorUtils.HSV { Hue = 2.0 / 6.0, Saturation = 1.0, Value = 1.0 }.ToRGB();
            Color cyan = new ColorUtils.HSV { Hue = 3.0 / 6.0, Saturation = 1.0, Value = 1.0 }.ToRGB();
            Color pureBlue = new ColorUtils.HSV { Hue = 4.0 / 6.0, Saturation = 1.0, Value = 1.0 }.ToRGB();
            Color magenta = new ColorUtils.HSV { Hue = 5.0 / 6.0, Saturation = 1.0, Value = 1.0 }.ToRGB();
            Color wrappedNeg = new ColorUtils.HSV { Hue = -1.0 / 6.0, Saturation = 1.0, Value = 1.0 }.ToRGB();
            Color clampedSv = new ColorUtils.HSV { Hue = 0.0, Saturation = 1.5, Value = 1.5 }.ToRGB();

            Harness.Assert(red0 == Color.FromRgb(255, 0, 0), $"hue 0: {red0}");
            Harness.Assert(red1 == Color.FromRgb(255, 0, 0), $"hue 1: {red1}");
            Harness.Assert(yellow == Color.FromRgb(255, 255, 0), $"yellow: {yellow}");
            Harness.Assert(pureGreen == Color.FromRgb(0, 255, 0), $"green: {pureGreen}");
            Harness.Assert(cyan == Color.FromRgb(0, 255, 255), $"cyan: {cyan}");
            Harness.Assert(pureBlue == Color.FromRgb(0, 0, 255), $"blue: {pureBlue}");
            Harness.Assert(magenta == Color.FromRgb(255, 0, 255), $"magenta: {magenta}");
            Harness.Assert(wrappedNeg == magenta, $"negative hue wrap: {wrappedNeg}");
            Harness.Assert(clampedSv == Color.FromRgb(255, 0, 0), $"clamped SV: {clampedSv}");
        });

        Harness.Scenario("ColorPicker_RgbToHsvPreservingHue", _sb =>
        {
            double hue = 0.0;
            // Setting a chromatic green updates hue (~136 deg / 360 ~= 0.378)
            ColorUtils.RgbToHsvPreservingHue(50, 168, 82, ref hue, out double sat, out double val);
            double greenHue = hue;
            Harness.Assert(greenHue > 0.35 && greenHue < 0.40, $"expected green hue, got {greenHue}");
            Harness.Assert(sat > 0.69 && sat < 0.71, $"expected ~0.70 sat, got {sat}");
            Harness.Assert(val > 0.65 && val < 0.67, $"expected ~0.66 val, got {val}");

            // Setting white, black, or mid-gray must keep hue unchanged
            ColorUtils.RgbToHsvPreservingHue(255, 255, 255, ref hue, out sat, out val);
            Harness.Assert(Math.Abs(hue - greenHue) < 1e-9 && sat == 0.0 && val == 1.0, "white preserves hue");

            ColorUtils.RgbToHsvPreservingHue(0, 0, 0, ref hue, out sat, out val);
            Harness.Assert(Math.Abs(hue - greenHue) < 1e-9 && sat == 0.0 && val == 0.0, "black preserves hue");

            ColorUtils.RgbToHsvPreservingHue(128, 128, 128, ref hue, out sat, out val);
            Harness.Assert(Math.Abs(hue - greenHue) < 1e-9 && sat == 0.0 && val > 0.49 && val < 0.51, "gray preserves hue");
        });

        Harness.Scenario("ColorPicker_CustomControls_BoundsAndFocus", _sb =>
        {
            var sv = new ColorSvCanvas { Hue = 1.5, Saturation = -0.2, Value = 2.0 };
            Harness.Assert(sv.Focusable, "SV canvas must be keyboard focusable");
            Harness.Assert(sv.Hue == 1.0, $"SV hue clamped: {sv.Hue}");
            Harness.Assert(sv.Saturation == 0.0, $"SV sat clamped: {sv.Saturation}");
            Harness.Assert(sv.Value == 1.0, $"SV val clamped: {sv.Value}");

            var slider = new ColorHueSlider { Hue = -0.5 };
            Harness.Assert(slider.Focusable, "Hue slider must be keyboard focusable");
            Harness.Assert(slider.Hue == 0.0, $"Hue slider low clamp: {slider.Hue}");
            slider.Hue = 1.5;
            Harness.Assert(slider.Hue == 1.0, $"Hue slider high clamp: {slider.Hue}");

            AutomationPeer svPeer = ControlAutomationPeer.CreatePeerForElement(sv);
            Harness.Assert(svPeer.IsControlElement() && svPeer.IsContentElement(), "SV peer exposes interactive control");
            Harness.Assert(svPeer.GetAutomationControlType() == AutomationControlType.Custom, "SV peer control type");

            AutomationPeer huePeer = ControlAutomationPeer.CreatePeerForElement(slider);
            Harness.Assert(huePeer.IsControlElement() && huePeer.IsContentElement(), "Hue peer exposes interactive control");
            Harness.Assert(huePeer.GetAutomationControlType() == AutomationControlType.Slider, "Hue peer control type");
        });
    }
}
