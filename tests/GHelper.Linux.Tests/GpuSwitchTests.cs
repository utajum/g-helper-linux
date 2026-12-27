// GPU switching paths outside the click matrix: dialog buttons, startup, shutdown,
// Optimized auto switch, persistent Eco, MUX latch and hardware without a MUX.

using GHelper.Linux.Gpu;
using GHelper.Linux.Helpers;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Tests;

public static class GpuSwitchTests
{
    private static string? BootId()
    {
        try
        { return File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim(); }
        catch { return null; }
    }

    private static void Wmi(Harness.Sandbox sb, int mux, bool eco)
    {
        AppConfig.Set("gpu_backend", "asus-wmi");
        sb.Wmi.MuxMode = mux;
        sb.Wmi.EcoEnabled = eco;
    }

    private static void Pci(Harness.Sandbox sb)
    {
        AppConfig.Set("gpu_backend", "pci");
        sb.Wmi.MuxMode = 1;
    }

    private static void Optimized(bool onAc, Harness.Sandbox sb)
    {
        AppConfig.Set("gpu_optimized_enabled", 1);
        AppConfig.Set("gpu_auto", 1);
        sb.Power.OnAc = onAc;
    }

    // Fake PCI function under the sandbox /sys/bus/pci/devices.
    private static string Device(Harness.Sandbox sb, string bdf, string vendor, string cls,
        string? bootVga = null, string? runtime = null, bool drm = false, bool driver = false, bool panel = false)
    {
        string dev = Path.Combine(sb.TempRoot, "sys", "bus", "pci", "devices", bdf);
        Directory.CreateDirectory(dev);
        File.WriteAllText(Path.Combine(dev, "vendor"), vendor + "\n");
        File.WriteAllText(Path.Combine(dev, "class"), cls + "\n");
        if (bootVga != null)
            File.WriteAllText(Path.Combine(dev, "boot_vga"), bootVga + "\n");
        if (runtime != null)
        {
            Directory.CreateDirectory(Path.Combine(dev, "power"));
            File.WriteAllText(Path.Combine(dev, "power", "runtime_status"), runtime + "\n");
        }
        if (drm || panel)
            Directory.CreateDirectory(Path.Combine(dev, "drm", "card1"));
        if (panel)
        {
            string conn = Path.Combine(dev, "drm", "card1", "card1-eDP-1");
            Directory.CreateDirectory(conn);
            File.WriteAllText(Path.Combine(conn, "status"), "connected\n");
        }
        if (driver)
            Directory.CreateDirectory(Path.Combine(dev, "driver"));
        LinuxAsusWmi.InvalidateGpuPresenceCache();
        return bdf;
    }

    private static void AmdDgpu(Harness.Sandbox sb, string? runtime, bool drm = true)
    {
        sb.LinkAmdDgpu();
        Device(sb, "0000:03:00.0", "0x1002", "0x030000", bootVga: "0", runtime: runtime, drm: drm);
    }

    private static void Module(Harness.Sandbox sb, string name, int? refcnt)
    {
        string dir = Path.Combine(sb.TempRoot, "sys", "module", name);
        Directory.CreateDirectory(dir);
        if (refcnt != null)
            File.WriteAllText(Path.Combine(dir, "refcnt"), refcnt + "\n");
        LinuxAsusWmi.InvalidateGpuPresenceCache();
    }

    private static string Saved() => AppConfig.GetString("gpu_mode") ?? "";
    private static bool EcoWritten(Harness.Sandbox sb) => sb.Wmi.Calls.Any(c => c.Method == "SetGpuEco" && c.Arg is true);
    private static bool MuxWritten(Harness.Sandbox sb) => sb.Wmi.Calls.Any(c => c.Method == "SetGpuMuxMode");

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Switch Now (TryReleaseAndSwitch) ---");

        Harness.Scenario("SwitchNow_Wmi_DriverReleased_EcoApplied", sb =>
        {
            Wmi(sb, 1, false);
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.TryReleaseAndSwitch(), "result");
            Harness.Assert(sb.Wmi.EcoEnabled, "dgpu_disable=1");
            Harness.AssertEqual("eco", Saved(), "config");
            Harness.Assert(!sb.ModprobePresent() && !sb.TriggerPresent(), "no block artifacts after live Eco");
        });

        Harness.Scenario("SwitchNow_Wmi_Ultimate_LatchesMuxAndDefersEco", sb =>
        {
            Wmi(sb, 0, false);
            Harness.AssertEqual(GpuSwitchResult.Deferred, sb.Controller.TryReleaseAndSwitch(), "result");
            Harness.AssertEqual(1, sb.Wmi.MuxMode, "MUX latched to 1");
            Harness.Assert(!EcoWritten(sb), "no dgpu_disable=1 while MUX=0");
            Harness.AssertEqual("eco", sb.TriggerContent(), "trigger for the boot script");
            Harness.Assert(sb.ModprobePresent(), "driver block written");
        });

        Harness.Scenario("SwitchNow_Wmi_UltimateAndEco_EnablesDgpuBeforeMuxLatch", sb =>
        {
            Wmi(sb, 0, true);
            Harness.AssertEqual(GpuSwitchResult.Deferred, sb.Controller.TryReleaseAndSwitch(), "result");
            Harness.Assert(!sb.Wmi.EcoEnabled, "dGPU enabled first");
            Harness.AssertEqual(1, sb.Wmi.MuxMode, "MUX latched to 1");
        });

        Harness.Scenario("SwitchNow_Wmi_EcoWriteThrows_Deferred", sb =>
        {
            Wmi(sb, 1, false);
            sb.Wmi.ThrowOnSetGpuEco = true;
            Harness.AssertEqual(GpuSwitchResult.Deferred, sb.Controller.TryReleaseAndSwitch(), "result");
            Harness.Assert(!sb.Wmi.EcoEnabled, "dGPU still on");
            Harness.AssertEqual("eco", Saved(), "Eco kept for next boot");
        });

        Harness.Scenario("SwitchNow_UnbindStillRuns_IsNotReleased", sb =>
        {
            // The driver link is gone, but the kernel waits for a process that uses the GPU.
            var gpu = new UnbindRecord("0000:01:00.0", "nvidia");
            string proc = Path.Combine(sb.TempRoot, "proc", "4242");
            Directory.CreateDirectory(proc);
            File.WriteAllText(Path.Combine(proc, "cmdline"), "/usr/local/lib/ghelper/gpu-helper\0pci-unbind\0nvidia\00000:01:00.0\0");
            try
            { Harness.Assert(!DgpuDriver.TryUnbindFunction(gpu, 1000), "unbind still runs"); }
            finally
            { Directory.Delete(proc, true); }
            Harness.Assert(DgpuDriver.TryUnbindFunction(gpu, 1000), "unbind ended");

            Directory.CreateDirectory(Path.Combine(sb.TempRoot, "sys", "bus", "pci", "devices", gpu.Bdf, "driver"));
            Harness.Assert(!DgpuDriver.TryUnbindFunction(gpu, 1000), "unbind refused, the driver is still bound");
        });

        Harness.Scenario("SwitchNow_Pci_DriverReleased_BlocksWritten", sb =>
        {
            Pci(sb);
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.TryReleaseAndSwitch(), "result");
            Harness.Assert(sb.ModprobePresent() && sb.UdevPresent(), "PCI Eco blocks written");
            Harness.AssertEqual("eco", Saved(), "config");
            Harness.Assert(!EcoWritten(sb), "PCI backend never writes dgpu_disable");
        });

        Harness.Scenario("SwitchNow_Pci_MuxZero_EcoBlocked", sb =>
        {
            Pci(sb);
            sb.Wmi.MuxMode = 0;
            Harness.AssertEqual(GpuSwitchResult.EcoBlocked, sb.Controller.TryReleaseAndSwitch(), "result");
            Harness.Assert(!sb.ModprobePresent() && !sb.TriggerPresent(), "no block artifacts");
        });

        Console.WriteLine();
        Console.WriteLine("--- After Reboot (ScheduleModeForReboot) ---");

        Harness.Scenario("AfterReboot_Wmi_Eco_WritesBlocksOnly", sb =>
        {
            Wmi(sb, 1, false);
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ScheduleModeForReboot(GpuMode.Eco), "result");
            Harness.AssertEqual("eco", sb.TriggerContent(), "trigger");
            Harness.Assert(sb.ModprobePresent() && sb.UdevPresent(), "driver block written");
            Harness.Assert(!sb.Wmi.Calls.Any(c => c.Method == "SetGpuEco"), "no live dgpu_disable write");
        });

        foreach (var (igpu, dgpu, otherDisplay, blocked) in new[]
        {
            ("0x1002", "0x10de", false, false),
            ("0x1002", "0x1002", false, false),
            ("0x1002", "0x1002", true, false),
            ("0x1002", "0x10de", true, false),
            ("0x8086", "0x1002", false, true),
            ("0x1002", "", false, false),
        })
            Harness.Scenario($"AfterReboot_Eco_{igpu}_{dgpu}_OtherDisplay{otherDisplay}", sb =>
            {
                Wmi(sb, 1, false);
                if (dgpu == "0x1002")
                    sb.LinkAmdDgpu();
                if (dgpu != "")
                    Device(sb, "0000:03:00.0", dgpu, "0x030000", bootVga: "0");
                Device(sb, "0000:66:00.0", igpu, otherDisplay ? "0x038000" : "0x030000",
                    bootVga: otherDisplay ? null : "1", panel: otherDisplay);
                Device(sb, "0000:66:00.1", igpu, "0x040300");
                sb.Controller.ScheduleModeForReboot(GpuMode.Eco);
                Harness.AssertEqual(blocked, File.ReadAllText(sb.ModprobePath).Contains("install amdgpu"), "amdgpu blocked");
                string[] rules = File.ReadAllLines(sb.UdevPath);
                var amd = rules.Where(r => r.Contains("0x1002")).ToArray();
                Harness.AssertEqual(dgpu == "0x1002" ? 4 : 0, amd.Length, "AMD display and audio rules");
                Harness.Assert(amd.All(r => r.Contains("KERNEL==\"0000:03:00.*\"")), "only the dGPU slot");
                Harness.AssertEqual(amd.Length == 0 ? 1 : 2, rules.Count(r => r.Contains("0x030000") && r.Contains("ATTR{boot_vga}!=\"1\"")), "VGA guards");
                Harness.AssertEqual(amd.Length == 0 ? 1 : 2, rules.Count(r => r.Contains("0x030200")), "3D controller rules");
                Harness.Assert(!rules.Any(r => !r.Contains("0x030000") && r.Contains("boot_vga")), "only VGA exposes boot_vga");
            });

        foreach (var (igpu, dgpu, blockDriver) in new[]
        {
            ("0x1002", "0x1002", false),
            ("0x8086", "0x1002", true),
            ("0x1002", "0x10de", false),
        })
            Harness.Scenario($"UltimateToEco_{igpu}_{dgpu}", sb =>
            {
                Wmi(sb, 0, false);
                if (dgpu == "0x1002")
                    sb.LinkAmdDgpu();
                Device(sb, "0000:03:00.0", dgpu, "0x030000", bootVga: "1", runtime: "active", panel: true);
                Device(sb, "0000:66:00.0", igpu, "0x030000", bootVga: "0", runtime: "suspended");
                Device(sb, "0000:66:00.1", igpu, "0x040300");
                File.WriteAllText(sb.ModprobePath, "# ghelper-amd-slot=0000:66:00\n");

                string? slot = dgpu == "0x1002" ? "0000:03:00" : null;
                Harness.AssertEqual((slot, blockDriver), DgpuPci.AmdEcoTarget(), "AMD Eco target");
                Harness.AssertEqual(GpuSwitchResult.Deferred, sb.Controller.TryReleaseAndSwitch(), "defer Eco until reboot");
                Harness.AssertEqual(1, sb.Wmi.MuxMode, "MUX latched to hybrid");
                string block = File.ReadAllText(sb.ModprobePath);
                Harness.Assert(block.Contains($"# ghelper-amd-slot={slot}\n"), "slot marker");
                Harness.AssertEqual(blockDriver, block.Contains("install amdgpu /bin/false"), "amdgpu blocked");
                var amd = File.ReadLines(sb.UdevPath).Where(r => r.Contains("0x1002")).ToArray();
                Harness.AssertEqual(slot == null ? 0 : 4, amd.Length, "AMD display and audio rules");
                Harness.Assert(amd.All(r => r.Contains("KERNEL==\"0000:03:00.*\"")), "only the dGPU slot");
            });

        foreach (string igpu in new[] { "0x8086", "0x1002" })
            Harness.Scenario($"AfterReboot_Eco_{igpu}_HiddenAmdDgpu", sb =>
            {
                Wmi(sb, 1, false);
                GpuBootFiles.SyncPersistent(true);
                Device(sb, "0000:66:00.0", igpu, "0x030000", bootVga: "1");
                sb.LinkAmdDgpu();
                string dgpu = Device(sb, "0000:03:00.0", "0x1002", "0x038000");

                void WriteEco()
                {
                    GpuBootFiles.Write(GpuMode.Eco, new MuxLatch(sb.Wmi));
                    Harness.AssertEqual("eco", sb.TriggerContent(), "Eco trigger");
                    Harness.AssertEqual(igpu == "0x8086", File.ReadAllText(sb.ModprobePath).Contains("install amdgpu"), "amdgpu blocked");
                    var amd = File.ReadLines(sb.UdevPath).Where(r => r.Contains("0x1002")).ToArray();
                    Harness.AssertEqual(4, amd.Length, "AMD rules");
                    Harness.Assert(amd.All(r => r.Contains("KERNEL==\"0000:03:00.*\"")), "only the dGPU slot");
                    Harness.Assert(amd.Any(r => r.Contains("0x038000") && !r.Contains("boot_vga")), "other display has no boot_vga");
                }

                WriteEco();
                sb.Wmi.EcoEnabled = true;
                Directory.Delete(Path.Combine(sb.TempRoot, "sys/bus/pci/devices", dgpu), recursive: true);
                File.Delete(Path.Combine(sb.TempRoot, "sys/bus/pci/devices/0000:66:00.0/boot_vga"));
                WriteEco();
                File.Delete(sb.UdevPath);
                WriteEco();
            });

        Harness.Scenario("AfterReboot_Eco_RejectsInvalidOrIgpuSlot", sb =>
        {
            Wmi(sb, 1, true);
            Device(sb, "0000:66:00.0", "0x1002", "0x030000", bootVga: "0");
            foreach (string slot in new[] { "0000:66:00", "0000:*:00", "0000:03:ff" })
            {
                File.WriteAllText(sb.ModprobePath, "# ghelper-amd-slot=" + slot + "\n");
                GpuBootFiles.Write(GpuMode.Eco, new MuxLatch(sb.Wmi));
                Harness.Assert(!File.ReadAllText(sb.UdevPath).Contains("0x1002"), "unsafe slot rejected");
            }
        });

        Harness.Scenario("AfterReboot_Eco_NoPanelOrBootDisplay", sb =>
        {
            Wmi(sb, 1, false);
            Device(sb, "0000:03:00.0", "0x1002", "0x030000", bootVga: "0");
            Device(sb, "0000:66:00.0", "0x1002", "0x030000", bootVga: "0");
            sb.Controller.ScheduleModeForReboot(GpuMode.Eco);
            Harness.Assert(!File.ReadAllText(sb.UdevPath).Contains("0x1002"), "ambiguous AMD devices untouched");
            Harness.Assert(!File.ReadAllText(sb.ModprobePath).Contains("install amdgpu"), "driver available");
        });

        // TUF FX505DY (RX 560X 0x038000 on CPU root port) & Intel + older Radeon without an AMD PCIe switch.
        foreach (var (igpu, dgpuCls, blockDriver) in new[]
        {
            ("0x1002", "0x038000", false),
            ("0x8086", "0x030000", true),
        })
            Harness.Scenario($"AfterReboot_Eco_AmdWithoutSwitch_{igpu}", sb =>
            {
                Wmi(sb, 1, false);
                Device(sb, "0000:05:00.0", igpu, "0x030000", bootVga: "1", panel: true);
                Device(sb, "0000:05:00.1", igpu, "0x040300");
                Device(sb, "0000:01:00.0", "0x1002", dgpuCls, bootVga: dgpuCls == "0x030000" ? "0" : null);
                Harness.AssertEqual(("0000:01:00", blockDriver), DgpuPci.AmdEcoTarget(), "fallback AMD target");
                sb.Controller.ScheduleModeForReboot(GpuMode.Eco);
                string block = File.ReadAllText(sb.ModprobePath);
                Harness.Assert(block.Contains("# ghelper-amd-slot=0000:01:00\n"), "slot marker");
                Harness.AssertEqual(blockDriver, block.Contains("install amdgpu /bin/false"), "amdgpu blocked");
                var amd = File.ReadLines(sb.UdevPath).Where(r => r.Contains("0x1002")).ToArray();
                Harness.AssertEqual(4, amd.Length, "AMD display and audio rules");
                Harness.Assert(amd.All(r => r.Contains("KERNEL==\"0000:01:00.*\"")), "only the dGPU slot");
            });

        static void BindFakeDriver(Harness.Sandbox sb, string bdf, string driver)
        {
            string drvDir = Path.Combine(sb.TempRoot, "sys", "bus", "pci", "drivers", driver);
            Directory.CreateDirectory(drvDir);
            File.CreateSymbolicLink(Path.Combine(sb.TempRoot, "sys", "bus", "pci", "devices", bdf, "driver"), drvDir);
        }

        static string[] RecentLogsSince(long before)
        {
            int count = (int)Math.Max(0, Logger.TotalLines - before);
            return count == 0 ? Array.Empty<string>() : Logger.GetRecentLines().TakeLast(count).ToArray();
        }

        // Ultimate mode: clicking Eco or Switch Now must not unbind or remove the panel-driving AMD dGPU.
        foreach (string igpu in new[] { "0x8086", "0x1002" })
            Harness.Scenario($"Ultimate_ClickEco_DoesNotTargetPanelAmdDgpu_{igpu}", sb =>
            {
                Wmi(sb, 0, false);
                sb.LinkAmdDgpu();
                Device(sb, "0000:03:00.0", "0x1002", "0x030000", bootVga: "1", runtime: "active", drm: true, panel: true);
                BindFakeDriver(sb, "0000:03:00.0", "amdgpu");
                Device(sb, "0000:66:00.0", igpu, "0x030000", bootVga: "0", runtime: "suspended", drm: false);
                Harness.AssertEqual("0000:03:00.0", DgpuPci.Find("0x1002")?.bdf, "AMD dGPU discovered in Ultimate");
                Harness.AssertEqual<string?>(null, DgpuPci.FindAmd(hideable: true), "panel GPU excluded from hideable AMD");
                // MockWmi updates MuxMode to 1 right after _mux.Write(1); click Eco shows DriverBlocking,
                // and Switch Now refuses to release the panel GPU and defers Eco to reboot.
                long before = Logger.TotalLines;
                Harness.AssertEqual(GpuSwitchResult.DriverBlocking, sb.Controller.RequestModeSwitch(GpuMode.Eco), "ASUS backend shows driver dialog");
                Harness.AssertEqual(1, sb.Wmi.MuxMode, "MUX latched to hybrid");
                Harness.AssertEqual(GpuSwitchResult.Deferred, sb.Controller.TryReleaseAndSwitch(GpuMode.Eco), "Switch Now defers instead of releasing panel GPU");
                Harness.Assert(!sb.Wmi.EcoEnabled, "dgpu_disable stays off");
                string[] logs = RecentLogsSince(before);
                Harness.Assert(!logs.Any(l => l.Contains("attempting AMD dGPU PCI unbind+remove for 0000:03:00.0")), "panel GPU not unbound");
                Harness.Assert(!logs.Any(l => l.Contains("PCI-removing 0000:03:00.0")), "panel GPU not removed");
            });

        Harness.Scenario("Ultimate_PciBackend_SwitchNow_DoesNotTargetPanelAmdDgpu", sb =>
        {
            Pci(sb);
            sb.LinkAmdDgpu();
            Device(sb, "0000:03:00.0", "0x1002", "0x030000", bootVga: "1", runtime: "active", drm: true, panel: true);
            BindFakeDriver(sb, "0000:03:00.0", "amdgpu");
            Device(sb, "0000:00:02.0", "0x8086", "0x030000", bootVga: "0", runtime: "suspended");
            Harness.AssertEqual("0000:03:00.0", DgpuPci.FindAmd(), "AMD dGPU discovered in Ultimate");
            Harness.AssertEqual<string?>(null, DgpuPci.FindAmd(hideable: true), "panel AMD GPU never hideable");
            Harness.Assert(DgpuDriver.IsActive(), "active panel AMD GPU triggers DriverBlocking");
            long before = Logger.TotalLines;
            Harness.AssertEqual(GpuSwitchResult.DriverBlocking, sb.Controller.RequestModeSwitch(GpuMode.Eco), "PCI backend shows driver dialog");
            Harness.AssertEqual(GpuSwitchResult.Deferred, sb.Controller.TryReleaseAndSwitch(GpuMode.Eco), "Switch Now defers instead of releasing panel GPU");
            Harness.Assert(!sb.Wmi.EcoEnabled, "dgpu_disable stays off");
            string[] logs = RecentLogsSince(before);
            Harness.Assert(!logs.Any(l => l.Contains("attempting AMD dGPU PCI unbind+remove for 0000:03:00.0")), "panel GPU not unbound");
            Harness.Assert(!logs.Any(l => l.Contains("PCI-removing 0000:03:00.0")), "panel GPU not removed");
        });

        // ROG Strix G513QY (RX 6800M) and TUF FX505DY (RX 560X): AMD dGPU uses PCI class 0x038000 in hybrid mode.
        foreach (bool hasSwitch in new[] { true, false })
            Harness.Scenario($"Hybrid_AmdDgpu_Class0380_Switch{hasSwitch}_ClickEco_DriverBlocking", sb =>
            {
                Wmi(sb, 1, false);
                Device(sb, "0000:66:00.0", "0x1002", "0x030000", bootVga: "1", runtime: "suspended", drm: true, panel: true);
                if (hasSwitch)
                    sb.LinkAmdDgpu();
                Device(sb, "0000:03:00.0", "0x1002", "0x038000", bootVga: null, runtime: "active", drm: true);
                Harness.AssertEqual("0000:03:00.0", DgpuPci.Find("0x1002")?.bdf, "0x0380 AMD dGPU discovered");
                Harness.AssertEqual("0000:03:00.0", DgpuPci.FindAmd(hideable: true), "0x0380 AMD dGPU hideable");
                Harness.AssertEqual("active", DgpuPci.RuntimeStatus(), "0x0380 AMD dGPU runtime status");
                Harness.AssertEqual(GpuSwitchResult.DriverBlocking, sb.Controller.RequestModeSwitch(GpuMode.Eco), "active 0x0380 AMD dGPU blocks live Eco");
                Harness.Assert(!sb.Wmi.EcoEnabled, "dgpu_disable not written while active");

                long before = Logger.TotalLines;
                DgpuPci.EnsureBound("0000:03:00.0", isAmd: true);
                string[] logs = RecentLogsSince(before);
                Harness.Assert(logs.Any(l => l.Contains("0000:03:00.0 driverless (class 0x038000) - binding to amdgpu")), "EnsureBound binds amdgpu to 0x038000");
            });

        Harness.Scenario("AmdIgpu_Class0380_NotTargeted", sb =>
        {
            // Panel-owning 0x0380 AMD iGPU (e.g. Radeon 880M/890M) alone on the bus.
            Device(sb, "0000:66:00.0", "0x1002", "0x038000", bootVga: "1", runtime: "active", drm: true, panel: true);
            Harness.Assert(DgpuPci.Find() == null, "panel 0x0380 AMD iGPU not classified as dGPU");
            Harness.Assert(DgpuPci.FindAmd() == null, "panel 0x0380 AMD iGPU not in FindAmd");
            Harness.Assert(DgpuPci.FindHideable() == null, "panel 0x0380 AMD iGPU never hideable");
            DgpuPci.RemoveFunctions();
            Harness.AssertEqual<string?>(null, AppConfig.GetString("dgpu_pci_bdf"), "panel 0x0380 AMD iGPU never cached or removed");

            // Dark 0x0380 AMD iGPU beside Ultimate NVIDIA driving eDP-1.
            Directory.Delete(Path.Combine(sb.TempRoot, "sys/bus/pci/devices/0000:66:00.0"), recursive: true);
            Device(sb, "0000:66:00.0", "0x1002", "0x038000", bootVga: "0", runtime: "suspended", drm: true);
            Device(sb, "0000:01:00.0", "0x10de", "0x030000", bootVga: "1", runtime: "active", panel: true);
            Harness.AssertEqual(("0000:01:00.0", "0x10de"), DgpuPci.Find(), "NVIDIA wins over dark 0x0380 AMD iGPU");
            Harness.Assert(DgpuPci.Find("0x1002") == null, "dark 0x0380 AMD iGPU excluded from AMD discovery");
            Harness.Assert(DgpuPci.FindAmd() == null, "dark 0x0380 AMD iGPU excluded from FindAmd");
            Harness.Assert(DgpuPci.FindHideable() == null, "neither panel NVIDIA nor dark 0x0380 iGPU hideable");
            DgpuPci.RemoveFunctions();
            Harness.AssertEqual<string?>(null, AppConfig.GetString("dgpu_pci_bdf"), "RemoveFunctions skips panel NVIDIA and dark 0x0380 iGPU");
            sb.Controller.CacheDgpuSlotIfPresent();
            Harness.AssertEqual("0000:01:00.0", AppConfig.GetString("dgpu_pci_bdf"), "cache records NVIDIA dGPU");
        });

        Harness.Scenario("AfterReboot_Eco_UdevUnavailable", sb =>
        {
            Pci(sb);
            Directory.CreateDirectory(sb.UdevPath);
            try
            {
                sb.Controller.ScheduleModeForReboot(GpuMode.Eco);
                Harness.AssertEqual("eco", sb.TriggerContent(), "trigger still written");
                Harness.Assert(sb.ModprobePresent() && GpuBootFiles.EcoBlocksPresent(), "modprobe alone counts as Eco");
                GpuBootFiles.Clean();
                Harness.Assert(!sb.ModprobePresent() && !sb.TriggerPresent(), "required files cleaned");
            }
            finally { Directory.Delete(sb.UdevPath); }
        });

        Harness.Scenario("AfterReboot_Eco_TriggerFailure", sb =>
        {
            Wmi(sb, 1, false);
            Directory.CreateDirectory(sb.TriggerPath);
            try
            {
                sb.Controller.ScheduleModeForReboot(GpuMode.Eco);
                Harness.Assert(!sb.ModprobePresent() && !sb.UdevPresent(), "no stranded blocks");
            }
            finally { Directory.Delete(sb.TriggerPath); }
        });

        foreach (var mode in new[] { GpuMode.Eco, GpuMode.Standard })
            Harness.Scenario($"AfterReboot_{mode}_TriggerFailureKeepsBlocks", sb =>
            {
                Pci(sb);
                sb.WriteBlockArtifacts();
                Directory.CreateDirectory(sb.TriggerPath);
                try
                {
                    GpuBootFiles.Write(mode, new MuxLatch(sb.Wmi));
                    Harness.AssertEqual("# test fixture\n", File.ReadAllText(sb.ModprobePath), "modprobe block unchanged");
                    Harness.AssertEqual("# test fixture\n", File.ReadAllText(sb.UdevPath), "udev rule unchanged");
                }
                finally { Directory.Delete(sb.TriggerPath); }
            });

        Harness.Scenario("AfterReboot_Wmi_Ultimate_LatchesMuxAndFlag", sb =>
        {
            Wmi(sb, 1, false);
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ScheduleModeForReboot(GpuMode.Ultimate), "result");
            Harness.AssertEqual(0, sb.Wmi.MuxMode, "MUX latched to 0");
            Harness.Assert(!sb.ModprobePresent() && !sb.TriggerPresent(), "no block artifacts");
            string? bootId = BootId();
            if (bootId != null)
                Harness.AssertEqual(bootId, AppConfig.GetString("mux_zero_latched_boot_id") ?? "", "latch flag");
        });

        Harness.Scenario("AfterReboot_Wmi_UltimateFromEco_EnablesDgpuFirst", sb =>
        {
            Wmi(sb, 1, true);
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ScheduleModeForReboot(GpuMode.Ultimate), "result");
            Harness.Assert(!sb.Wmi.EcoEnabled, "dGPU enabled before MUX write");
            Harness.AssertEqual(0, sb.Wmi.MuxMode, "MUX latched to 0");
        });

        Harness.Scenario("AfterReboot_Wmi_EcoExitFails_NoMuxWrite_ConfigKept", sb =>
        {
            Wmi(sb, 1, true);
            sb.Wmi.ThrowOnSetGpuEco = true;
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ScheduleModeForReboot(GpuMode.Ultimate), "result");
            Harness.Assert(!MuxWritten(sb), "MUX not written while dgpu_disable=1");
            Harness.AssertEqual("ultimate", Saved(), "startup retries from config");
        });

        Harness.Scenario("AfterReboot_Pci_NoMux_StandardFromEco_TriggerOnly", sb =>
        {
            Pci(sb);
            sb.Wmi.MuxModeSupported = false;
            sb.WriteBlockArtifacts();
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ScheduleModeForReboot(GpuMode.Standard), "result");
            Harness.AssertEqual("standard", sb.TriggerContent(), "trigger");
            Harness.Assert(!sb.ModprobePresent() && !sb.UdevPresent(), "blocks removed");
            Harness.Assert(!MuxWritten(sb), "no MUX write without MUX hardware");
        });

        Harness.Scenario("DriverActive_ClickEco_DialogThenAfterReboot", sb =>
        {
            Wmi(sb, 1, false);
            sb.WriteFakeNvidiaModule();
            Harness.AssertEqual(GpuSwitchResult.DriverBlocking, sb.Controller.RequestModeSwitch(GpuMode.Eco), "click");
            Harness.Assert(!EcoWritten(sb), "no dgpu_disable=1 while driver active");
            Harness.Assert(!sb.ModprobePresent(), "no blocks before the dialog answer");
            Harness.AssertEqual("eco", Saved(), "config");

            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ScheduleModeForReboot(GpuMode.Eco), "After Reboot");
            Harness.Assert(sb.ModprobePresent() && sb.UdevPresent(), "driver block written");
            Harness.Assert(!EcoWritten(sb), "still no dgpu_disable=1");
        });

        Console.WriteLine();
        Console.WriteLine("--- Busy switch lock ---");

        Harness.Scenario("Busy_SecondRequestDeferred_SwitchNowRefused", sb =>
        {
            Wmi(sb, 1, false);
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            sb.Wmi.OnSetGpuEco = () => { entered.Set(); release.Wait(5000); };
            var first = Task.Run(() => sb.Controller.RequestModeSwitch(GpuMode.Eco));
            try
            {
                Harness.Assert(entered.Wait(5000), "first switch is writing dgpu_disable");
                Harness.Assert(sb.Controller.IsSwitchInProgress, "switch in progress");
                Harness.AssertEqual(GpuSwitchResult.Deferred, sb.Controller.RequestModeSwitch(GpuMode.Standard), "second click");
                Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.TryReleaseAndSwitch(), "Switch Now while busy");
            }
            finally
            {
                release.Set();
            }
            Harness.AssertEqual(GpuSwitchResult.Applied, first.Result, "first switch");
            Harness.Assert(!sb.Controller.IsSwitchInProgress, "lock released");
        });

        Console.WriteLine();
        Console.WriteLine("--- Startup (ApplyPendingOnStartup, ASUS-WMI) ---");

        Harness.Scenario("Startup_Wmi_PendingEco_DriverIdle_Applied", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_mode", "eco");
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.Assert(sb.Wmi.EcoEnabled, "dgpu_disable=1");
        });

        Harness.Scenario("Startup_Wmi_PendingEco_DriverActive_WritesBlock", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_mode", "eco");
            sb.WriteFakeNvidiaModule();
            Harness.AssertEqual(GpuSwitchResult.DriverBlocking, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.Assert(!EcoWritten(sb), "no dgpu_disable=1 while driver active");
            Harness.Assert(sb.ModprobePresent(), "block written so the next boot can apply Eco");
            Harness.AssertEqual("eco", sb.TriggerContent(), "trigger");
        });

        Harness.Scenario("Startup_Wmi_PendingEco_MuxZero_LatchesMuxFirst", sb =>
        {
            Wmi(sb, 0, false);
            AppConfig.Set("gpu_mode", "eco");
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.AssertEqual(1, sb.Wmi.MuxMode, "MUX latched to 1");
            Harness.Assert(!EcoWritten(sb), "no dgpu_disable=1 while MUX=0");
        });

        Harness.Scenario("Startup_Wmi_PendingUltimate_FromEco_EnablesDgpuThenMux", sb =>
        {
            Wmi(sb, 1, true);
            AppConfig.Set("gpu_mode", "ultimate");
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.Assert(!sb.Wmi.EcoEnabled, "dGPU enabled");
            Harness.AssertEqual(0, sb.Wmi.MuxMode, "MUX latched to 0");
        });

        Harness.Scenario("Startup_Wmi_PendingStandard_HwEco_EnablesDgpu", sb =>
        {
            Wmi(sb, 1, true);
            AppConfig.Set("gpu_mode", "standard");
            sb.WriteBlockArtifacts();
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.Assert(!sb.Wmi.EcoEnabled, "dGPU enabled");
            Harness.Assert(!sb.ModprobePresent(), "stale blocks removed");
        });

        Harness.Scenario("Startup_Wmi_PendingOptimized_HwEco_EnablesDgpu", sb =>
        {
            Wmi(sb, 1, true);
            AppConfig.Set("gpu_mode", "optimized");
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.Assert(!sb.Wmi.EcoEnabled, "dGPU enabled");
        });

        Harness.Scenario("Startup_Wmi_BootSafety_MuxZeroAndEco_ForcesDgpuOn", sb =>
        {
            Wmi(sb, 0, true);
            AppConfig.Set("gpu_mode", "ultimate");
            sb.WriteBlockArtifacts();
            Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.Assert(!sb.Wmi.EcoEnabled, "dgpu_disable forced to 0");
            Harness.Assert(!sb.ModprobePresent(), "blocks removed");
        });

        Harness.Scenario("Startup_Wmi_NoSavedMode_RemovesStaleBlocks", sb =>
        {
            Wmi(sb, 1, false);
            sb.WriteBlockArtifacts();
            sb.WriteTrigger("eco");
            Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.Assert(!sb.ModprobePresent() && !sb.UdevPresent() && !sb.TriggerPresent(), "stale artifacts removed");
        });

        Harness.Scenario("Startup_NoGpu_TouchesNothing", sb =>
        {
            Wmi(sb, 0, true);
            AppConfig.Set("no_gpu", 1);
            AppConfig.Set("gpu_mode", "eco");
            Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.AssertEqual(0, sb.Wmi.Calls.Count, "no GPU firmware calls");
        });

        Console.WriteLine();
        Console.WriteLine("--- Shutdown (ApplyPendingOnShutdown) ---");

        Harness.Scenario("Shutdown_Wmi_PendingEco_DriverIdle_WritesEco", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_mode", "eco");
            sb.Controller.ApplyPendingOnShutdown();
            Harness.Assert(sb.Wmi.EcoEnabled, "dgpu_disable=1");
        });

        Harness.Scenario("Shutdown_Wmi_PendingEco_MuxZero_Skips", sb =>
        {
            Wmi(sb, 0, false);
            AppConfig.Set("gpu_mode", "eco");
            sb.Controller.ApplyPendingOnShutdown();
            Harness.Assert(!EcoWritten(sb), "no dgpu_disable=1 while MUX=0");
        });

        Harness.Scenario("Shutdown_Wmi_PendingEco_DriverActive_Skips", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_mode", "eco");
            sb.WriteFakeNvidiaModule();
            sb.Controller.ApplyPendingOnShutdown();
            Harness.Assert(!EcoWritten(sb), "no dgpu_disable=1 while driver active");
        });

        Harness.Scenario("Shutdown_Wmi_PendingStandard_Skips", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_mode", "standard");
            sb.Controller.ApplyPendingOnShutdown();
            Harness.Assert(!EcoWritten(sb), "no Eco write");
        });

        Harness.Scenario("Shutdown_Pci_TouchesNothing", sb =>
        {
            Pci(sb);
            AppConfig.Set("gpu_mode", "eco");
            sb.Controller.ApplyPendingOnShutdown();
            Harness.AssertEqual(0, sb.Wmi.Calls.Count, "no GPU firmware calls");
        });

        Console.WriteLine();
        Console.WriteLine("--- Optimized (AutoGpuSwitch) ---");

        Harness.Scenario("Auto_OptimizedDisabled_NoOp", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_auto", 1);
            sb.Power.OnAc = false;
            Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.AutoGpuSwitch(), "result");
            Harness.AssertEqual(0, sb.Wmi.Calls.Count, "no GPU firmware calls");
        });

        Harness.Scenario("Auto_AcFromEco_EnablesDgpu", sb =>
        {
            Wmi(sb, 1, true);
            Optimized(onAc: true, sb);
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.AutoGpuSwitch(), "result");
            Harness.Assert(!sb.Wmi.EcoEnabled, "dGPU enabled");
        });

        Harness.Scenario("Auto_BatteryFromStandard_DriverIdle_Eco", sb =>
        {
            Wmi(sb, 1, false);
            Optimized(onAc: false, sb);
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.AutoGpuSwitch(), "result");
            Harness.Assert(sb.Wmi.EcoEnabled, "dgpu_disable=1");
        });

        Harness.Scenario("Auto_Battery_DriverActive_DriverBlocking", sb =>
        {
            Wmi(sb, 1, false);
            Optimized(onAc: false, sb);
            sb.WriteFakeNvidiaModule();
            Harness.AssertEqual(GpuSwitchResult.DriverBlocking, sb.Controller.AutoGpuSwitch(), "result");
            Harness.Assert(!EcoWritten(sb), "no dgpu_disable=1 while driver active");
        });

        Harness.Scenario("Auto_Battery_MuxZero_NoOp", sb =>
        {
            Wmi(sb, 0, false);
            Optimized(onAc: false, sb);
            Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.AutoGpuSwitch(), "result");
            Harness.Assert(!EcoWritten(sb), "no dgpu_disable=1 in Ultimate");
        });

        Harness.Scenario("Auto_Battery_MuxZeroLatchedThisBoot_NoOp", sb =>
        {
            string? bootId = BootId();
            if (bootId == null)
                return;
            Wmi(sb, 1, false);
            Optimized(onAc: false, sb);
            AppConfig.Set("mux_zero_latched_boot_id", bootId);
            Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.AutoGpuSwitch(), "result");
            Harness.Assert(!EcoWritten(sb), "no dgpu_disable=1 with MUX=0 pending");
        });

        Harness.Scenario("Auto_Pci_NoOp", sb =>
        {
            Pci(sb);
            Optimized(onAc: false, sb);
            Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.AutoGpuSwitch(), "result");
            Harness.AssertEqual(0, sb.Wmi.Calls.Count, "no GPU firmware calls");
        });

        Harness.Scenario("ClickOptimized_OnBattery_DisablesDgpu", sb =>
        {
            Wmi(sb, 1, false);
            sb.Power.OnAc = false;
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.RequestModeSwitch(GpuMode.Optimized), "result");
            Harness.Assert(sb.Wmi.EcoEnabled, "dgpu_disable=1 on battery");
            Harness.Assert(AppConfig.Is("gpu_auto"), "gpu_auto set");
            Harness.AssertEqual("optimized", Saved(), "config");
        });

        Console.WriteLine();
        Console.WriteLine("--- Current mode and pending reboot (ASUS-WMI) ---");

        Harness.Scenario("CurrentMode_GpuAuto_OptimizedUnlessMuxZero", sb =>
        {
            Wmi(sb, 1, true);
            AppConfig.Set("gpu_auto", 1);
            Harness.AssertEqual(GpuMode.Optimized, sb.Controller.GetCurrentMode(), "gpu_auto, MUX=1");
            sb.Wmi.MuxMode = 0;
            Harness.AssertEqual(GpuMode.Ultimate, sb.Controller.GetCurrentMode(), "MUX=0 wins");
        });

        Harness.Scenario("Pending_Wmi_UltimateSaved_MuxOne_True", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_mode", "ultimate");
            Harness.Assert(sb.Controller.IsPendingReboot(), "MUX change pending");
        });

        Harness.Scenario("Pending_Wmi_StandardSaved_MuxZero_True", sb =>
        {
            Wmi(sb, 0, false);
            AppConfig.Set("gpu_mode", "standard");
            Harness.Assert(sb.Controller.IsPendingReboot(), "MUX change pending");
        });

        Harness.Scenario("Pending_Wmi_EcoSaved_HwEco_False", sb =>
        {
            Wmi(sb, 1, true);
            AppConfig.Set("gpu_mode", "eco");
            Harness.Assert(!sb.Controller.IsPendingReboot(), "nothing pending");
        });

        Console.WriteLine();
        Console.WriteLine("--- Persistent Eco marker ---");

        Harness.Scenario("Persistent_Toggle_WritesAndRemovesMarker", sb =>
        {
            GpuBootFiles.SetEcoPersistent(true);
            Harness.Assert(File.Exists(GpuBootFiles.PersistentTriggerPath), "marker written");
            Harness.Assert(AppConfig.Is("gpu_eco_persistent"), "config on");
            GpuBootFiles.SetEcoPersistent(false);
            Harness.Assert(!File.Exists(GpuBootFiles.PersistentTriggerPath), "marker removed");
            Harness.Assert(!AppConfig.Is("gpu_eco_persistent"), "config off");
        });

        Harness.Scenario("Persistent_ClickStandard_RemovesMarker_KeepsSetting", sb =>
        {
            Wmi(sb, 1, true);
            GpuBootFiles.SetEcoPersistent(true);
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.RequestModeSwitch(GpuMode.Standard), "result");
            Harness.Assert(!File.Exists(GpuBootFiles.PersistentTriggerPath), "boot script must not force Eco");
            Harness.Assert(AppConfig.Is("gpu_eco_persistent"), "user setting kept");
        });

        Harness.Scenario("Persistent_ClickEco_WritesMarker", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_eco_persistent", 1);
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.RequestModeSwitch(GpuMode.Eco), "result");
            Harness.Assert(File.Exists(GpuBootFiles.PersistentTriggerPath), "marker written");
        });

        Harness.Scenario("Persistent_StartupEcoMatches_KeepsBlocks", sb =>
        {
            Wmi(sb, 1, true);
            AppConfig.Set("gpu_mode", "eco");
            GpuBootFiles.SetEcoPersistent(true);
            sb.WriteBlockArtifacts();
            Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.Assert(sb.ModprobePresent() && sb.UdevPresent(), "blocks kept for the next boot");
        });

        Harness.Scenario("OneShot_StartupEcoMatches_RemovesBlocks", sb =>
        {
            Wmi(sb, 1, true);
            AppConfig.Set("gpu_mode", "eco");
            sb.WriteBlockArtifacts();
            Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.Assert(!sb.ModprobePresent() && !sb.UdevPresent(), "blocks removed");
        });

        Console.WriteLine();
        Console.WriteLine("--- MUX latched until reboot ---");

        Harness.Scenario("Latch_UltimateThenEco_SameBoot_EcoBlocked", sb =>
        {
            if (BootId() == null)
                return;
            Wmi(sb, 1, false);
            sb.Wmi.MuxLatchedUntilReboot = true;
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.RequestModeSwitch(GpuMode.Ultimate), "Ultimate");
            Harness.AssertEqual(1, sb.Wmi.MuxMode, "readback still 1");
            Harness.AssertEqual(GpuSwitchResult.EcoBlocked, sb.Controller.RequestModeSwitch(GpuMode.Eco), "Eco");
            Harness.Assert(!EcoWritten(sb), "no dgpu_disable=1");
            Harness.Assert(!sb.ModprobePresent() && !sb.TriggerPresent(), "no Eco artifacts for a MUX=0 boot");
        });

        Harness.Scenario("Latch_UltimateToStandardAndBack_UsesLatchedMux", sb =>
        {
            Wmi(sb, 0, false);
            sb.Wmi.MuxLatchedUntilReboot = true;
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.RequestModeSwitch(GpuMode.Standard), "Standard");
            Harness.AssertEqual(1, sb.Wmi.PendingMux, "MUX 1 latched");
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.RequestModeSwitch(GpuMode.Ultimate), "Ultimate again");
            Harness.AssertEqual(0, sb.Wmi.PendingMux, "MUX 0 latched again");
            Harness.AssertEqual("ultimate", Saved(), "config");
        });

        Console.WriteLine();
        Console.WriteLine("--- No MUX hardware (raw WMI, Lenovo, non-ASUS) ---");

        Harness.Scenario("NoMux_EcoThenStandard_LiveWithoutMuxWrites", sb =>
        {
            Wmi(sb, 1, false);
            sb.Wmi.MuxModeSupported = false;
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.RequestModeSwitch(GpuMode.Eco), "Eco");
            Harness.Assert(sb.Wmi.EcoEnabled, "dgpu_disable=1");
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.RequestModeSwitch(GpuMode.Standard), "Standard");
            Harness.Assert(!sb.Wmi.EcoEnabled, "dgpu_disable=0");
            Harness.Assert(!MuxWritten(sb), "no MUX write");
        });

        Harness.Scenario("NoMux_StartupPendingEco_Applied", sb =>
        {
            Wmi(sb, 1, false);
            sb.Wmi.MuxModeSupported = false;
            AppConfig.Set("gpu_mode", "eco");
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.Assert(sb.Wmi.EcoEnabled, "dgpu_disable=1");
            Harness.Assert(!MuxWritten(sb), "no MUX write");
        });

        Harness.Scenario("NoMux_AfterRebootEco_WritesBlocks", sb =>
        {
            Wmi(sb, 1, false);
            sb.Wmi.MuxModeSupported = false;
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ScheduleModeForReboot(GpuMode.Eco), "result");
            Harness.Assert(sb.ModprobePresent(), "driver block written");
            Harness.Assert(!MuxWritten(sb), "no MUX write");
        });

        Harness.Scenario("NoMux_CurrentMode_EcoAndOptimized", sb =>
        {
            Wmi(sb, 1, true);
            sb.Wmi.MuxModeSupported = false;
            Harness.AssertEqual(GpuMode.Eco, sb.Controller.GetCurrentMode(), "dgpu_disable=1");
            AppConfig.Set("gpu_auto", 1);
            Harness.AssertEqual(GpuMode.Optimized, sb.Controller.GetCurrentMode(), "gpu_auto");
        });

        Console.WriteLine();
        Console.WriteLine("--- dGPU driver detection (IsDgpuDriverActive) ---");

        Harness.Scenario("Driver_NoModulesNoAmd_Idle", sb =>
            Harness.Assert(!sb.Controller.IsDgpuDriverActive(), "idle"));

        Harness.Scenario("Driver_NvidiaDrmInUse_Active", sb =>
        {
            Module(sb, "nvidia", 0);
            Module(sb, "nvidia_drm", 1);
            Harness.Assert(sb.Controller.IsDgpuDriverActive(), "nvidia_drm refcnt 1");
        });

        Harness.Scenario("Driver_NvidiaUvmInUse_Active", sb =>
        {
            Module(sb, "nvidia", 0);
            Module(sb, "nvidia_uvm", 2);
            Harness.Assert(sb.Controller.IsDgpuDriverActive(), "CUDA holds nvidia_uvm");
        });

        Harness.Scenario("Driver_NvidiaModesetInUse_Active", sb =>
        {
            Module(sb, "nvidia", 0);
            Module(sb, "nvidia_modeset", 1);
            Harness.Assert(sb.Controller.IsDgpuDriverActive(), "nvidia_modeset refcnt 1");
        });

        Harness.Scenario("Driver_NvidiaRefcntUnreadable_AssumedActive", sb =>
        {
            Module(sb, "nvidia", null);
            Harness.Assert(sb.Controller.IsDgpuDriverActive(), "unreadable refcnt counts as active");
        });

        Harness.Scenario("Driver_AmdDgpuActive_Active", sb =>
        {
            AmdDgpu(sb, "active");
            Harness.Assert(sb.Controller.IsDgpuDriverActive(), "runtime_status=active");
        });

        Harness.Scenario("Driver_AmdDgpuSuspended_Idle", sb =>
        {
            AmdDgpu(sb, "suspended");
            Harness.Assert(!sb.Controller.IsDgpuDriverActive(), "runtime_status=suspended");
        });

        Harness.Scenario("Driver_AmdDgpuNoRuntimeStatus_AssumedActive", sb =>
        {
            AmdDgpu(sb, null);
            Harness.Assert(sb.Controller.IsDgpuDriverActive(), "unknown status counts as active");
        });

        Harness.Scenario("Driver_AmdIgpuOnly_Idle", sb =>
        {
            Device(sb, "0000:06:00.0", "0x1002", "0x030000", bootVga: "1", runtime: "active", drm: true);
            Harness.Assert(!sb.Controller.IsDgpuDriverActive(), "boot GPU is not the dGPU");
        });

        Harness.Scenario("Driver_AmdDgpuWithoutDrm_Idle", sb =>
        {
            AmdDgpu(sb, "active", drm: false);
            Harness.Assert(!sb.Controller.IsDgpuDriverActive(), "no DRM node, no amdgpu driver");
        });

        Harness.Scenario("Driver_AmdActive_ClickEco_DriverBlocking", sb =>
        {
            Wmi(sb, 1, false);
            AmdDgpu(sb, "active");
            Harness.AssertEqual(GpuSwitchResult.DriverBlocking, sb.Controller.RequestModeSwitch(GpuMode.Eco), "result");
            Harness.Assert(!EcoWritten(sb), "no dgpu_disable=1 while amdgpu is active");
        });

        Harness.Scenario("Driver_AmdSuspended_ClickEco_Applied", sb =>
        {
            Wmi(sb, 1, false);
            AmdDgpu(sb, "suspended");
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.RequestModeSwitch(GpuMode.Eco), "result");
            Harness.Assert(sb.Wmi.EcoEnabled, "dgpu_disable=1");
        });

        Harness.Scenario("Driver_Pci_AmdSuspended_ClickEco_Applied", sb =>
        {
            Pci(sb);
            AmdDgpu(sb, "suspended");
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.RequestModeSwitch(GpuMode.Eco), "result");
            Harness.Assert(sb.ModprobePresent() && sb.UdevPresent(), "PCI Eco blocks written");
        });

        Harness.Scenario("Driver_Pci_AmdActive_ClickEco_DriverBlocking", sb =>
        {
            Pci(sb);
            AmdDgpu(sb, "active");
            Harness.AssertEqual(GpuSwitchResult.DriverBlocking, sb.Controller.RequestModeSwitch(GpuMode.Eco), "result");
            Harness.Assert(!sb.ModprobePresent(), "no blocks before the dialog answer");
        });

        Console.WriteLine();
        Console.WriteLine("--- dGPU runtime status ---");

        Harness.Scenario("Runtime_NoDevices_Null", sb =>
            Harness.AssertEqual<string?>(null, GPUModeControl.DgpuRuntimeStatus(), "status"));

        Harness.Scenario("Runtime_NvidiaDgpu_Status", sb =>
        {
            Device(sb, "0000:01:00.0", "0x10de", "0x030000", runtime: "suspended");
            Harness.AssertEqual<string?>("suspended", GPUModeControl.DgpuRuntimeStatus(), "status");
        });

        Harness.Scenario("Runtime_Nvidia3dController_Status", sb =>
        {
            Device(sb, "0000:01:00.0", "0x10de", "0x030200", runtime: "active");
            Harness.AssertEqual<string?>("active", GPUModeControl.DgpuRuntimeStatus(), "status");
        });

        Harness.Scenario("Runtime_AmdDgpu_Status", sb =>
        {
            Device(sb, "0000:06:00.0", "0x1002", "0x030000", bootVga: "1", runtime: "active");
            AmdDgpu(sb, "suspended", drm: false);
            Harness.AssertEqual<string?>("suspended", GPUModeControl.DgpuRuntimeStatus(), "status of the non-boot GPU");
        });

        foreach (bool amdFirst in new[] { true, false })
            Harness.Scenario($"Ultimate_AmdIgpu_Nvidia_AmdFirst{amdFirst}", sb =>
            {
                Wmi(sb, 0, false);
                string devices = Path.Combine(sb.TempRoot, "sys/bus/pci/devices");
                Directory.CreateDirectory(Path.Combine(devices, "0000:66:00.0"));
                Directory.CreateDirectory(Path.Combine(devices, "0000:01:00.0"));
                var order = Directory.GetDirectories(devices).Select(d => Path.GetFileName(d)).ToArray();
                string igpu = Device(sb, order[amdFirst ? 0 : 1], "0x1002", "0x030000", "0", "suspended", drm: true);
                string dgpu = Device(sb, order[amdFirst ? 1 : 0], "0x10de", "0x030000", "1", "active", driver: true, panel: true);
                string edp = Path.Combine(devices, igpu, "drm/card0/card0-eDP-2");
                Directory.CreateDirectory(edp);
                File.WriteAllText(Path.Combine(edp, "status"), "disconnected\n");

                Harness.AssertEqual(dgpu, DgpuPci.Find()?.bdf, "NVIDIA owns the panel");
                Harness.AssertEqual(dgpu, DgpuPci.Find("0x10de")?.bdf, "NVIDIA scan");
                Harness.Assert(DgpuPci.Find("0x1002") == null && DgpuPci.FindAmd() == null, "no AMD dGPU");
                Harness.Assert(!DgpuPci.PresentButDriverless(), "no recovery for the iGPU");
                Harness.Assert(!DgpuPci.IsOnlyGpu(), "iGPU still on bus");
                Harness.AssertEqual("active", GPUModeControl.DgpuRuntimeStatus(), "NVIDIA status");
                Harness.Assert(DgpuPci.FindHideable() == null, "neither GPU may be hidden");
            });

        Harness.Scenario("Ultimate_AmdIgpu_Nvidia_RepairsSlotAndBridge", sb =>
        {
            Wmi(sb, 0, false);
            string devices = Path.Combine(sb.TempRoot, "sys/bus/pci/devices");
            void Link(string bdf, string bridge)
            {
                string parent = Path.Combine(sb.ConfigDir, bridge);
                Directory.CreateDirectory(Path.Combine(parent, bdf));
                File.WriteAllText(Path.Combine(parent, "vendor"), "0x1022\n");
                Directory.CreateSymbolicLink(Path.Combine(devices, bdf), Path.Combine(parent, bdf));
            }

            const string igpu = "0000:66:00.0", dgpu = "0000:01:00.0";
            Link(igpu, "0000:00:08.1");
            Link(dgpu, "0000:00:01.1");
            Device(sb, igpu, "0x1002", "0x030000", "0", "active", drm: true);
            Device(sb, dgpu, "0x10de", "0x030000", "1", "active", panel: true);
            AppConfig.Set("dgpu_pci_bdf", igpu);
            AppConfig.Set("dgpu_pci_bridge", "0000:00:08.1");
            AppConfig.Set("dgpu_pci_slot", "9");
            sb.WriteFakeSlot("9", "0000:66:00");
            sb.Controller.CacheDgpuSlotIfPresent();
            Harness.AssertEqual(dgpu, AppConfig.GetString("dgpu_pci_bdf"), "dGPU BDF");
            Harness.AssertEqual("0000:00:01.1", AppConfig.GetString("dgpu_pci_bridge"), "dGPU bridge");
            Harness.Assert(DgpuPci.ResolveSlot() == null, "discard stale iGPU slot even without a dGPU slot");

            // Legacy cache (slot + bridge without dgpu_pci_bdf) must also clear when a different GPU is discovered.
            AppConfig.Remove("dgpu_pci_bdf");
            AppConfig.Set("dgpu_pci_bridge", "0000:00:08.1");
            AppConfig.Set("dgpu_pci_slot", "9");
            sb.Controller.CacheDgpuSlotIfPresent();
            Harness.AssertEqual(dgpu, AppConfig.GetString("dgpu_pci_bdf"), "legacy cache repaired with dGPU BDF");
            Harness.AssertEqual("0000:00:01.1", AppConfig.GetString("dgpu_pci_bridge"), "legacy bridge replaced");
            Harness.Assert(DgpuPci.ResolveSlot() == null, "legacy slot discarded when live slot missing");

            Directory.Delete(Path.Combine(devices, dgpu));
            Harness.Assert(DgpuPci.Find() == null && DgpuPci.FindHideable() == null, "CPU-attached APU alone");
            Harness.AssertEqual("0000:00:01.1", DgpuPci.ResolveBridge(), "retain dGPU bridge for recovery");
            AppConfig.Set("dgpu_pci_bdf", igpu);
            AppConfig.Set("dgpu_pci_bridge", "0000:00:08.1");
            sb.Controller.CacheDgpuSlotIfPresent();
            Harness.Assert(DgpuPci.ResolveBridge() == null, "never reset the iGPU bridge in Eco");
        });

        foreach (bool amdIgpu in new[] { true, false })
            Harness.Scenario($"Ultimate_Radeon_AmdIgpu{amdIgpu}", sb =>
            {
                Wmi(sb, 0, false);
                if (amdIgpu)
                {
                    Device(sb, "0000:66:00.0", "0x1002", "0x030000", "0", "suspended", drm: true);
                    sb.WriteFakeAmdOnlyGpu();
                }
                else
                    Device(sb, "0000:00:02.0", "0x8086", "0x030000", "0", "suspended", drm: true);
                string dgpu = Device(sb, "0000:03:00.0", "0x1002", "0x030000", "1", "active", panel: true);
                Harness.AssertEqual(dgpu, DgpuPci.Find()?.bdf, "Radeon dGPU");
                Harness.AssertEqual(dgpu, DgpuPci.FindAmd(), "AMD DRM card");
                Harness.AssertEqual("active", GPUModeControl.DgpuRuntimeStatus(), "Radeon status");
                Harness.Assert(DgpuPci.FindHideable() == null, "neither GPU may be hidden");
            });

        Harness.Scenario("Ultimate_DualAmd_NoSwitchMetadata", sb =>
        {
            Wmi(sb, 0, false);
            sb.WriteFakeAsusAttr("gpu_mux_mode");
            string muxPath = Path.Combine(sb.TempRoot, "sys/class/firmware-attributes/asus-armoury/attributes/gpu_mux_mode/current_value");
            File.WriteAllText(muxPath, "0\n");
            Device(sb, "0000:66:00.0", "0x1002", "0x030000", "0", "suspended", drm: true);
            string dgpu = Device(sb, "0000:03:00.0", "0x1002", "0x030000", "1", "active", panel: true);
            Harness.AssertEqual(dgpu, DgpuPci.FindAmd(), "Radeon on the Ultimate MUX");
            Harness.Assert(DgpuPci.FindHideable() == null, "iGPU stays visible");
            Harness.Assert(!DgpuDriver.TryRelease(), "never unbind the panel");

            // Post-latch: gpu_mux_mode reports 1 before reboot while the panel has not moved.
            File.WriteAllText(muxPath, "1\n");
            Harness.AssertEqual(dgpu, DgpuPci.FindAmd(), "post-latch preserves panel Radeon identity");
            Harness.Assert(DgpuPci.FindAmd(hideable: true) == null, "post-latch dark iGPU never hideable");
            Harness.Assert(DgpuPci.FindHideable() == null, "post-latch neither GPU hideable");
            long before = Logger.TotalLines;
            Harness.Assert(!DgpuDriver.TryRelease(), "post-latch refuses release");
            string[] logs = RecentLogsSince(before);
            Harness.Assert(!logs.Any(l => l.Contains("attempting AMD dGPU PCI unbind+remove")), "post-latch never unbinds either GPU");
        });

        Harness.Scenario("Ultimate_DualAmd_NoSwitchMetadata_ClickEco_PostLatch", sb =>
        {
            Wmi(sb, 0, false);
            sb.WriteFakeAsusAttr("gpu_mux_mode");
            string muxPath = Path.Combine(sb.TempRoot, "sys/class/firmware-attributes/asus-armoury/attributes/gpu_mux_mode/current_value");
            File.WriteAllText(muxPath, "0\n");
            Device(sb, "0000:66:00.0", "0x1002", "0x030000", "0", "suspended", drm: true);
            BindFakeDriver(sb, "0000:66:00.0", "amdgpu");
            Device(sb, "0000:03:00.0", "0x1002", "0x030000", "1", "active", drm: true, panel: true);
            BindFakeDriver(sb, "0000:03:00.0", "amdgpu");

            // Click Eco BEFORE any DgpuPci.Find() call: MuxLatch.Write(1) snapshots boot identity first.
            long before = Logger.TotalLines;
            Harness.AssertEqual(GpuSwitchResult.DriverBlocking, sb.Controller.RequestModeSwitch(GpuMode.Eco), "Eco shows driver dialog");
            Harness.AssertEqual(1, sb.Wmi.MuxMode, "MUX latched to hybrid");
            File.WriteAllText(muxPath, "1\n");
            Harness.AssertEqual("0000:03:00.0", DgpuPci.FindAmd(), "post-latch dGPU stays 0000:03:00.0");
            Harness.AssertEqual<string?>(null, DgpuPci.FindAmd(hideable: true), "post-latch iGPU not hideable");
            Harness.AssertEqual(GpuSwitchResult.Deferred, sb.Controller.TryReleaseAndSwitch(GpuMode.Eco), "Switch Now defers instead of unbinding iGPU");
            Harness.Assert(!sb.Wmi.EcoEnabled, "dgpu_disable stays off");
            string[] logs = RecentLogsSince(before);
            Harness.Assert(!logs.Any(l => l.Contains("attempting AMD dGPU PCI unbind+remove")), "neither GPU unbound");
            Harness.Assert(!logs.Any(l => l.Contains("PCI-removing")), "neither GPU removed");
        });

        Harness.Scenario("IntelIgpu_AmdDgpu_BootVgaNoPanel", sb =>
        {
            // Ultimate before amdgpu binds (or closed lid): MUX=0 identifies the Radeon dGPU.
            sb.WriteFakeAsusAttr("gpu_mux_mode");
            File.WriteAllText(Path.Combine(sb.TempRoot, "sys/class/firmware-attributes/asus-armoury/attributes/gpu_mux_mode/current_value"), "0\n");
            Device(sb, "0000:00:02.0", "0x8086", "0x030000", "0", "suspended", drm: true);
            string dgpu = Device(sb, "0000:03:00.0", "0x1002", "0x030000", "1", "active", drm: true);
            Harness.AssertEqual(dgpu, DgpuPci.Find()?.bdf, "Radeon dGPU in driverless Ultimate");
            Harness.AssertEqual(dgpu, DgpuPci.FindAmd(), "AMD scan in driverless Ultimate");
            Harness.Assert(DgpuPci.FindHideable() == null, "boot_vga Radeon must not be hidden");

            // Hybrid BIOS quirk: Intel owns eDP-1 while Radeon reports boot_vga=1.
            File.WriteAllText(Path.Combine(sb.TempRoot, "sys/class/firmware-attributes/asus-armoury/attributes/gpu_mux_mode/current_value"), "1\n");
            Device(sb, "0000:00:02.0", "0x8086", "0x030000", "0", "active", panel: true);
            Harness.AssertEqual(dgpu, DgpuPci.Find()?.bdf, "Radeon dGPU beside Intel panel");
            Harness.AssertEqual(dgpu, DgpuPci.FindAmd(), "AMD scan beside Intel panel");
        });

        Harness.Scenario("RemoveFunctions_GuardsPanelDrivingNvidia", sb =>
        {
            // Non-ASUS or post-latch Ultimate: NVIDIA drives eDP-1, AMD iGPU is dark.
            Device(sb, "0000:66:00.0", "0x1002", "0x030000", "0", "suspended", drm: true);
            Device(sb, "0000:01:00.0", "0x10de", "0x030000", "1", "active", panel: true);
            DgpuPci.RemoveFunctions();
            Harness.AssertEqual<string?>(null, AppConfig.GetString("dgpu_pci_bdf"), "panel-driving NVIDIA skipped before slot/bridge resolve");

            // Hybrid contrast: NVIDIA no longer owns boot_vga or eDP-1, so removal proceeds to slot/bridge resolution.
            Directory.Delete(Path.Combine(sb.TempRoot, "sys/bus/pci/devices/0000:01:00.0"), recursive: true);
            Device(sb, "0000:66:00.0", "0x1002", "0x030000", "1", "active", panel: true);
            Device(sb, "0000:01:00.0", "0x10de", "0x030000", "0", "active");
            DgpuPci.RemoveFunctions();
            Harness.AssertEqual("0000:01:00.0", AppConfig.GetString("dgpu_pci_bdf"), "non-panel NVIDIA proceeds normally");
        });

        Harness.Scenario("Discovery_NvidiaAndAmdDock_WithIntelIgpu", sb =>
        {
            sb.WriteFakeIntelIgpuDevice();
            sb.WriteFakeNvidiaPciDevice();
            Harness.Assert(DgpuPci.FindAmd() == null, "dock detached");
            Harness.AssertEqual("0000:01:00.0", Gpu.Block.DgpuPowerMonitor.DiscreteBdf(), "internal dGPU");
            sb.WriteFakeAmdDgpuDevice();
            Harness.AssertEqual("0000:03:00.0", DgpuPci.FindAmd(), "Radeon remains discoverable next to NVIDIA");
            sb.RemoveFakeNvidiaPciDevice();
            Harness.AssertEqual("0000:03:00.0", Gpu.Block.DgpuPowerMonitor.DiscreteBdf(rescan: true), "dock replaced internal dGPU");
        });

        Harness.Scenario("Runtime_UltimateNvidiaDrivesPanel_Active", sb =>
        {
            // Ultimate: the NVIDIA card drives the panel, the Intel iGPU sleeps.
            Device(sb, "0000:00:02.0", "0x8086", "0x030000", bootVga: "0", runtime: "suspended");
            Device(sb, "0000:01:00.0", "0x10de", "0x030000", bootVga: "1", runtime: "active", panel: true);
            Harness.AssertEqual<string?>("active", GPUModeControl.DgpuRuntimeStatus(), "status");
            Harness.Assert(DgpuPci.FindHideable() == null, "Intel iGPU must stay visible");
        });

        Harness.Scenario("Runtime_OnlyBootGpuAudioAndIntel_Null", sb =>
        {
            Device(sb, "0000:06:00.0", "0x1002", "0x030000", bootVga: "1", runtime: "active");
            Device(sb, "0000:01:00.1", "0x10de", "0x040300", runtime: "active");
            Device(sb, "0000:00:02.0", "0x8086", "0x030000", runtime: "active");
            Harness.AssertEqual<string?>(null, GPUModeControl.DgpuRuntimeStatus(), "status");
        });

        Console.WriteLine();
        Console.WriteLine("--- Driverless dGPU recovery ---");

        Harness.Scenario("Driverless_NvidiaOnBus_ClickStandard_RunsEnable", sb =>
        {
            Wmi(sb, 1, false);
            Device(sb, "0000:01:00.0", "0x10de", "0x030000");
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.RequestModeSwitch(GpuMode.Standard), "result");
            Harness.Assert(sb.Wmi.Calls.Any(c => c.Method == "SetGpuEco" && c.Arg is false), "enable path ran");
            Harness.AssertEqual("standard", Saved(), "config");
        });

        Harness.Scenario("Driverless_NvidiaBound_ClickStandard_AlreadySet", sb =>
        {
            Wmi(sb, 1, false);
            Device(sb, "0000:01:00.0", "0x10de", "0x030000", driver: true);
            Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.RequestModeSwitch(GpuMode.Standard), "result");
            Harness.Assert(!sb.Wmi.Calls.Any(c => c.Method == "SetGpuEco"), "no enable path");
        });

        Harness.Scenario("Driverless_NvidiaAudioOnly_AlreadySet", sb =>
        {
            Wmi(sb, 1, false);
            Device(sb, "0000:01:00.1", "0x10de", "0x040300");
            Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.RequestModeSwitch(GpuMode.Standard), "result");
        });

        Harness.Scenario("Driverless_AmdDgpu_ClickStandard_RunsEnable", sb =>
        {
            Wmi(sb, 1, false);
            AmdDgpu(sb, null, drm: false);
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.RequestModeSwitch(GpuMode.Standard), "result");
        });

        Harness.Scenario("Driverless_AmdDrivingPanel_NotTheDgpu", sb =>
        {
            Wmi(sb, 1, false);
            Device(sb, "0000:03:00.0", "0x1002", "0x030000", bootVga: "0", panel: true);
            Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.RequestModeSwitch(GpuMode.Standard), "GPU with the eDP panel is the iGPU");
        });

        Harness.Scenario("Driverless_AmdBootVga_NotTheDgpu", sb =>
        {
            Wmi(sb, 1, false);
            Device(sb, "0000:06:00.0", "0x1002", "0x030000", bootVga: "1");
            Harness.AssertEqual(GpuSwitchResult.AlreadySet, sb.Controller.RequestModeSwitch(GpuMode.Standard), "boot GPU is the iGPU");
        });

        Console.WriteLine();
        Console.WriteLine("--- Failed hardware writes ---");

        Harness.Scenario("Fail_EcoReadbackStaysZero_FailedConfigKept", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_mode", "standard");
            sb.Wmi.IgnoreSetGpuEco = true;
            Harness.AssertEqual(GpuSwitchResult.Failed, sb.Controller.RequestModeSwitch(GpuMode.Eco), "result");
            Harness.AssertEqual("standard", Saved(), "config not changed");
        });

        Harness.Scenario("Fail_EcoExitDoesNotTake_NoMuxWrite", sb =>
        {
            Wmi(sb, 1, true);
            AppConfig.Set("gpu_mode", "eco");
            sb.Wmi.IgnoreSetGpuEco = true;
            Harness.AssertEqual(GpuSwitchResult.Failed, sb.Controller.RequestModeSwitch(GpuMode.Ultimate), "result");
            Harness.Assert(!MuxWritten(sb), "no MUX write while dgpu_disable=1");
            Harness.AssertEqual("eco", Saved(), "config not changed");
        });

        Harness.Scenario("Fail_EcoExitThrows_NoMuxWrite", sb =>
        {
            Wmi(sb, 1, true);
            AppConfig.Set("gpu_mode", "eco");
            sb.Wmi.ThrowOnSetGpuEco = true;
            Harness.AssertEqual(GpuSwitchResult.Failed, sb.Controller.RequestModeSwitch(GpuMode.Ultimate), "result");
            Harness.Assert(!MuxWritten(sb), "no MUX write");
            Harness.AssertEqual("eco", Saved(), "config not changed");
        });

        Harness.Scenario("Fail_MuxWriteThrows_FailedNoLatch", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_mode", "standard");
            sb.Wmi.ThrowOnSetGpuMuxMode = true;
            Harness.AssertEqual(GpuSwitchResult.Failed, sb.Controller.RequestModeSwitch(GpuMode.Ultimate), "result");
            Harness.AssertEqual("standard", Saved(), "config not changed");
            Harness.AssertEqual("", AppConfig.GetString("mux_zero_latched_boot_id") ?? "", "no MUX=0 latch flag");
        });

        Harness.Scenario("Fail_MuxWriteThrows_LaterEcoStillAllowed", sb =>
        {
            Wmi(sb, 1, false);
            sb.Wmi.ThrowOnSetGpuMuxMode = true;
            sb.Controller.RequestModeSwitch(GpuMode.Ultimate);
            sb.Wmi.ThrowOnSetGpuMuxMode = false;
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.RequestModeSwitch(GpuMode.Eco), "Eco after a failed MUX write");
        });

        Harness.Scenario("Fail_AfterRebootUltimateMuxThrows_NoLatchFlag", sb =>
        {
            Wmi(sb, 1, false);
            sb.Wmi.ThrowOnSetGpuMuxMode = true;
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ScheduleModeForReboot(GpuMode.Ultimate), "result");
            Harness.AssertEqual("ultimate", Saved(), "startup retries from config");
            Harness.AssertEqual("", AppConfig.GetString("mux_zero_latched_boot_id") ?? "", "no MUX=0 latch flag");
        });

        Harness.Scenario("Fail_SwitchNowReadbackStaysZero_Deferred", sb =>
        {
            Wmi(sb, 1, false);
            sb.Wmi.IgnoreSetGpuEco = true;
            Harness.AssertEqual(GpuSwitchResult.Deferred, sb.Controller.TryReleaseAndSwitch(), "result");
            Harness.AssertEqual("eco", Saved(), "Eco kept for next boot");
        });

        Harness.Scenario("Fail_SwitchNowUltimateMuxThrows_NoEcoBlocks", sb =>
        {
            Wmi(sb, 0, false);
            sb.Wmi.ThrowOnSetGpuMuxMode = true;
            Harness.AssertEqual(GpuSwitchResult.Deferred, sb.Controller.TryReleaseAndSwitch(), "result");
            Harness.Assert(!sb.ModprobePresent() && !sb.UdevPresent(), "no Eco blocks for a MUX=0 boot");
            Harness.Assert(!EcoWritten(sb), "no dgpu_disable=1");
        });

        Harness.Scenario("Fail_StartupEcoReadbackStaysZero_Failed", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_mode", "eco");
            sb.Wmi.IgnoreSetGpuEco = true;
            Harness.AssertEqual(GpuSwitchResult.Failed, sb.Controller.ApplyPendingOnStartup(), "result");
        });

        Harness.Scenario("Fail_StartupEcoWriteThrows_Failed", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_mode", "eco");
            sb.Wmi.ThrowOnSetGpuEco = true;
            Harness.AssertEqual(GpuSwitchResult.Failed, sb.Controller.ApplyPendingOnStartup(), "result");
        });

        Harness.Scenario("Fail_StartupMuxWriteThrows_Failed", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_mode", "ultimate");
            sb.Wmi.ThrowOnSetGpuMuxMode = true;
            Harness.AssertEqual(GpuSwitchResult.Failed, sb.Controller.ApplyPendingOnStartup(), "result");
        });

        Harness.Scenario("Fail_StartupEcoExitThrows_NoMuxWrite", sb =>
        {
            Wmi(sb, 1, true);
            AppConfig.Set("gpu_mode", "ultimate");
            sb.Wmi.ThrowOnSetGpuEco = true;
            Harness.AssertEqual(GpuSwitchResult.Failed, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.Assert(!MuxWritten(sb), "no MUX write while dgpu_disable=1");
        });

        Harness.Scenario("Fail_StartupEnableThrows_Failed", sb =>
        {
            Wmi(sb, 1, true);
            AppConfig.Set("gpu_mode", "standard");
            sb.Wmi.ThrowOnSetGpuEco = true;
            Harness.AssertEqual(GpuSwitchResult.Failed, sb.Controller.ApplyPendingOnStartup(), "result");
        });

        Harness.Scenario("Fail_AutoAcEnableThrows_Failed", sb =>
        {
            Wmi(sb, 1, true);
            Optimized(onAc: true, sb);
            sb.Wmi.ThrowOnSetGpuEco = true;
            Harness.AssertEqual(GpuSwitchResult.Failed, sb.Controller.AutoGpuSwitch(), "result");
        });

        Harness.Scenario("Fail_AutoBatteryReadbackStaysZero_Failed", sb =>
        {
            Wmi(sb, 1, false);
            Optimized(onAc: false, sb);
            sb.Wmi.IgnoreSetGpuEco = true;
            Harness.AssertEqual(GpuSwitchResult.Failed, sb.Controller.AutoGpuSwitch(), "result");
        });

        Harness.Scenario("Fail_ShutdownEcoThrows_NoCrash", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("gpu_mode", "eco");
            sb.Wmi.ThrowOnSetGpuEco = true;
            sb.Controller.ApplyPendingOnShutdown();
            Harness.Assert(!sb.Wmi.EcoEnabled, "dGPU still on");
        });

        Harness.Scenario("Fail_EnableThrows_Failed", sb =>
        {
            Wmi(sb, 1, true);
            AppConfig.Set("gpu_mode", "eco");
            sb.Wmi.ThrowOnSetGpuEco = true;
            Harness.AssertEqual(GpuSwitchResult.Failed, sb.Controller.RequestModeSwitch(GpuMode.Standard), "result");
            Harness.AssertEqual("eco", Saved(), "config not changed");
        });

        Console.WriteLine();
        Console.WriteLine("--- PCI backend: pending switch and callbacks ---");

        Harness.Scenario("PciPending_EcoScheduled_ClickStandard_LiveUndo", sb =>
        {
            Pci(sb);
            sb.WriteBlockArtifacts();
            sb.WriteTrigger("eco");
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.RequestModeSwitch(GpuMode.Standard), "result");
            Harness.Assert(!sb.TriggerPresent() && !sb.ModprobePresent() && !sb.UdevPresent(), "pending Eco undone");
        });

        Harness.Scenario("PciPending_EcoScheduled_ClickEco_StillPending", sb =>
        {
            Pci(sb);
            sb.WriteBlockArtifacts();
            sb.WriteTrigger("eco");
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.RequestModeSwitch(GpuMode.Eco), "result");
            Harness.AssertEqual("eco", sb.TriggerContent(), "trigger");
            Harness.Assert(sb.ModprobePresent(), "blocks kept");
        });

        Harness.Scenario("PciPending_StandardScheduled_ClickEco_LiveEco", sb =>
        {
            Pci(sb);
            sb.WriteTrigger("standard");
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.RequestModeSwitch(GpuMode.Eco), "result");
            Harness.Assert(sb.ModprobePresent() && sb.UdevPresent(), "blocks written");
            Harness.AssertEqual("eco", sb.TriggerContent(), "trigger now eco");
        });

        Harness.Scenario("PciPending_StandardScheduled_ClickStandard_StillPending", sb =>
        {
            Pci(sb);
            sb.WriteTrigger("standard");
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.RequestModeSwitch(GpuMode.Standard), "result");
            Harness.AssertEqual("standard", sb.TriggerContent(), "trigger");
            Harness.Assert(sb.Controller.IsPendingReboot(), "pending reboot");
        });

        Harness.Scenario("Pci_DriverActive_DialogThenAfterReboot", sb =>
        {
            Pci(sb);
            sb.WriteFakeNvidiaModule();
            Harness.AssertEqual(GpuSwitchResult.DriverBlocking, sb.Controller.RequestModeSwitch(GpuMode.Eco), "click");
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ScheduleModeForReboot(GpuMode.Eco), "After Reboot");
            Harness.Assert(sb.ModprobePresent() && sb.UdevPresent(), "blocks written");
            Harness.AssertEqual("eco", sb.TriggerContent(), "trigger");
            Harness.Assert(sb.Controller.IsPendingReboot(), "pending reboot");
            Harness.AssertEqual(GpuMode.Eco, sb.Controller.GetCurrentMode(), "UI shows Eco");
        });

        Harness.Scenario("Pci_CurrentMode_IgnoresMuxAndFirmwareEco", sb =>
        {
            Pci(sb);
            sb.Wmi.MuxMode = 0;
            sb.Wmi.EcoEnabled = true;
            AppConfig.Set("gpu_auto", 1);
            Harness.AssertEqual(GpuMode.Standard, sb.Controller.GetCurrentMode(), "no blocks = Standard");
        });

        Harness.Scenario("Pci_SwitchNow_InvokesLiveTransitionCallback", sb =>
        {
            Pci(sb);
            int calls = 0;
            GPUModeControl.OnLivePciTransition = () => calls++;
            try
            {
                Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.TryReleaseAndSwitch(), "result");
                Harness.AssertEqual(1, calls, "callback calls");
            }
            finally
            {
                GPUModeControl.OnLivePciTransition = null;
            }
        });

        Harness.Scenario("SelectBackend_KeepsBlocksAndTrigger", sb =>
        {
            sb.WriteBlockArtifacts();
            sb.WriteTrigger("eco");
            GpuBackendChoice.Select(GpuBackendKind.Pci);
            Harness.Assert(sb.ModprobePresent() && sb.UdevPresent(), "blocks kept");
            Harness.AssertEqual("eco", sb.TriggerContent(), "trigger kept");
        });

        Console.WriteLine();
        Console.WriteLine("--- After Reboot: more targets ---");

        Harness.Scenario("AfterReboot_Wmi_OptimizedFromUltimate_LatchesMuxOne", sb =>
        {
            Wmi(sb, 0, false);
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ScheduleModeForReboot(GpuMode.Optimized), "result");
            Harness.AssertEqual(1, sb.Wmi.MuxMode, "MUX latched to 1");
            Harness.AssertEqual("optimized", Saved(), "config");
        });

        Harness.Scenario("AfterReboot_Wmi_Standard_RemovesStaleBlocks", sb =>
        {
            Wmi(sb, 1, false);
            sb.WriteBlockArtifacts();
            sb.WriteTrigger("eco");
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ScheduleModeForReboot(GpuMode.Standard), "result");
            Harness.Assert(!sb.ModprobePresent() && !sb.UdevPresent() && !sb.TriggerPresent(), "stale Eco artifacts removed");
            Harness.Assert(!MuxWritten(sb), "no MUX write");
        });

        Harness.Scenario("AfterReboot_Wmi_EcoTwice_SameArtifacts", sb =>
        {
            Wmi(sb, 1, false);
            sb.Controller.ScheduleModeForReboot(GpuMode.Eco);
            Harness.AssertEqual(GpuSwitchResult.RebootRequired, sb.Controller.ScheduleModeForReboot(GpuMode.Eco), "second time");
            Harness.AssertEqual("eco", sb.TriggerContent(), "trigger");
        });

        Console.WriteLine();
        Console.WriteLine("--- Mode changes that touch gpu_auto ---");

        Harness.Scenario("Optimized_ThenStandard_ClearsGpuAuto", sb =>
        {
            Wmi(sb, 1, false);
            sb.Controller.RequestModeSwitch(GpuMode.Optimized);
            Harness.Assert(AppConfig.Is("gpu_auto"), "gpu_auto set");
            sb.Controller.RequestModeSwitch(GpuMode.Standard);
            Harness.Assert(!AppConfig.Is("gpu_auto"), "gpu_auto cleared");
            Harness.AssertEqual(GpuMode.Standard, sb.Controller.GetCurrentMode(), "UI shows Standard");
        });

        Harness.Scenario("Optimized_ThenEco_ClearsGpuAuto", sb =>
        {
            Wmi(sb, 1, false);
            sb.Controller.RequestModeSwitch(GpuMode.Optimized);
            sb.Controller.RequestModeSwitch(GpuMode.Eco);
            Harness.Assert(!AppConfig.Is("gpu_auto"), "gpu_auto cleared");
            Harness.AssertEqual(GpuMode.Eco, sb.Controller.GetCurrentMode(), "UI shows Eco");
        });

        Harness.Scenario("Pending_Wmi_OptimizedSaved_MuxZero_True", sb =>
        {
            Wmi(sb, 0, false);
            AppConfig.Set("gpu_mode", "optimized");
            Harness.Assert(sb.Controller.IsPendingReboot(), "MUX change pending");
        });

        Harness.Scenario("Pending_Wmi_NothingSaved_False", sb =>
        {
            Wmi(sb, 0, true);
            Harness.Assert(!sb.Controller.IsPendingReboot(), "nothing pending");
        });

        Harness.Scenario("Startup_UnknownSavedMode_TreatedAsStandard", sb =>
        {
            Wmi(sb, 1, true);
            AppConfig.Set("gpu_mode", "turbo");
            Harness.AssertEqual(GpuSwitchResult.Applied, sb.Controller.ApplyPendingOnStartup(), "result");
            Harness.Assert(!sb.Wmi.EcoEnabled, "dGPU enabled");
        });

        Console.WriteLine();
        Console.WriteLine("--- GPU backend setting ---");

        Harness.Scenario("Backend_Values", _ =>
        {
            foreach (var (raw, want) in new[] { ("pci", GpuBackendKind.Pci), (" PCI ", GpuBackendKind.Pci), ("asus-wmi", GpuBackendKind.AsusWmi), ("ASUS-WMI", GpuBackendKind.AsusWmi), ("garbage", GpuBackendKind.AsusWmi), ("", GpuBackendKind.AsusWmi) })
            {
                AppConfig.Set("gpu_backend", raw);
                Harness.AssertEqual(want, AppConfig.GetGpuBackend(), $"gpu_backend '{raw}'");
                Harness.AssertEqual(want == GpuBackendKind.Pci, AppConfig.IsPciGpuBackend(), $"IsPciGpuBackend '{raw}'");
            }
        });

        Harness.Scenario("Backend_Unset_AsusWmi", _ =>
            Harness.AssertEqual(GpuBackendKind.AsusWmi, AppConfig.GetGpuBackend(), "default"));

        Harness.Scenario("Backend_StartupKeepsUserChoice", sb =>
        {
            foreach (var choice in new[] { "asus-wmi", "pci", "ebpf" })
            {
                AppConfig.Set("gpu_backend", choice);
                GpuBackendChoice.ResolveAtStartup(sb.Wmi, () => true);
                Harness.AssertEqual(choice, GpuBackendChoice.Name(AppConfig.GetGpuBackend()), "user choice kept");
            }
        });

        Console.WriteLine();
        Console.WriteLine("--- Keyboard GPU-mode color ---");

        Harness.Scenario("AuraGpuColor_RefreshedOnAppliedAndAlreadySet", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("aura_mode", (int)USB.AuraMode.GpuMode);
            USB.CustomRgb.Calls = 0;
            sb.Controller.RequestModeSwitch(GpuMode.Eco);
            Harness.AssertEqual(1, USB.CustomRgb.Calls, "after Applied");
            sb.Controller.RequestModeSwitch(GpuMode.Eco);
            Harness.AssertEqual(2, USB.CustomRgb.Calls, "after AlreadySet");
        });

        Harness.Scenario("AuraGpuColor_NotRefreshedWhenNothingChanged", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("aura_mode", (int)USB.AuraMode.GpuMode);
            USB.CustomRgb.Calls = 0;
            sb.WriteFakeNvidiaModule();
            sb.Controller.RequestModeSwitch(GpuMode.Eco);
            Harness.AssertEqual(0, USB.CustomRgb.Calls, "after DriverBlocking");
            sb.Wmi.ThrowOnSetGpuMuxMode = true;
            sb.Controller.RequestModeSwitch(GpuMode.Ultimate);
            Harness.AssertEqual(0, USB.CustomRgb.Calls, "after Failed");
        });

        Harness.Scenario("AuraGpuColor_OtherModeUntouched", sb =>
        {
            Wmi(sb, 1, false);
            AppConfig.Set("aura_mode", (int)USB.AuraMode.AuraStatic);
            USB.CustomRgb.Calls = 0;
            sb.Controller.RequestModeSwitch(GpuMode.Eco);
            Harness.AssertEqual(0, USB.CustomRgb.Calls, "static color stays");
        });
    }
}
