// CS35L56 soft volume: codec parsing, firmware file names and WirePlumber rules.

using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Tests;

public static class Cs35l56SoftVolumeTests
{
    // ProArt P16 H7606W (ALC285 + 2x CS35L56, SSID 1043:1e63) from Launchpad
    // bug 2168588, trimmed. The kernel speaker2_to_dac1 fixup is active.
    internal static readonly string H7606wFixup = string.Join("\n",
        "Codec: Realtek ALC285",
        "Vendor Id: 0x10ec0285",
        "Subsystem Id: 0x10431e63",
        "Node 0x02 [Audio Output] wcaps 0x41d: Stereo Amp-Out",
        "  Control: name=\"Speaker Playback Volume\", index=0, device=0",
        "Node 0x03 [Audio Output] wcaps 0x41d: Stereo Amp-Out",
        "  Control: name=\"Headphone Playback Volume\", index=0, device=0",
        "Node 0x06 [Audio Output] wcaps 0x411: Stereo",
        "Node 0x14 [Pin Complex] wcaps 0x40058d: Stereo Amp-Out",
        "  Control: name=\"Speaker Playback Switch\", index=0, device=0",
        "  Pin Default 0x90170110: [Fixed] Speaker at Int N/A",
        "  Connection: 1",
        "     0x02",
        "Node 0x17 [Pin Complex] wcaps 0x40058d: Stereo Amp-Out",
        "  Control: name=\"Bass Speaker Playback Switch\", index=0, device=0",
        "  Pin Default 0x90170120: [Fixed] Speaker at Int N/A",
        "  Connection: 3",
        "     0x02* 0x03 0x06",
        "  In-driver Connection: 1",
        "     0x02",
        "");

    // The same codec without the fixup: the bass pin sits on DAC 0x06, which
    // has no volume control, so the woofers keep their level.
    internal static readonly string H7606wNoFixup = H7606wFixup
        .Replace("     0x02* 0x03 0x06\n  In-driver Connection: 1\n     0x02\n", "     0x02 0x03 0x06*\n");

    // ROG Strix G16 G614JVR (ALC294 + 2x CS35L41, SSID 1043:1b93), trimmed:
    // one internal speaker pin, no bass pin.
    internal static readonly string G614jvr = string.Join("\n",
        "Codec: Realtek ALC294",
        "Vendor Id: 0x10ec0294",
        "Subsystem Id: 0x10431b93",
        "Node 0x02 [Audio Output] wcaps 0x41d: Stereo Amp-Out",
        "  Control: name=\"Headphone Playback Volume\", index=0, device=0",
        "Node 0x03 [Audio Output] wcaps 0x41d: Stereo Amp-Out",
        "  Control: name=\"Speaker Playback Volume\", index=0, device=0",
        "Node 0x14 [Pin Complex] wcaps 0x40058d: Stereo Amp-Out",
        "  Pin Default 0x411111f0: [N/A] Speaker at Ext Rear",
        "  Connection: 1",
        "     0x02",
        "Node 0x17 [Pin Complex] wcaps 0x40058d: Stereo Amp-Out",
        "  Control: name=\"Speaker Playback Switch\", index=0, device=0",
        "  Pin Default 0x90170110: [Fixed] Speaker at Int N/A",
        "  Connection: 3",
        "     0x02 0x03* 0x06",
        "");

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- CS35L56 soft volume ---");

        Harness.Scenario("Cs35l56SoftVolume_CodecHeader", _ =>
        {
            Harness.Assert(Cs35l56SoftVolume.IsRealtekCodec(H7606wFixup), "ALC285 is Realtek");
            Harness.Assert(!Cs35l56SoftVolume.IsRealtekCodec("Codec: Nvidia GPU a7 HDMI/DP\n"), "NVIDIA HDMI is not");
            Harness.AssertEqual("10431e63", Cs35l56SoftVolume.SubsystemId(H7606wFixup), "subsystem id");
            Harness.AssertEqual<string?>(null, Cs35l56SoftVolume.SubsystemId("Codec: Realtek ALC285\n"), "no subsystem id");
        });

        Harness.Scenario("Cs35l56SoftVolume_BusPath", _ =>
        {
            Harness.AssertEqual<string?>("pci-0000:65:00.6",
                Cs35l56SoftVolume.IdPath("DEVPATH=/devices/pci0000:00/0000:00:08.1/0000:65:00.6/sound/card1\nID_PATH=pci-0000:65:00.6\nID_PATH_TAG=pci-0000_65_00_6\n"),
                "HDA card on a PCI device");
            Harness.AssertEqual<string?>("pci-0000:00:1f.3-platform-skl_hda_dsp_generic",
                Cs35l56SoftVolume.IdPath("ID_PATH=pci-0000:00:1f.3-platform-skl_hda_dsp_generic\nSOUND_INITIALIZED=1\n"),
                "SOF card on a platform device");
            Harness.AssertEqual<string?>(null, Cs35l56SoftVolume.IdPath(""), "no udevadm");
            Harness.AssertEqual<string?>(null, Cs35l56SoftVolume.IdPath("ID_PATH_TAG=pci-0000_65_00_6\nID_PATH=\n"), "empty ID_PATH");
        });

        Harness.Scenario("Cs35l56SoftVolume_WooferRoute", _ =>
        {
            Harness.AssertEqual<bool?>(true, Cs35l56SoftVolume.WooferFollowsVolume(H7606wFixup), "fixup routes 0x17 to 0x02");
            Harness.AssertEqual<bool?>(false, Cs35l56SoftVolume.WooferFollowsVolume(H7606wNoFixup), "0x17 on its own DAC");
            Harness.AssertEqual<bool?>(null, Cs35l56SoftVolume.WooferFollowsVolume(G614jvr), "no bass pin");
        });

        Harness.Scenario("Cs35l56SoftVolume_FirmwareFiles", _ =>
        {
            Harness.Assert(Cs35l56SoftVolume.IsAmpFirmwareFile("cs35l56-b0-dsp1-misc-10431e83-spkid1-amp1.bin.zst", "10431e83"), "tuning of this ssid");
            Harness.Assert(Cs35l56SoftVolume.IsAmpFirmwareFile("cs35l56-b0-dsp1-misc-10431E83-amp2.bin", "10431e83"), "upper-case ssid");
            Harness.Assert(!Cs35l56SoftVolume.IsAmpFirmwareFile("cs35l56-b0-dsp1-misc-10431e83-spkid1.wmfw", "10431e83"), "wmfw alone is not the tuning");
            Harness.Assert(!Cs35l56SoftVolume.IsAmpFirmwareFile("cs35l56-b0-dsp1-misc-10431e830-amp1.bin", "10431e83"), "longer id");
            Harness.Assert(!Cs35l56SoftVolume.IsAmpFirmwareFile("cs35l41-dsp1-spk-prot-10431e83-l0.bin", "10431e83"), "CS35L41 file");
        });

        // NixOS keeps its firmware in the store and names it in firmware_class.path.
        Harness.Scenario("Cs35l56SoftVolume_FirmwareClassPath", _ =>
        {
            string root = Environment.GetEnvironmentVariable("GHELPER_TEST_ROOT")!;
            string fw = "/nix/store/abc-firmware/lib/firmware";
            Directory.CreateDirectory(root + fw + "/cirrus");
            File.WriteAllText(root + fw + "/cirrus/cs35l56-b0-dsp1-misc-10431e63-spkid0-amp1.bin.zst", "");
            var card = new Cs35l56SoftVolume.Card(1, "pci-0000:65:00.6", "10431e63", true);
            Harness.Assert(!Cs35l56SoftVolume.HasAmpFirmware(card), "no firmware_class.path");

            Directory.CreateDirectory(root + "/sys/module/firmware_class/parameters");
            File.WriteAllText(root + "/sys/module/firmware_class/parameters/path", fw + "\n");
            Harness.Assert(Cs35l56SoftVolume.HasAmpFirmware(card), "firmware in firmware_class.path");
            Directory.Delete(root + "/nix", recursive: true);
        });

        Harness.Scenario("Cs35l56SoftVolume_WirePlumberRules", _ =>
        {
            Harness.Assert(Cs35l56SoftVolume.UsesLuaConfig("wireplumber\nCompiled with libwireplumber 0.4.17\nLinked with libwireplumber 0.4.17\n"), "0.4 is Lua");
            Harness.Assert(!Cs35l56SoftVolume.UsesLuaConfig("wireplumber\nCompiled with libwireplumber 0.5.10\n"), "0.5 is SPA-JSON");
            Harness.Assert(!Cs35l56SoftVolume.UsesLuaConfig(""), "unknown version is SPA-JSON");

            string conf = Cs35l56SoftVolume.RuleConf("pci-0000:65:00.6");
            Harness.Assert(conf.Contains("matches = [ { device.bus-path = \"pci-0000:65:00.6\" } ]"), "conf match");
            Harness.Assert(conf.Contains("{ api.alsa.soft-mixer = true, api.alsa.disable-mixer-path = true }"), "conf actions");
            Harness.Assert(conf.StartsWith("# ", StringComparison.Ordinal) && conf.EndsWith("]\n", StringComparison.Ordinal), "conf framing");

            string lua = Cs35l56SoftVolume.RuleLua("pci-0000:65:00.6");
            Harness.Assert(lua.Contains("{ \"device.bus-path\", \"equals\", \"pci-0000:65:00.6\" }"), "lua match");
            Harness.Assert(lua.Contains("{ [\"api.alsa.soft-mixer\"] = true, [\"api.alsa.disable-mixer-path\"] = true }"), "lua actions");
        });
    }
}
