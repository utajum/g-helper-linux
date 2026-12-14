namespace GHelper.Linux.Platform.Linux;

/// <summary>
/// Soft volume for ASUS laptops with a Realtek codec and Cirrus CS35L56
/// amps (Zephyrus G14 GA403, G16 GU605 and GA605). The volume slider moves the
/// codec Master control, but the woofer amps keep their own level, so lowering
/// the volume makes the sound muffled instead of quieter. The fix turns on
/// software volume (WirePlumber api.alsa.soft-mixer) for the laptop card, so
/// PipeWire scales the samples and every speaker follows the slider. It also
/// turns off PipeWire's mixer path selection, which would mute the speaker
/// controls on a port change, keeps the codec controls at 0 dB and on, and
/// lets the kernel auto-mute switch between speakers and headphones.
/// </summary>
public static class Cs35l56SoftVolume
{
    public const string ConfigKey = "speaker_soft_volume";
    private const string RuleName = "51-ghelper-speaker-volume";

    // Codec playback controls held at 0 dB and on. Bass Speaker has only a switch.
    private static readonly string[] CodecVolumes = ["Master", "Speaker", "Headphone"];
    private static readonly string[] CodecSwitches = ["Master", "Speaker", "Headphone", "Bass Speaker"];

    private static readonly string[] FirmwareDirs =
        ["/lib/firmware/cirrus", "/usr/lib/firmware/cirrus", "/lib/firmware/updates/cirrus"];

    /// <summary>The laptop sound card the fix applies to.</summary>
    /// <param name="Index">ALSA card number.</param>
    /// <param name="BusPath">PipeWire device.bus-path, for example "pci-0000:65:00.6".</param>
    /// <param name="SubsystemId">Codec subsystem ID, for example "10431e83".</param>
    /// <param name="WooferFollowsVolume">Kernel routes the bass pin to the main DAC; null when unknown.</param>
    public sealed record Card(int Index, string BusPath, string SubsystemId, bool? WooferFollowsVolume);

    /// <summary>The Realtek card with bound CS35L56 amps on an ASUS laptop, or null.</summary>
    public static Card? Detect()
    {
        if (!Helpers.AppConfig.IsAsusDevice() || !HasBoundCs35l56())
            return null;
        try
        {
            string asound = SysfsHelper.HostPath("/proc/asound");
            if (!Directory.Exists(asound))
                return null;
            foreach (var dir in Directory.GetDirectories(asound, "card*"))
            {
                if (!int.TryParse(Path.GetFileName(dir)[4..], out int index))
                    continue;
                string codec = Path.Combine(dir, "codec#0");
                if (!File.Exists(codec))
                    continue;
                string text = File.ReadAllText(codec);
                if (!IsRealtekCodec(text))
                    continue;
                string? ssid = SubsystemId(text);
                string? bus = BusPath(index);
                if (ssid == null || bus == null)
                    continue;
                return new Card(index, bus, ssid, WooferFollowsVolume(text));
            }
        }
        catch (Exception ex)
        {
            Helpers.Logger.WriteLine($"Cs35l56SoftVolume: detect failed: {ex.Message}");
        }
        return null;
    }

    /// <summary>True when the Cirrus firmware folder has amp files for this card.</summary>
    public static bool HasAmpFirmware(Card card)
    {
        // The kernel looks in firmware_class.path first; NixOS keeps its firmware there.
        string? custom = SysfsHelper.ReadAttributeSilent(SysfsHelper.HostPath("/sys/module/firmware_class/parameters/path"));
        foreach (var dir in string.IsNullOrEmpty(custom) ? FirmwareDirs : FirmwareDirs.Prepend(custom + "/cirrus"))
        {
            string path = SysfsHelper.HostPath(dir);
            if (!Directory.Exists(path))
                continue;
            foreach (var file in Directory.EnumerateFiles(path))
                if (IsAmpFirmwareFile(Path.GetFileName(file), card.SubsystemId))
                    return true;
        }
        return false;
    }

    private static readonly object Gate = new();

    /// <summary>Writes the rule for the detected card when the setting is on,
    /// else removes it. Blocks while WirePlumber restarts. One call at a time,
    /// so the last toggle wins.</summary>
    public static void Sync()
    {
        lock (Gate)
        {
            if (!Helpers.AppConfig.Is(ConfigKey))
                Remove();
            else if (Detect() is { } card)
                Apply(card);
        }
    }

    /// <summary>Writes the rule when it changed, restarts WirePlumber then, and sets the codec levels.</summary>
    private static void Apply(Card card)
    {
        bool lua = UsesLuaConfig(SysfsHelper.RunCommandWithTimeout("wireplumber", ["--version"], 3000) ?? "");
        string path = lua ? LuaPath : ConfPath;
        string content = lua ? RuleLua(card.BusPath) : RuleConf(card.BusPath);
        bool changed = false;
        try
        {
            if (!File.Exists(path) || File.ReadAllText(path) != content)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content);
                changed = true;
            }
            changed |= DeleteFile(lua ? ConfPath : LuaPath);
        }
        catch (Exception ex)
        {
            Helpers.Logger.WriteLine($"Cs35l56SoftVolume: cannot write {path}: {ex.Message}");
            return;
        }
        if (changed)
        {
            Helpers.Logger.WriteLine($"Cs35l56SoftVolume: soft volume on for {card.BusPath}");
            RestartWirePlumber();
        }
        SetCodecLevels(card.Index);
    }

    /// <summary>Removes the rule and restarts WirePlumber when a rule was there.</summary>
    private static void Remove()
    {
        bool removed = DeleteFile(ConfPath) | DeleteFile(LuaPath);
        if (!removed)
            return;
        Helpers.Logger.WriteLine("Cs35l56SoftVolume: soft volume off");
        RestartWirePlumber();
    }

    /// <summary>Puts the codec controls at 0 dB and on, and turns on the kernel
    /// auto-mute. PipeWire no longer moves them.</summary>
    private static void SetCodecLevels(int card)
    {
        if (!HasAmixer())
        {
            Helpers.Logger.WriteLine("Cs35l56SoftVolume: amixer not found, codec levels not set");
            return;
        }
        string c = card.ToString(System.Globalization.CultureInfo.InvariantCulture);
        SysfsHelper.RunCommandWithTimeout("amixer", ["-q", "-c", c, "sset", "Auto-Mute Mode", "Enabled"], 3000);
        foreach (var name in CodecSwitches)
            SysfsHelper.RunCommandWithTimeout("amixer", ["-q", "-c", c, "sset", name, "unmute"], 3000);
        foreach (var name in CodecVolumes)
            SysfsHelper.RunCommandWithTimeout("amixer", ["-q", "-c", c, "sset", name, "0dB"], 3000);
    }

    private static string ConfigHome =>
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    private static string ConfPath =>
        Path.Combine(ConfigHome, "wireplumber", "wireplumber.conf.d", RuleName + ".conf");

    private static string LuaPath =>
        Path.Combine(ConfigHome, "wireplumber", "main.lua.d", RuleName + ".lua");

    /// <summary>True when amixer (alsa-utils), which sets the codec levels, is on PATH.</summary>
    public static bool HasAmixer() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':')
            .Any(dir => dir.Length > 0 && File.Exists(Path.Combine(dir, "amixer")));

    /// <summary>The rule file on disk, or null.</summary>
    public static string? RuleFile() =>
        File.Exists(ConfPath) ? ConfPath : File.Exists(LuaPath) ? LuaPath : null;

    private static bool DeleteFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return false;
            File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            Helpers.Logger.WriteLine($"Cs35l56SoftVolume: cannot remove {path}: {ex.Message}");
            return false;
        }
    }

    private static void RestartWirePlumber()
    {
        SysfsHelper.RunCommandWithTimeout("systemctl", ["--user", "restart", "wireplumber.service"], 10000);
        Thread.Sleep(1000);
    }

    private static bool HasBoundCs35l56()
    {
        foreach (var bus in new[] { "/sys/bus/i2c/devices", "/sys/bus/spi/devices" })
        {
            string path = SysfsHelper.HostPath(bus);
            if (!Directory.Exists(path))
                continue;
            foreach (var dev in Directory.GetFileSystemEntries(path))
                if (Path.GetFileName(dev).Contains("cs35l56-hda", StringComparison.Ordinal)
                    && Path.Exists(Path.Combine(dev, "driver")))
                    return true;
        }
        return false;
    }

    // PipeWire device.bus-path is the udev ID_PATH of the card. Without udevadm,
    // a card on a PCI device gives "pci-" plus its PCI address.
    private static string? BusPath(int card)
    {
        string? udev = IdPath(SysfsHelper.RunCommandWithTimeout("udevadm",
            ["info", "--query=property", $"--path=/class/sound/card{card}"], 3000) ?? "");
        if (udev != null)
            return udev;
        try
        {
            var dev = new DirectoryInfo(SysfsHelper.HostPath($"/sys/class/sound/card{card}/device"));
            string? target = dev.ResolveLinkTarget(returnFinalTarget: true)?.Name ?? (dev.Exists ? dev.Name : null);
            return target != null && target.Contains(':') ? "pci-" + target : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>ID_PATH from "udevadm info --query=property" output, or null.</summary>
    internal static string? IdPath(string udevProperties)
    {
        foreach (var line in udevProperties.Split('\n'))
            if (line.StartsWith("ID_PATH=", StringComparison.Ordinal) && line.Length > "ID_PATH=".Length)
                return line["ID_PATH=".Length..].Trim();
        return null;
    }

    internal static bool IsRealtekCodec(string codecText) =>
        codecText.StartsWith("Codec: Realtek ", StringComparison.Ordinal);

    internal static string? SubsystemId(string codecText)
    {
        foreach (var line in codecText.Split('\n'))
            if (line.StartsWith("Subsystem Id: 0x", StringComparison.Ordinal))
                return line["Subsystem Id: 0x".Length..].Trim().ToLowerInvariant();
        return null;
    }

    /// <summary>
    /// True when the bass speaker pin (0x17) uses the DAC of the main speaker
    /// pin (0x14), so the codec volume reaches both (the kernel
    /// speaker2_to_dac1 fixup). Null when the codec has no bass speaker pin.
    /// </summary>
    internal static bool? WooferFollowsVolume(string codecText)
    {
        var nodes = ParseNodes(codecText);
        if (!nodes.TryGetValue(0x17, out var bass) || !bass.Speaker)
            return null;
        if (!nodes.TryGetValue(0x14, out var main) || !main.Speaker || main.Dac == null || bass.Dac == null)
            return null;
        return main.Dac == bass.Dac;
    }

    private sealed record Pin(bool Speaker, int? Dac);

    // Pin nodes: Speaker from "Pin Default", Dac from the connection list.
    // An "In-driver Connection" list replaces the hardware one; else the
    // selected entry (marked '*') or the only entry is the DAC.
    private static Dictionary<int, Pin> ParseNodes(string codecText)
    {
        var result = new Dictionary<int, Pin>();
        var lines = codecText.Split('\n');
        int node = -1;
        bool speaker = false;
        int? dac = null, driverDac = null;

        void Flush()
        {
            if (node >= 0)
                result[node] = new Pin(speaker, driverDac ?? dac);
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.StartsWith("Node 0x", StringComparison.Ordinal))
            {
                Flush();
                node = Convert.ToInt32(line.Substring(7, 2), 16);
                speaker = false;
                dac = driverDac = null;
            }
            else if (node < 0)
                continue;
            else if (line.StartsWith("Pin Default ", StringComparison.Ordinal))
                speaker = line.Contains("] Speaker at Int", StringComparison.Ordinal);
            else if ((line.StartsWith("Connection: ", StringComparison.Ordinal)
                      || line.StartsWith("In-driver Connection: ", StringComparison.Ordinal))
                     && i + 1 < lines.Length)
            {
                int? pick = PickConnection(lines[i + 1]);
                if (line.StartsWith("In-driver", StringComparison.Ordinal))
                    driverDac = pick;
                else
                    dac = pick;
            }
        }
        Flush();
        return result;
    }

    private static int? PickConnection(string line)
    {
        var items = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string? pick = items.Length == 1 ? items[0] : items.FirstOrDefault(x => x.EndsWith('*'));
        if (pick == null || !pick.StartsWith("0x", StringComparison.Ordinal))
            return null;
        return Convert.ToInt32(pick.TrimEnd('*')[2..], 16);
    }

    /// <summary>Amp firmware file of this subsystem ID, for example "cs35l56-b0-dsp1-misc-10431e83-spkid1-amp1.bin".</summary>
    internal static bool IsAmpFirmwareFile(string fileName, string subsystemId) =>
        fileName.StartsWith("cs35l56", StringComparison.OrdinalIgnoreCase)
        && fileName.Contains("-" + subsystemId + "-", StringComparison.OrdinalIgnoreCase)
        && fileName.Contains(".bin", StringComparison.OrdinalIgnoreCase);

    /// <summary>WirePlumber 0.4 reads Lua rules; 0.5 and later read SPA-JSON.</summary>
    internal static bool UsesLuaConfig(string versionOutput) =>
        versionOutput.Contains("libwireplumber 0.4.", StringComparison.Ordinal);

    internal static string RuleConf(string busPath) => $$"""
        # G-Helper CS35L56 soft volume: software volume for the laptop speakers.
        monitor.alsa.rules = [
          {
            matches = [ { device.bus-path = "{{busPath}}" } ]
            actions = { update-props = { api.alsa.soft-mixer = true, api.alsa.disable-mixer-path = true } }
          }
        ]

        """;

    internal static string RuleLua(string busPath) => $$"""
        -- G-Helper CS35L56 soft volume: software volume for the laptop speakers.
        table.insert(alsa_monitor.rules, {
          matches = { { { "device.bus-path", "equals", "{{busPath}}" } } },
          apply_properties = { ["api.alsa.soft-mixer"] = true, ["api.alsa.disable-mixer-path"] = true },
        })

        """;
}
