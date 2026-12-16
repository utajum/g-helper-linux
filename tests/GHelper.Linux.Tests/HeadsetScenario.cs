// One script of calls on an ASUS headset model, with a fake HID transport.
// headset-golden.txt holds its text for every model.

using System.Drawing;
using System.Reflection;
using System.Text;
using GHelper.Linux.AnimeMatrix.Communication;
using GHelper.Linux.AnimeMatrix.Communication.Platform;
using GHelper.Linux.Helpers;
using GHelper.Linux.Peripherals.Headset;

namespace GHelper.Linux.Tests;

public static class HeadsetScenario
{
    /// <summary>Every model class: concrete subclasses of AsusHeadset, by class name.</summary>
    public static List<Type> Models(Assembly assembly) => assembly.GetTypes()
        .Where(t => t.IsSubclassOf(typeof(AsusHeadset)) && !t.IsAbstract)
        .OrderBy(t => t.Name, StringComparer.Ordinal)
        .ToList();

    /// <summary>The golden text of one model: capabilities, then packets and state per step.</summary>
    public static string Run(Type model)
    {
        ResetConfig(model.Name);
        var sb = new StringBuilder();
        sb.Append('[').Append(model.Name).Append("]\n");
        var hs = (AsusHeadset)Activator.CreateInstance(model)!;
        UseFakeUsb(hs, sb);

        Step(sb, "caps", () => Caps(sb, hs));
        Step(sb, "sync", () => hs.SynchronizeDevice());
        Step(sb, "state", () => State(sb, hs));

        Step(sb, "lighting static", () => hs.SetLighting(HeadsetLightingMode.Static, 50, Color.FromArgb(10, 20, 30)));
        foreach (var mode in hs.SupportedLightingModes().Where(m => m is not HeadsetLightingMode.Static and not HeadsetLightingMode.Music))
            Step(sb, "lighting " + mode, () => hs.SetLighting(mode, 60, Color.FromArgb(200, 100, 50)));
        Step(sb, "lighting off", () => hs.SetLighting(HeadsetLightingMode.Off, 60, Color.FromArgb(200, 100, 50)));
        Step(sb, "lighting on", () => hs.SetLighting(HeadsetLightingMode.Static, 70, Color.FromArgb(1, 2, 3)));
        if (hs.SupportedLightingModes().Contains(HeadsetLightingMode.Music))
        {
            Step(sb, "music on", () => hs.SetLighting(HeadsetLightingMode.Music, 70, Color.FromArgb(1, 2, 3)));
            Step(sb, "music off", () => hs.SetLighting(HeadsetLightingMode.Static, 70, Color.FromArgb(1, 2, 3)));
        }
        Step(sb, "aura sync", () =>
        {
            AppConfig.Set("aura_mode", 1);
            AppConfig.Set("aura_color", Color.FromArgb(0, 255, 0).ToArgb());
            sb.Append("synced ").Append(hs.SyncFromLaptopAura()).Append('\n');
        });
        Step(sb, "equalizer", () =>
        {
            hs.SetEqualizer(true);
            hs.SetEqualizerBand(3, 7);
            var gains = hs.EqualizerPresets[1].Gains;
            hs.SetEqualizerGains(gains);
            hs.SaveCustomPreset(1, gains);
            sb.Append("custom ").Append(string.Join(",", hs.GetCustomPreset(1))).Append(" empty ").Append(string.Join(",", hs.GetCustomPreset(2))).Append('\n');
        });
        Step(sb, "sidetone", () => hs.SetSidetone(true, 5));
        Step(sb, "noise", () =>
        {
            hs.SetNoiseReduction(true, 1);
            hs.SetNoiseReduction(false, 0);
        });
        Step(sb, "microphone", () => hs.SetMicrophoneType(1));
        Step(sb, "voice prompt", () => hs.SetVoicePrompt(2));
        Step(sb, "anc", () =>
        {
            hs.SetAnc(1);
            hs.SetAncLevel(true, 2);
            hs.SetAnc(0);
            hs.SetAnc(1);
        });
        Step(sb, "dirac", () => hs.SetDirac(true));
        Step(sb, "energy", () => hs.SetEnergySettings(20, 10));
        Step(sb, "reset", () => hs.ResetToDefaults());
        Step(sb, "state", () => State(sb, hs));
        return sb.ToString();
    }

    // The settings each model keeps in the config, and the laptop lighting it follows.
    private static void ResetConfig(string model)
    {
        foreach (var what in new[] { "mode", "color", "nc", "mic", "music", "eq1", "eq2", "eq3" })
            AppConfig.Remove($"headset_{what}_{model}");
        AppConfig.Remove("aura_mode");
        AppConfig.Remove("aura_color");
    }

    private static void Step(StringBuilder sb, string name, Action action)
    {
        sb.Append("# ").Append(name).Append('\n');
        try
        {
            action();
        }
        catch (Exception ex)
        {
            sb.Append("! ").Append(ex.GetType().Name).Append('\n');
        }
    }

    private static void Caps(StringBuilder sb, AsusHeadset h)
    {
        void Cap(string name, object? value) => sb.Append(name).Append('=').Append(value).Append('\n');
        Cap("name", h.GetDisplayName());
        Cap("ids", $"{h.VendorID():X4}:{h.ProductID():X4}");
        Cap("packet", h.USBPacketSize() + " page " + h.UsagePage().ToString("X4") + " timeout " + h.USBTimeout());
        Cap("battery", $"{h.HasBattery()} power {h.HasPowerSettings()} low {h.HasLowBatteryWarning()} sleep {string.Join(",", h.SleepTimers())}");
        Cap("rgb", $"{h.HasRGB()} brightness {h.HasBrightness()} modes {string.Join(",", h.SupportedLightingModes())}");
        Cap("equalizer", $"{h.HasEqualizer()} max {h.MaxEqualizerGain()}");
        Cap("presets", string.Join(" | ", h.EqualizerPresets.Select(p => p.Name + " " + string.Join(",", p.Gains))));
        Cap("sidetone", $"{h.HasSidetone()} max {h.MaxSidetone()}");
        Cap("noise", $"{h.HasNoiseReduction()} level {h.HasNoiseReductionLevel()} mic {h.HasMicrophoneType()}");
        Cap("voice", h.HasVoicePrompt());
        Cap("anc", $"{h.HasAnc()} dirac {h.HasDirac()} reset {h.HasReset()}");
    }

    private static void State(StringBuilder sb, AsusHeadset h)
    {
        sb.Append($"ready={h.IsDeviceReady} battery={h.Battery} charging={h.Charging} text={h.BatteryText()}\n");
        sb.Append($"lighting={h.LightingMode} {h.Brightness} {h.LightingColor.R:X2}{h.LightingColor.G:X2}{h.LightingColor.B:X2}\n");
        sb.Append($"equalizer={h.EqualizerEnabled} {string.Join(",", h.EqualizerGains)}\n");
        sb.Append($"sidetone={h.SidetoneEnabled} {h.Sidetone} noise={h.NoiseReductionEnabled} {h.NoiseReduction} mic={h.MicrophoneType} voice={h.VoicePrompt}\n");
        sb.Append($"anc={h.AncMode} {h.AncLevel} {h.AdaptiveAnc} dirac={h.Dirac} sleep={h.SleepTimer} low={h.LowBatteryWarning}\n");
    }

    private static string Hex(byte[] data)
    {
        string hex = Convert.ToHexString(data);
        while (hex.EndsWith("00", StringComparison.Ordinal))
            hex = hex[..^2];
        return hex;
    }

    /// <summary>Connects a headset to the fake HID transport; packets go to the log.</summary>
    public static void UseFakeUsb(AsusHeadset hs, StringBuilder log) =>
        typeof(Device).GetField("_usbProvider", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(hs, new FakeUsb(log));

    /// <summary>
    /// Records each write. A read echoes the first 5 bytes of the last write, then fixed
    /// answers by command (the battery at 77%, lighting on, and so on), else 1..3.
    /// </summary>
    private sealed class FakeUsb : UsbProvider
    {
        private readonly StringBuilder _log;
        private byte[] _last = [];

        public FakeUsb(StringBuilder log) : base(0x0B05, 0) => _log = log;

        public override void Write(byte[] data)
        {
            _last = (byte[])data.Clone();
            _log.Append("w ").Append(Hex(data)).Append('\n');
        }

        public override void Read(byte[] data)
        {
            for (int i = 0; i < data.Length; i++)
                data[i] = i < 5 && i < _last.Length ? _last[i] : (byte)(1 + i % 3);
            if (_last.Length < 3)
                return;
            switch (_last[1], _last[2])
            {
                case (0x12, 0x07): data[5] = 5; data[6] = 77; data[7] = 20; data[8] = 1; break;
                case (0x12, 0x08): data[5] = 1; break;
                case (0x12, 0x13): data[5] = 1; break;
                case (0x12, 0x03): data[5] = 1; data[6] = 100; data[7] = 255; data[8] = 0; data[9] = 0; break;
                case (0x12, 0x21): data[5] = 1; Array.Fill(data, (byte)12, 6, 10); break;
                case (0x12, 0x24): data[5] = 1; break;
                case (0x12, 0x19): data[5] = 10; break;
                case (0x12, 0x28): data[5] = 1; break;
                case (0x41, 0x20): data[5] = 1; data[6] = 1; break;
            }
        }

        public override void Set(byte[] data)
        {
            _last = (byte[])data.Clone();
            _log.Append("set ").Append(Hex(data)).Append('\n');
        }

        // Strix Go 2.4 reads its state with a feature report: 4000 mV, charging, 10 min.
        public override byte[] Get(byte[] data)
        {
            _log.Append("get ").Append(Hex(data)).Append('\n');
            var answer = (byte[])data.Clone();
            if (answer.Length > 22)
            {
                answer[1] = 0x1B;
                answer[9] = 0x0A;
                answer[11] = 0xA0;
                answer[12] = 0x0F;
                answer[21] = 0x58;
                answer[22] = 0x02;
            }
            return answer;
        }

        public override void Dispose() { }
    }
}
