using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using GHelper.Linux.I18n;

namespace GHelper.Linux.USB;

/// <summary>
/// Lenovo RGB keyboard kind detected on the ITE HID controller (VID 0x048D).
/// </summary>
public enum LenovoRgbKind
{
    None,
    /// <summary>Legion/LOQ 4-zone backlight: 33-byte feature report 0xCC.</summary>
    FourZone,
    /// <summary>Legion Spectrum per-key backlight: 960-byte feature report 0x07.</summary>
    Spectrum,
}

/// <summary>4-zone hardware effects (byte 2 of the 0xCC report).</summary>
public enum LenovoRgbMode
{
    Static = 1,
    Breath = 3,
    Wave = 4,
    Smooth = 6,
}

/// <summary>Spectrum effect types (LLT LENOVO_SPECTRUM_EFFECT_TYPE), without
/// the audio and screen effects.</summary>
public enum LenovoSpectrumEffect
{
    SpiralRainbow = 1,
    RainbowWave = 2,
    ColorChange = 3,
    ColorPulse = 4,
    ColorWave = 5,
    Smooth = 6,
    Raining = 7,
    Ripples = 8,
    Always = 11,
    Lighting = 12,
    HorseRaceLamp = 20,
    Breath = 21,
    Wave = 22,
}

/// <summary>Spectrum keyboard layout by model: which effects show and which
/// keys an effect takes.</summary>
internal enum LenovoSpectrumLayout
{
    PerKey,
    TwentyFourZone,
    OneZone,
}

/// <summary>
/// Lenovo Legion/LOQ RGB keyboard driver over raw hidraw (no kernel driver
/// exists; protocol from LenovoLegionToolkit / L5P-Keyboard-RGB).
///
/// 4-zone (ITE VID 0x048D, PID 0xC9xx, 33-byte feature report):
///   [0xCC, 0x16, effect, speed 1-4, brightness 0-2, zone1 RGB, zone2 RGB,
///    zone3 RGB, zone4 RGB, 0, waveLTR, waveRTL, 13 zero bytes]
///   effect: 1 static, 3 breath, 4 wave, 6 smooth. All-zero packet = off.
///
/// Spectrum per-key, 24-zone or 1-zone (ITE VID 0x048D, 960-byte feature
/// report 0x07):
///   header [07, op, size, 03]. Implemented subset: compatibility (0xD1),
///   brightness set (0xCE, 0-9), current profile (0xCA), key map
///   (0xC4/0xC5), read of the first effect (0xCC), and one whole-keyboard
///   effect on the current profile (EffectChange 0xCB; bytes 2-3 hold the
///   payload length).
///   Aurora streaming / per-key editing are not implemented.
/// </summary>
public static class LenovoRgb
{
    private const ushort IteVendorId = 0x048D;

    // Feature report lengths with the report ID byte (LLT Devices.cs).
    private const int FourZoneReportLength = 33;
    private const int SpectrumReportLength = 960;

    // LLT SpectrumKeyboardBacklightController machine type lists.
    private static readonly HashSet<string> TwentyFourZoneTypes = new()
    {
        "83F2", "83LT", "83F3", "83F0", "83LY", "83M0", "83F1", "83NX", "83N2", "83LU",
        "83NN", "83JE", "83JF", "83JG", "83JH", "83Q1", "83Q6", "83Q8", "83RW", "83VK",
    };

    private static readonly HashSet<string> PerKeyTypes = new()
    {
        "83KY", "83F5", "83LV", "83F6", "83F4", "83RU", "83RV", "83EY",
    };

    // LLT HasAlternativeFullSpectrumLayout: full keyboards without the rear zone.
    private static readonly HashSet<string> AlternativeFullTypes = new() { "83G0", "83AG" };

    // Spectrum effects in LLT list order; Always shows as "Static".
    private static Dictionary<LenovoSpectrumEffect, string> SpectrumNames() => new()
    {
        { LenovoSpectrumEffect.Always, Labels.Get("aura_static") },
        { LenovoSpectrumEffect.SpiralRainbow, Labels.Get("lenovo_rgb_spiral_rainbow") },
        { LenovoSpectrumEffect.RainbowWave, Labels.Get("lenovo_rgb_rainbow_wave") },
        { LenovoSpectrumEffect.ColorChange, Labels.Get("lenovo_rgb_color_change") },
        { LenovoSpectrumEffect.ColorWave, Labels.Get("lenovo_rgb_color_wave") },
        { LenovoSpectrumEffect.ColorPulse, Labels.Get("lenovo_rgb_color_pulse") },
        { LenovoSpectrumEffect.Smooth, Labels.Get("lenovo_rgb_smooth") },
        { LenovoSpectrumEffect.Raining, Labels.Get("lenovo_rgb_raining") },
        { LenovoSpectrumEffect.Ripples, Labels.Get("lenovo_rgb_ripples") },
        { LenovoSpectrumEffect.Lighting, Labels.Get("lenovo_rgb_lighting") },
        { LenovoSpectrumEffect.HorseRaceLamp, Labels.Get("lenovo_rgb_horse_race_lamp") },
        { LenovoSpectrumEffect.Breath, Labels.Get("lenovo_rgb_breath") },
        { LenovoSpectrumEffect.Wave, Labels.Get("lenovo_rgb_wave") },
    };

    // P/Invoke (raw hidraw feature-report ioctls)

    [DllImport("libc", SetLastError = true)]
    private static extern int open([MarshalAs(UnmanagedType.LPStr)] string pathname, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, uint request, ref HidrawDevinfo data);

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, uint request, byte[] data);

    private const int O_RDWR = 0x02;
    private const int O_NONBLOCK = 0x800;
    private const uint HIDIOCGRAWINFO = 0x80084803;

    [StructLayout(LayoutKind.Sequential)]
    private struct HidrawDevinfo
    {
        public uint bustype;
        public short vendor;
        public short product;
    }

    // HIDIOCSFEATURE(len) = _IOC(READ|WRITE, 'H', 0x06, len)
    private static uint Sfeature(int len) => 0xC0000000u | ((uint)len << 16) | (0x48u << 8) | 0x06;
    // HIDIOCGFEATURE(len) = _IOC(READ|WRITE, 'H', 0x07, len)
    private static uint Gfeature(int len) => 0xC0000000u | ((uint)len << 16) | (0x48u << 8) | 0x07;

    // Detection state

    private static bool _scanned;
    private static LenovoRgbKind _kind = LenovoRgbKind.None;
    private static readonly List<string> _candidatePaths = new();
    private static string? _workingPath;

    private static bool _applyTested;
    private static bool _applyOk;
    private static ushort[]? _spectrumKeys;
    private static readonly object _applyLock = new();

    // User state (persisted by the UI through AppConfig)

    public static LenovoRgbMode Mode = LenovoRgbMode.Static;
    public static LenovoSpectrumEffect Effect = LenovoSpectrumEffect.Always;
    public static int Speed = 2;          // 1-4 (4-zone) / 1-3 (Spectrum)
    public static int Brightness = 2;     // 4-zone: 0-2
    public static byte ColorR = 255, ColorG = 255, ColorB = 255;
    public static byte Color2R, Color2G, Color2B;

    public static LenovoRgbKind Kind
    {
        get
        {
            Scan();
            return _kind;
        }
    }

    public static bool IsAvailable()
    {
        if (!Helpers.AppConfig.IsLenovoDevice())
            return false;
        Scan();
        if (_kind == LenovoRgbKind.None)
            return false;
        return !_applyTested || _applyOk;
    }

    /// <summary>Modes for the UI combo (int id -> label): 4-zone modes or
    /// Spectrum effects.</summary>
    public static Dictionary<int, string> GetModes() => Rules.Modes();

    /// <summary>Id of the current mode in <see cref="GetModes"/>.</summary>
    public static int ModeId => Rules.ModeId;

    /// <summary>Select a mode id from <see cref="GetModes"/> and save it.</summary>
    public static void SetMode(int id) => Rules.SetMode(id);

    public static Dictionary<int, string> GetSpeeds() => new Dictionary<int, string>
    {
        { 1, Labels.Get("speed_slow") },
        { 2, Labels.Get("speed_normal") },
        { 3, Labels.Get("speed_fast") },
        { 4, Labels.Get("speed_fastest") },
    }.Where(s => s.Key <= Rules.Speeds).ToDictionary();

    public static bool UsesColor() => Rules.UsesColor;

    public static bool HasSecondColor() => Rules.SecondColor;

    public static bool UsesSpeed() => Rules.UsesSpeed;

    /// <summary>True when black picks a random color (Spectrum color effects).</summary>
    public static bool HasRandomColor() => Rules.RandomColor;

    // Mode rules of each keyboard kind; the members above ask the current one.
    private static KindRules Rules => Kind == LenovoRgbKind.Spectrum ? SpectrumKindRules : FourZoneKindRules;
    private static readonly KindRules FourZoneKindRules = new FourZoneRules();
    private static readonly KindRules SpectrumKindRules = new SpectrumRules();

    private abstract class KindRules
    {
        public abstract Dictionary<int, string> Modes();
        public abstract int ModeId { get; }
        public abstract void SetMode(int id);
        public abstract int Speeds { get; }
        public abstract bool UsesColor { get; }
        public abstract bool UsesSpeed { get; }
        public abstract bool SecondColor { get; }
        public abstract bool RandomColor { get; }
        // The keyboard keeps its effect, so start and resume do not write it.
        public abstract bool KeepsEffect { get; }
        public abstract bool Apply();
    }

    private sealed class FourZoneRules : KindRules
    {
        public override Dictionary<int, string> Modes() => new()
        {
            { (int)LenovoRgbMode.Static, Labels.Get("aura_static") },
            { (int)LenovoRgbMode.Breath, Labels.Get("lenovo_rgb_breath") },
            { (int)LenovoRgbMode.Wave, Labels.Get("lenovo_rgb_wave") },
            { (int)LenovoRgbMode.Smooth, Labels.Get("lenovo_rgb_smooth") },
        };

        public override int ModeId => (int)Mode;

        public override void SetMode(int id)
        {
            Mode = (LenovoRgbMode)id;
            Helpers.AppConfig.Set("lenovo_rgb_mode", id);
        }

        public override int Speeds => 4;
        public override bool UsesColor => Mode is LenovoRgbMode.Static or LenovoRgbMode.Breath;
        public override bool UsesSpeed => Mode != LenovoRgbMode.Static;
        public override bool SecondColor => UsesColor;
        public override bool RandomColor => false;
        public override bool KeepsEffect => false;
        public override bool Apply() => ApplyFourZone();
    }

    private sealed class SpectrumRules : KindRules
    {
        public override Dictionary<int, string> Modes()
        {
            var names = SpectrumNames();
            return SpectrumEffects(Layout()).ToDictionary(e => (int)e, e => names[e]);
        }

        public override int ModeId => (int)Effect;

        public override void SetMode(int id)
        {
            Effect = (LenovoSpectrumEffect)id;
            Helpers.AppConfig.Set("lenovo_spectrum_effect", id);
        }

        public override int Speeds => 3;
        public override bool UsesColor => SpectrumUsesColor(Effect);
        public override bool UsesSpeed => Effect != LenovoSpectrumEffect.Always;
        public override bool SecondColor => false;
        public override bool RandomColor => UsesColor;
        public override bool KeepsEffect => true;
        public override bool Apply() => ApplySpectrum();
    }

    public static int GetColorArgb() => unchecked((int)0xFF000000 | (ColorR << 16) | (ColorG << 8) | ColorB);
    public static int GetColor2Argb() => unchecked((int)0xFF000000 | (Color2R << 16) | (Color2G << 8) | Color2B);

    public static void SetColor(int argb)
    {
        ColorR = (byte)(argb >> 16);
        ColorG = (byte)(argb >> 8);
        ColorB = (byte)argb;
    }

    public static void SetColor2(int argb)
    {
        Color2R = (byte)(argb >> 16);
        Color2G = (byte)(argb >> 8);
        Color2B = (byte)argb;
    }

    //  detection 

    private static void Scan()
    {
        if (_scanned)
            return;
        _scanned = true;

        try
        {
            foreach (var dev in Directory.GetFiles("/dev", "hidraw*"))
            {
                int fd = open(dev, O_RDWR | O_NONBLOCK);
                if (fd < 0)
                    continue;
                try
                {
                    var info = new HidrawDevinfo();
                    if (ioctl(fd, HIDIOCGRAWINFO, ref info) != 0)
                        continue;
                    if ((ushort)info.vendor != IteVendorId)
                        continue;

                    ushort pid = (ushort)info.product;
                    var kind = FeatureReportLengths(ReadDescriptor(dev))
                        .Select(length => KindOf(pid, length))
                        .FirstOrDefault(k => k != LenovoRgbKind.None);
                    if (kind == LenovoRgbKind.Spectrum && !SpectrumCompatible((op, args) => FdQuery(fd, op, args)))
                    {
                        Helpers.Logger.WriteLine($"LenovoRgb: Spectrum keyboard at {dev} is not compatible");
                        kind = LenovoRgbKind.None;
                    }
                    if (kind != LenovoRgbKind.None)
                    {
                        _kind = kind;
                        _candidatePaths.Add(dev);
                        Helpers.Logger.WriteLine($"LenovoRgb: {kind} ITE keyboard at {dev} (PID 0x{pid:X4})");
                    }
                }
                finally
                {
                    close(fd);
                }
            }
        }
        catch (Exception ex)
        {
            Helpers.Logger.WriteLine($"LenovoRgb: scan failed: {ex.Message}");
        }
    }

    /// <summary>The compatibility query (op 0xD1) replies 0 in byte 4 (LLT
    /// SpectrumDeviceFactory).</summary>
    internal static bool SpectrumCompatible(Func<byte, byte[], byte[]?> query) =>
        query(0xD1, []) is { } reply && reply[4] == 0;

    /// <summary>Send [07 op C0 03 args] on an open hidraw fd and read the reply.</summary>
    private static byte[]? FdQuery(int fd, byte op, byte[] args)
    {
        var request = SpectrumRequest(op, args);
        if (ioctl(fd, Sfeature(request.Length), request) < 0)
            return null;
        var reply = new byte[SpectrumReportLength];
        reply[0] = 0x07;
        return ioctl(fd, Gfeature(reply.Length), reply) >= 0 ? reply : null;
    }

    private static byte[] ReadDescriptor(string dev)
    {
        try
        {
            return File.ReadAllBytes($"/sys/class/hidraw/{Path.GetFileName(dev)}/device/report_descriptor");
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>Keyboard kind from the PID and the feature report length (LLT rule).</summary>
    internal static LenovoRgbKind KindOf(ushort pid, int featureReportLength) => featureReportLength switch
    {
        SpectrumReportLength => LenovoRgbKind.Spectrum,
        FourZoneReportLength when (pid & 0xFF00) == 0xC900 => LenovoRgbKind.FourZone,
        _ => LenovoRgbKind.None,
    };

    /// <summary>Feature report length of each top-level collection with feature
    /// reports: the largest one in bytes plus the report ID byte, like Windows
    /// HIDP_CAPS.FeatureReportByteLength of that collection.</summary>
    internal static List<int> FeatureReportLengths(byte[] descriptor)
    {
        var lengths = new List<int>();
        var bits = new Dictionary<uint, long>();
        var stack = new Stack<(uint Size, uint Count, uint Id)>();
        uint size = 0, count = 0, id = 0;
        int depth = 0;
        int i = 0;
        while (i < descriptor.Length)
        {
            byte prefix = descriptor[i];
            if (prefix == 0xFE) // long item: data length in the next byte
            {
                i += 3 + (i + 1 < descriptor.Length ? descriptor[i + 1] : 0);
                continue;
            }
            int length = (prefix & 3) == 3 ? 4 : prefix & 3;
            uint data = 0;
            for (int b = 0; b < length && i + 1 + b < descriptor.Length; b++)
                data |= (uint)descriptor[i + 1 + b] << (8 * b);
            switch (prefix & 0xFC)
            {
                case 0x74: // Report Size
                    size = data;
                    break;
                case 0x84: // Report ID
                    id = data;
                    break;
                case 0x94: // Report Count
                    count = data;
                    break;
                case 0xA4: // Push
                    stack.Push((size, count, id));
                    break;
                case 0xB4 when stack.Count > 0: // Pop
                    (size, count, id) = stack.Pop();
                    break;
                case 0xB0: // Feature
                    bits[id] = bits.GetValueOrDefault(id) + (long)size * count;
                    break;
                case 0xA0: // Collection
                    depth++;
                    break;
                case 0xC0 when depth > 0: // End Collection
                    if (--depth == 0)
                        AddLength();
                    break;
            }
            i += 1 + length;
        }
        AddLength();
        return lengths;

        void AddLength()
        {
            if (bits.Count > 0)
                lengths.Add((int)Math.Min(int.MaxValue, (bits.Values.Max() + 7) / 8 + 1));
            bits.Clear();
        }
    }

    //  transport 

    private static bool SetFeature(byte[] report)
    {
        // Try the cached working node first, then every candidate.
        var paths = new List<string>();
        if (_workingPath != null)
            paths.Add(_workingPath);
        foreach (var p in _candidatePaths)
            if (!paths.Contains(p))
                paths.Add(p);

        foreach (var path in paths)
        {
            int fd = open(path, O_RDWR | O_NONBLOCK);
            if (fd < 0)
                continue;
            try
            {
                if (ioctl(fd, Sfeature(report.Length), report) >= 0)
                {
                    _workingPath = path;
                    return true;
                }
            }
            finally
            {
                close(fd);
            }
        }
        return false;
    }

    private static byte[]? GetFeature(byte reportId, int length)
    {
        var paths = _workingPath != null ? new[] { _workingPath } : _candidatePaths.ToArray();
        foreach (var path in paths)
        {
            int fd = open(path, O_RDWR | O_NONBLOCK);
            if (fd < 0)
                continue;
            try
            {
                var buf = new byte[length];
                buf[0] = reportId;
                if (ioctl(fd, Gfeature(length), buf) >= 0)
                    return buf;
            }
            finally
            {
                close(fd);
            }
        }
        return null;
    }

    //  apply 

    /// <summary>Apply the current mode or effect, speed, colors and (4-zone)
    /// brightness to the keyboard.</summary>
    public static bool Apply()
    {
        // One apply at a time: a Spectrum apply is several request/reply pairs.
        lock (_applyLock)
        {
            bool ok = Kind != LenovoRgbKind.None && Rules.Apply();
            _applyTested = true;
            _applyOk = ok;
            return ok;
        }
    }

    /// <summary>Send the saved state again after resume; a Spectrum keyboard
    /// keeps its effect (LLT).</summary>
    public static void Reapply()
    {
        if (!Rules.KeepsEffect)
            Apply();
    }

    /// <summary>Turn the backlight off (all-zero 4-zone packet / brightness 0).</summary>
    public static bool Off()
    {
        if (Kind == LenovoRgbKind.FourZone)
        {
            var report = new byte[33];
            report[0] = 0xCC;
            report[1] = 0x16;
            return SetFeature(report);
        }
        return SpectrumSetBrightness(0);
    }

    private static bool ApplyFourZone()
    {
        var report = new byte[33];
        report[0] = 0xCC;
        report[1] = 0x16;
        report[2] = (byte)Mode;
        report[3] = (byte)(UsesSpeed() ? Math.Clamp(Speed, 1, 4) : 0);
        report[4] = (byte)Math.Clamp(Brightness, 0, 2);

        // Static/breath honor zone colors; wave/smooth want 0xFFFFFF (LLT).
        byte r1 = ColorR, g1 = ColorG, b1 = ColorB;
        byte r2 = Color2R, g2 = Color2G, b2 = Color2B;
        if (!UsesColor())
        {
            r1 = g1 = b1 = 0xFF;
            r2 = g2 = b2 = 0xFF;
        }
        else if (r2 == 0 && g2 == 0 && b2 == 0)
        {
            // No second color picked: paint all zones with the first.
            r2 = r1;
            g2 = g1;
            b2 = b1;
        }

        // zone1+2 = color1, zone3+4 = color2
        report[5] = r1;
        report[6] = g1;
        report[7] = b1;
        report[8] = r1;
        report[9] = g1;
        report[10] = b1;
        report[11] = r2;
        report[12] = g2;
        report[13] = b2;
        report[14] = r2;
        report[15] = g2;
        report[16] = b2;

        if (Mode == LenovoRgbMode.Wave)
            report[18] = 1; // wave LTR

        bool ok = SetFeature(report);
        Helpers.Logger.WriteLine($"LenovoRgb: 4-zone apply mode={Mode} speed={Speed} brightness={Brightness} ({(ok ? "OK" : "FAILED")})");
        return ok;
    }

    //  Spectrum subset 

    private static bool ApplySpectrum()
    {
        var layout = Layout();
        ushort[] keys = layout == LenovoSpectrumLayout.PerKey ? SpectrumKeys() : [];
        if (layout == LenovoSpectrumLayout.PerKey && keys.Length == 0)
        {
            Helpers.Logger.WriteLine("LenovoRgb: Spectrum key map read failed");
            return false;
        }

        if (SpectrumGetProfile() is not { } profile)
        {
            Helpers.Logger.WriteLine("LenovoRgb: Spectrum profile read failed");
            return false;
        }

        (byte, byte, byte)? color = ColorR == 0 && ColorG == 0 && ColorB == 0 ? null : (ColorR, ColorG, ColorB);
        var report = SpectrumEffectReport(profile, Effect, Speed, color, keys, layout);

        // The effect leaves the brightness as it is, as in LLT.
        bool ok = SetFeature(report);
        Helpers.Logger.WriteLine($"LenovoRgb: Spectrum apply effect={Effect} ({(ok ? "OK" : "FAILED")})");
        return ok;
    }

    /// <summary>EffectChange (0xCB) report with one effect on <paramref name="keys"/>
    /// (LLT LENOVO_SPECTRUM_EFFECT_DESCRIPTION.ToBytes). A null color picks
    /// random colors; a 1-zone keyboard takes key 1, a 24-zone one keys 1-24.</summary>
    internal static byte[] SpectrumEffectReport(byte profile, LenovoSpectrumEffect effect, int speed,
        (byte R, byte G, byte B)? color, ushort[] keys, LenovoSpectrumLayout layout)
    {
        bool oneZone = layout == LenovoSpectrumLayout.OneZone;
        byte colorMode = !SpectrumUsesColor(effect) ? (byte)0 : color == null ? (byte)1 : (byte)2; // none, random, list
        var payload = new List<byte>
        {
            0x07, 0xCB, 0x00, 0x00,
            profile, 0x01, 0x01,
            0x01,             // effect number
            0x06, 0x01, (byte)effect,
            0x02, (byte)(effect == LenovoSpectrumEffect.Always ? 0 : Math.Clamp(speed, 1, 3)),
            0x03, (byte)(effect == LenovoSpectrumEffect.SpiralRainbow ? 1 : 0),   // clockwise
            // Direction: 1-zone left to right (4); waves bottom to top (1), the LLT default.
            0x04, (byte)(oneZone ? 4 : effect is LenovoSpectrumEffect.RainbowWave or LenovoSpectrumEffect.ColorWave ? 1 : 0),
            0x05, colorMode,
            0x06, 0x00,
        };
        if (color is { } c && colorMode == 2)
            payload.AddRange([0x01, c.R, c.G, c.B]);
        else
            payload.Add(0x00);

        // 24-zone: the 24 zone codes of the LLT 24-zone control, as the key map
        // can miss a zone. Ripples and Lighting cover only the keyboard keys
        // (codes below 0x100, LLT).
        ushort[] effectKeys = oneZone ? [1]
            : layout == LenovoSpectrumLayout.TwentyFourZone ? Enumerable.Range(1, 24).Select(k => (ushort)k).ToArray()
            : effect is LenovoSpectrumEffect.Ripples or LenovoSpectrumEffect.Lighting ? keys.Where(k => k < 0x100).ToArray()
            : keys;
        payload.Add((byte)effectKeys.Length);
        foreach (ushort key in effectKeys)
            payload.AddRange([(byte)key, (byte)(key >> 8)]);

        int length = payload.Count - 4;
        payload[2] = (byte)length;
        payload[3] = (byte)(length >> 8);

        var report = new byte[SpectrumReportLength];
        payload.CopyTo(report);
        return report;
    }

    /// <summary>Effects that take a color list (LLT SupportsColorMode).</summary>
    private static bool SpectrumUsesColor(LenovoSpectrumEffect effect) => effect is not
        (LenovoSpectrumEffect.SpiralRainbow or LenovoSpectrumEffect.RainbowWave or LenovoSpectrumEffect.Wave);

    /// <summary>Effects the keyboard shows, in UI order: the two effects of the
    /// LLT 1-zone control, else all but LLT GetHiddenEffectTypes.</summary>
    internal static IEnumerable<LenovoSpectrumEffect> SpectrumEffects(LenovoSpectrumLayout layout)
    {
        if (layout == LenovoSpectrumLayout.OneZone)
            return [LenovoSpectrumEffect.Always, LenovoSpectrumEffect.ColorPulse];
        LenovoSpectrumEffect[] hidden = layout == LenovoSpectrumLayout.TwentyFourZone
            ? [LenovoSpectrumEffect.Lighting, LenovoSpectrumEffect.Raining, LenovoSpectrumEffect.Ripples]
            : [];
        return SpectrumNames().Keys.Where(e => !hidden.Contains(e));
    }

    /// <summary>Layout by machine type and model (LLT Is24ZoneKeyboard, and
    /// Is1ZoneKeyboard without the WMI keyboard type: generation 10 or newer
    /// and not a 24-zone or per-key model).</summary>
    internal static LenovoSpectrumLayout SpectrumLayout(string machineType, string model)
    {
        if (TwentyFourZoneTypes.Contains(machineType))
            return LenovoSpectrumLayout.TwentyFourZone;
        if (!PerKeyTypes.Contains(machineType) && Generation(model) >= 10)
            return LenovoSpectrumLayout.OneZone;
        return LenovoSpectrumLayout.PerKey;
    }

    private static LenovoSpectrumLayout Layout() => SpectrumLayout(MachineType(), DmiModel());

    /// <summary>Model generation, for example 10 in "Legion 5 15IRX10" (LLT GetMachineGeneration).</summary>
    internal static int Generation(string model)
    {
        var platform = Regex.Match(model, @"(?<=[A-Z]{3})(?<gen>\d{1,2})", RegexOptions.IgnoreCase);
        if (platform.Success)
            return int.Parse(platform.Groups["gen"].Value);

        var g = Regex.Match(model, @"g(?<gen>\d+)", RegexOptions.IgnoreCase);
        if (g.Success)
            return int.Parse(g.Groups["gen"].Value);

        foreach (Match m in Regex.Matches(model, @"(?<!\d)\d{1,2}(?!\d)"))
        {
            int value = int.Parse(m.Value);
            if (value is < 14 or > 18)
                return value;
        }
        return 0;
    }

    // Machine type: first 4 characters of the DMI product_name ("83DX").
    private static string MachineType()
    {
        string name = Helpers.AppConfig.GetModel();
        return name.Length > 4 ? name[..4] : name;
    }

    // Model name: DMI product_version ("LOQ 15AHP9").
    private static string DmiModel() => Platform.Linux.SysfsHelper.ReadAttribute(
        Path.Combine(Platform.Linux.SysfsHelper.DmiId, "product_version")) ?? "";

    /// <summary>Send [07 op C0 03 args] and read the reply, null on failure.</summary>
    private static byte[]? SpectrumQuery(byte op, params byte[] args) =>
        SetFeature(SpectrumRequest(op, args)) ? GetFeature(0x07, SpectrumReportLength) : null;

    /// <summary>Spectrum request [07 op C0 03 args], zero-padded to 960 bytes.</summary>
    private static byte[] SpectrumRequest(byte op, params byte[] args)
    {
        var request = new byte[SpectrumReportLength];
        request[0] = 0x07;
        request[1] = op;
        request[2] = 0xC0;
        request[3] = 0x03;
        args.CopyTo(request, 4);
        return request;
    }

    /// <summary>Current Spectrum profile (op 0xCA), null on failure.</summary>
    private static byte? SpectrumGetProfile() => SpectrumQuery(0xCA)?[4];

    /// <summary>Take the effect the keyboard runs: the first effect of the
    /// current profile (op 0xCC), as the LLT controls show it. False when
    /// the read fails or the effect is not in the list.</summary>
    private static bool LoadSpectrumEffect()
    {
        lock (_applyLock)
        {
            if (SpectrumGetProfile() is not { } profile || SpectrumQuery(0xCC, profile) is not { } reply
                || FirstSpectrumEffect(reply) is not { } current || !GetModes().ContainsKey((int)current.Effect))
                return false;
            Effect = current.Effect;
            if (current.Speed is >= 1 and <= 3)
                Speed = current.Speed;
            if (SpectrumUsesColor(current.Effect))
                SetColor(current.Color is { } c ? c.R << 16 | c.G << 8 | c.B : 0);
            Helpers.Logger.WriteLine($"LenovoRgb: Spectrum profile {profile} runs {Effect}");
            return true;
        }
    }

    /// <summary>Take the effect a Spectrum keyboard runs again, as LLT does
    /// each time its page shows. False on a 4-zone keyboard or when no
    /// effect is taken.</summary>
    public static bool Reload() => Rules.KeepsEffect && LoadSpectrumEffect();

    /// <summary>Effect, speed and color of the first effect in a profile
    /// description (op 0xCC reply, LLT FromBytes), null when there is none.
    /// The random color mode gives a null color.</summary>
    internal static (LenovoSpectrumEffect Effect, int Speed, (byte R, byte G, byte B)? Color)? FirstSpectrumEffect(byte[] description)
    {
        if (description[7] == 0)
            return null;
        (byte, byte, byte)? color = description[18] == 2 && description[21] > 0
            ? (description[22], description[23], description[24])
            : null;
        return ((LenovoSpectrumEffect)description[10], description[12], color);
    }

    private static ushort[] SpectrumKeys()
    {
        if (_spectrumKeys is not { Length: > 0 })
            _spectrumKeys = ReadEffectKeys(SpectrumQuery, AlternativeFullTypes.Contains(MachineType()));
        return _spectrumKeys;
    }

    /// <summary>Key codes a whole-keyboard effect takes: the distinct non-zero
    /// codes of the key map (LLT GetKeyMapAsync: key count 0xC4, one key page
    /// per row 0xC5, then the secondary page), and on a full 22x9 map without
    /// the alternative layout the rear lights 1001-1018 the LLT rear zone
    /// adds. Empty when a read fails.</summary>
    internal static ushort[] ReadEffectKeys(Func<byte, byte[], byte[]?> query, bool alternativeFull)
    {
        var count = query(0xC4, [7]);
        if (count == null)
            return [];
        int height = count[5], width = Math.Min((int)count[6], 32);
        var keys = new List<ushort>();
        for (int y = 0; y <= height; y++)
        {
            var page = query(0xC5, y < height ? [7, (byte)y] : [8, 0]);
            if (page == null)
                return [];
            // Items from byte 6: index, key code LE.
            for (int x = 0; x < width; x++)
            {
                ushort code = (ushort)(page[7 + 3 * x] | page[8 + 3 * x] << 8);
                if (code > 0 && !keys.Contains(code))
                    keys.Add(code);
            }
        }
        if (width == 22 && height == 9 && !alternativeFull)
        {
            foreach (int code in Enumerable.Range(1001, 18))
                if (!keys.Contains((ushort)code))
                    keys.Add((ushort)code);
        }
        return keys.ToArray();
    }

    /// <summary>Spectrum brightness 0-9 (op 0xCE).</summary>
    public static bool SpectrumSetBrightness(int level) =>
        SetFeature(SpectrumRequest(0xCE, (byte)Math.Clamp(level, 0, 9)));

    /// <summary>Load persisted state on startup, then apply it (4-zone) or
    /// take the effect the keyboard runs (Spectrum).</summary>
    public static void Init()
    {
        if (!IsAvailable())
            return;

        Mode = (LenovoRgbMode)Helpers.AppConfig.Get("lenovo_rgb_mode", (int)LenovoRgbMode.Static);
        Effect = (LenovoSpectrumEffect)Helpers.AppConfig.Get("lenovo_spectrum_effect", (int)LenovoSpectrumEffect.Always);
        if (!GetModes().ContainsKey(ModeId))
        {
            // A saved mode this keyboard hides falls back to the first one.
            Mode = LenovoRgbMode.Static;
            Effect = LenovoSpectrumEffect.Always;
        }
        Speed = Math.Clamp(Helpers.AppConfig.Get("lenovo_rgb_speed", 2), 1, GetSpeeds().Count);
        Brightness = Helpers.AppConfig.Get("lenovo_rgb_brightness", 2);
        SetColor(Helpers.AppConfig.Get("lenovo_rgb_color", unchecked((int)0xFFFFFFFF)));
        SetColor2(Helpers.AppConfig.Get("lenovo_rgb_color2", 0));

        if (Rules.KeepsEffect)
            LoadSpectrumEffect();
        else
            Apply();
    }
}
