// Tiny test framework. Each scenario is a static method returning bool;
// the runner orchestrates fresh state, prints results, and exits non-zero
// when any scenario fails. No xUnit, no MSTest - single binary, fast to
// run from CI or the dev loop.

using GHelper.Linux.Gpu;
using GHelper.Linux.Helpers;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Tests;

public static class Harness
{
    public static int Passed;
    public static int Failed;
    public static readonly List<string> FailedNames = new();

    /// <summary>Per-test sandbox state. Disposed at scenario end.</summary>
    public sealed class Sandbox : IDisposable
    {
        public string TempRoot { get; }
        public string ConfigDir { get; }
        public FakeAsusWmi Wmi { get; }
        public FakePowerManager Power { get; }
        public FakeBlockOps BlockOps { get; }
        public GPUModeControl Controller { get; }
        /// <summary>Monitor plugged into a dGPU port.</summary>
        public bool ExternalDisplay;

        public Sandbox(string scenarioName)
        {
            // GHELPER_TEST_ROOT is read once by SysfsHelper, so we
            // cannot vary it per scenario. Place
            // all scenarios under a shared root that was set before the
            // first SUT touch (see Program.Main).
            string root = Environment.GetEnvironmentVariable("GHELPER_TEST_ROOT")
                ?? throw new InvalidOperationException("GHELPER_TEST_ROOT not set - Program.Main must set it before any SysfsHelper access");
            TempRoot = root;

            // Wipe every test path so each scenario starts clean.
            string etcGhelper = Path.Combine(TempRoot, "etc", "ghelper");
            string etcModprobe = Path.Combine(TempRoot, "etc", "modprobe.d");
            string etcUdev = Path.Combine(TempRoot, "etc", "udev", "rules.d");
            Directory.CreateDirectory(etcGhelper);
            Directory.CreateDirectory(etcModprobe);
            Directory.CreateDirectory(etcUdev);
            foreach (var d in new[] { etcGhelper, etcModprobe, etcUdev })
                foreach (var f in Directory.EnumerateFiles(d))
                    File.Delete(f);

            // Wipe simulated sysfs / module / proc trees consumed by the
            // LinuxAsusWmi GPU-panel-visibility probes so each scenario
            // starts with no NVIDIA device, no nvidia/nouveau module, and
            // no /proc/sys/kernel/osrelease hint. Tests opt in to each via
            // WriteFakeNvidiaPciDevice() / WriteFakeNvidiaModule() /
            // WriteFakeNvidiaModuleOnDisk(). Cache is invalidated below so
            // the probes re-read the fresh state.
            string sysBusPci = Path.Combine(TempRoot, "sys", "bus", "pci", "devices");
            string sysPciTree = Path.Combine(TempRoot, "sys", "devices", "pci0000:00");
            string sysBusPciSlots = Path.Combine(TempRoot, "sys", "bus", "pci", "slots");
            string sysModule = Path.Combine(TempRoot, "sys", "module");
            string libModules = Path.Combine(TempRoot, "lib", "modules");
            string procKernel = Path.Combine(TempRoot, "proc", "sys", "kernel");
            string sysPlatform = Path.Combine(TempRoot, "sys", "devices", "platform");
            string sysKernel = Path.Combine(TempRoot, "sys", "kernel");
            string sysFwAttr = Path.Combine(TempRoot, "sys", "class", "firmware-attributes");
            foreach (var d in new[] { sysBusPci, sysPciTree, sysBusPciSlots, sysModule, libModules, procKernel, sysPlatform, sysKernel, sysFwAttr })
            {
                if (Directory.Exists(d))
                    Directory.Delete(d, recursive: true);
                Directory.CreateDirectory(d);
            }
            LinuxAsusWmi.InvalidateGpuPresenceCache();
            Gpu.Block.DgpuPowerMonitor.ForgetBdf();

            // Fresh per-scenario config directory.
            ConfigDir = Path.Combine(TempRoot, "config", scenarioName);
            if (Directory.Exists(ConfigDir))
                Directory.Delete(ConfigDir, recursive: true);
            Directory.CreateDirectory(ConfigDir);
            AppConfig.ResetForTest(ConfigDir);

            Wmi = new FakeAsusWmi();
            Power = new FakePowerManager();
            BlockOps = new FakeBlockOps();
            // Always install the seam so no scenario can shell out to the
            // real privileged helper by accident.
            Gpu.Block.GpuBlockControl.TestOps = BlockOps;
            Gpu.Block.GpuBlockCapability.TestCaps = null;
            // Model the display topology too, or results would depend on
            // whatever monitors the machine running the tests has plugged in.
            ExternalDisplay = false;
            Gpu.Block.DgpuDisplay.TestOverride = () => ExternalDisplay;
            Controller = new GPUModeControl(Wmi, Power);
        }

        public void Dispose() { /* Per-scenario state is reset on next ctor */ }

        // Convenience helpers -------------------------------------------------

        public string ModprobePath => GpuBootFiles.ModprobeBlockPath;
        public string UdevPath => GpuBootFiles.UdevRemovePath;
        public string TriggerPath => GpuBootFiles.TriggerPath;
        public string BackendPath => GpuBootFiles.BackendPath;

        public string PersistentPath => GpuBootFiles.PersistentTriggerPath;

        public bool ModprobePresent() => File.Exists(ModprobePath);
        public bool UdevPresent() => File.Exists(UdevPath);
        public bool TriggerPresent() => File.Exists(TriggerPath);
        public bool BackendPresent() => File.Exists(BackendPath);
        public bool PersistentPresent() => File.Exists(PersistentPath);
        public string TriggerContent() => File.Exists(TriggerPath) ? File.ReadAllText(TriggerPath).Trim() : "";
        public string BackendContent() => File.Exists(BackendPath) ? File.ReadAllText(BackendPath).Trim() : "";
        public string PersistentContent() => File.Exists(PersistentPath) ? File.ReadAllText(PersistentPath).Trim() : "";

        public void WriteBlockArtifacts()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ModprobePath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(UdevPath)!);
            File.WriteAllText(ModprobePath, "# test fixture\n");
            File.WriteAllText(UdevPath, "# test fixture\n");
        }

        public void WriteTrigger(string mode)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TriggerPath)!);
            File.WriteAllText(TriggerPath, mode);
        }

        public void WriteBackend(string backend)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(BackendPath)!);
            File.WriteAllText(BackendPath, backend);
        }

        // ---- LinuxAsusWmi.IsPciBackendUsable fixtures ---------------------
        //
        // The GPU-panel-visibility probes scan three independent disk
        // locations: PCI bus, /sys/module, and /lib/modules. Each scenario
        // explicitly composes the state it wants by calling the helpers
        // below. After every state change call InvalidateGpuPresenceCache
        // so the next probe reads fresh data.

        /// <summary>
        /// Place a fake NVIDIA VGA-class device under the sandbox PCI bus.
        /// Mirrors what /sys/bus/pci/devices/0000:01:00.0 looks like for a
        /// real RTX dGPU. The scan keys off vendor 0x10de and class 0x0300xx.
        /// </summary>
        public void WriteFakeNvidiaPciDevice()
        {
            string dev = Path.Combine(TempRoot, "sys", "bus", "pci", "devices", "0000:01:00.0");
            Directory.CreateDirectory(dev);
            File.WriteAllText(Path.Combine(dev, "vendor"), "0x10de\n");
            File.WriteAllText(Path.Combine(dev, "class"), "0x030000\n");
            LinuxAsusWmi.InvalidateGpuPresenceCache();
        }

        /// <summary>
        /// Simulate the post-Eco udev hot-remove state: no NVIDIA device
        /// under /sys/bus/pci/devices. This is the default sandbox state
        /// (the constructor wipes the tree) so call this only when you
        /// want to be explicit about it.
        /// </summary>
        public void RemoveFakeNvidiaPciDevice()
        {
            string dev = Path.Combine(TempRoot, "sys", "bus", "pci", "devices", "0000:01:00.0");
            if (Directory.Exists(dev))
                Directory.Delete(dev, recursive: true);
            LinuxAsusWmi.InvalidateGpuPresenceCache();
        }

        /// <summary>
        /// Simulate the nvidia kernel module being loaded right now
        /// (driver bound). The probe checks <c>/sys/module/nvidia</c> as
        /// a presence test.
        /// </summary>
        public void WriteFakeNvidiaModule()
        {
            Directory.CreateDirectory(Path.Combine(TempRoot, "sys", "module", "nvidia"));
            LinuxAsusWmi.InvalidateGpuPresenceCache();
        }

        /// <summary>
        /// Simulate the nvidia .ko being installed on disk but not yet
        /// loaded. The probe walks <c>/lib/modules/&lt;release&gt;</c>.
        /// </summary>
        public void WriteFakeNvidiaModuleOnDisk()
        {
            // Use a fixed release so we don't depend on the host kernel.
            string release = "test-kernel-1.0";
            string osreleaseDir = Path.Combine(TempRoot, "proc", "sys", "kernel");
            Directory.CreateDirectory(osreleaseDir);
            File.WriteAllText(Path.Combine(osreleaseDir, "osrelease"), release + "\n");
            string updates = Path.Combine(TempRoot, "lib", "modules", release, "updates");
            Directory.CreateDirectory(updates);
            File.WriteAllText(Path.Combine(updates, "nvidia.ko"), "fake module\n");
            LinuxAsusWmi.InvalidateGpuPresenceCache();
        }

        // ---- GPU topology fixtures (HasSecondGpu) -------------------------

        /// <summary>nouveau.ko on disk, the way every distro kernel ships
        /// it, including iGPU-only machines. Weak dGPU evidence by design.</summary>
        public void WriteFakeNouveauOnDisk()
        {
            string release = "test-kernel-1.0";
            string osreleaseDir = Path.Combine(TempRoot, "proc", "sys", "kernel");
            Directory.CreateDirectory(osreleaseDir);
            File.WriteAllText(Path.Combine(osreleaseDir, "osrelease"), release + "\n");
            string nouveau = Path.Combine(TempRoot, "lib", "modules", release,
                "kernel", "drivers", "gpu", "drm", "nouveau");
            Directory.CreateDirectory(nouveau);
            File.WriteAllText(Path.Combine(nouveau, "nouveau.ko.zst"), "fake module\n");
            LinuxAsusWmi.InvalidateGpuPresenceCache();
        }

        /// <summary>AMD iGPU: boot display, VGA class, vendor 0x1002.</summary>
        public void WriteFakeAmdIgpuDevice()
        {
            string dev = Path.Combine(TempRoot, "sys", "bus", "pci", "devices", "0000:e2:00.0");
            Directory.CreateDirectory(dev);
            File.WriteAllText(Path.Combine(dev, "vendor"), "0x1002\n");
            File.WriteAllText(Path.Combine(dev, "class"), "0x030000\n");
            File.WriteAllText(Path.Combine(dev, "boot_vga"), "1\n");
            LinuxAsusWmi.InvalidateGpuPresenceCache();
        }

        /// <summary>AMD iGPU without boot_vga (Ally class): only the connected eDP panel marks it.</summary>
        public void WriteFakeAmdIgpuPanelOnly()
        {
            string dev = Path.Combine(TempRoot, "sys", "bus", "pci", "devices", "0000:e2:00.0");
            string conn = Path.Combine(dev, "drm", "card0", "card0-eDP-1");
            Directory.CreateDirectory(conn);
            File.WriteAllText(Path.Combine(dev, "vendor"), "0x1002\n");
            File.WriteAllText(Path.Combine(dev, "class"), "0x030000\n");
            File.WriteAllText(Path.Combine(conn, "status"), "connected\n");
            LinuxAsusWmi.InvalidateGpuPresenceCache();
        }

        /// <summary>Hybrid G14: the NVIDIA card reports boot_vga=1, the panel is on an AMD iGPU of class 0x0380.</summary>
        public void WriteFakeHybridBootVgaNvidia()
        {
            WriteFakeNvidiaPciDevice();
            string devices = Path.Combine(TempRoot, "sys", "bus", "pci", "devices");
            File.WriteAllText(Path.Combine(devices, "0000:01:00.0", "boot_vga"), "1\n");
            string dev = Path.Combine(devices, "0000:65:00.0");
            string conn = Path.Combine(dev, "drm", "card0", "card0-eDP-1");
            Directory.CreateDirectory(conn);
            File.WriteAllText(Path.Combine(dev, "vendor"), "0x1002\n");
            File.WriteAllText(Path.Combine(dev, "class"), "0x038000\n");
            File.WriteAllText(Path.Combine(conn, "status"), "connected\n");
            LinuxAsusWmi.InvalidateGpuPresenceCache();
        }

        /// <summary>asus-nb-wmi platform device: the laptop counts as ASUS.</summary>
        public void WriteFakeAsusPlatform()
            => Directory.CreateDirectory(Path.Combine(TempRoot, "sys", "devices", "platform", "asus-nb-wmi"));

        /// <summary>ASUS attribute in asus-armoury firmware-attributes, or in asus-nb-wmi when legacy.</summary>
        public void WriteFakeAsusAttr(string name, bool legacy = false)
        {
            string path = legacy
                ? Path.Combine(TempRoot, "sys", "devices", "platform", "asus-nb-wmi", name)
                : Path.Combine(TempRoot, "sys", "class", "firmware-attributes", "asus-armoury", "attributes", name, "current_value");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "1\n");
        }

        /// <summary>Intel iGPU: boot display at 00:02.0, vendor 0x8086.</summary>
        public void WriteFakeIntelIgpuDevice()
        {
            string dev = Path.Combine(TempRoot, "sys", "bus", "pci", "devices", "0000:00:02.0");
            Directory.CreateDirectory(dev);
            File.WriteAllText(Path.Combine(dev, "vendor"), "0x8086\n");
            File.WriteAllText(Path.Combine(dev, "class"), "0x030000\n");
            File.WriteAllText(Path.Combine(dev, "boot_vga"), "1\n");
            LinuxAsusWmi.InvalidateGpuPresenceCache();
        }

        /// <summary>AMD dGPU: non-boot VGA function with a DRM card (RX 6800S class).</summary>
        public void WriteFakeAmdDgpuDevice()
        {
            string dev = LinkAmdDgpu();
            Directory.CreateDirectory(Path.Combine(dev, "drm", "card1"));
            File.WriteAllText(Path.Combine(dev, "vendor"), "0x1002\n");
            File.WriteAllText(Path.Combine(dev, "class"), "0x030000\n");
            File.WriteAllText(Path.Combine(dev, "boot_vga"), "0\n");
            LinuxAsusWmi.InvalidateGpuPresenceCache();
        }

        /// <summary>NVIDIA card as the only GPU (AMD CPU without an iGPU):
        /// boot display, eDP panel connected, card awake.</summary>
        public void WriteFakeNvidiaOnlyGpu()
        {
            string dev = Path.Combine(TempRoot, "sys", "bus", "pci", "devices", "0000:01:00.0");
            string conn = Path.Combine(dev, "drm", "card1", "card1-eDP-1");
            Directory.CreateDirectory(conn);
            Directory.CreateDirectory(Path.Combine(dev, "power"));
            File.WriteAllText(Path.Combine(dev, "vendor"), "0x10de\n");
            File.WriteAllText(Path.Combine(dev, "class"), "0x030000\n");
            File.WriteAllText(Path.Combine(dev, "boot_vga"), "1\n");
            File.WriteAllText(Path.Combine(conn, "status"), "connected\n");
            File.WriteAllText(Path.Combine(dev, "power", "runtime_status"), "active\n");
            LinuxAsusWmi.InvalidateGpuPresenceCache();
        }

        /// <summary>Radeon card as the only GPU (TUF A16 FA617NSR: Ryzen 7 7435HS, RX 7600S):
        /// boot display with the eDP panel, behind the card's own PCIe switch
        /// (AMD/ATI upstream and downstream ports), linked from the bus list as in sysfs.</summary>
        public void WriteFakeAmdOnlyGpu()
        {
            string dev = LinkAmdDgpu();
            string conn = Path.Combine(dev, "drm", "card1", "card1-eDP-1");
            Directory.CreateDirectory(conn);
            File.WriteAllText(Path.Combine(dev, "vendor"), "0x1002\n");
            File.WriteAllText(Path.Combine(dev, "class"), "0x030000\n");
            File.WriteAllText(Path.Combine(dev, "boot_vga"), "1\n");
            File.WriteAllText(Path.Combine(conn, "status"), "connected\n");
            LinuxAsusWmi.InvalidateGpuPresenceCache();
        }

        public string LinkAmdDgpu()
        {
            string bridge = Path.Combine(TempRoot, "sys", "devices", "pci0000:00", "0000:00:01.1");
            string up = Path.Combine(bridge, "0000:01:00.0");
            string down = Path.Combine(up, "0000:02:00.0");
            string dev = Path.Combine(down, "0000:03:00.0");
            Directory.CreateDirectory(dev);
            File.WriteAllText(Path.Combine(bridge, "vendor"), "0x1022\n");
            File.WriteAllText(Path.Combine(up, "vendor"), "0x1002\n");
            File.WriteAllText(Path.Combine(down, "vendor"), "0x1002\n");
            File.CreateSymbolicLink(Path.Combine(TempRoot, "sys", "bus", "pci", "devices", "0000:03:00.0"),
                "../../../devices/pci0000:00/0000:00:01.1/0000:01:00.0/0000:02:00.0/0000:03:00.0");
            return dev;
        }

        /// <summary>Second display-class function from a vendor the dGPU
        /// scan does not know (Intel Arc): only the class count sees it.</summary>
        public void WriteFakeIntelDisplayDevice()
        {
            string dev = Path.Combine(TempRoot, "sys", "bus", "pci", "devices", "0000:03:00.0");
            Directory.CreateDirectory(dev);
            File.WriteAllText(Path.Combine(dev, "vendor"), "0x8086\n");
            File.WriteAllText(Path.Combine(dev, "class"), "0x038000\n");
            File.WriteAllText(Path.Combine(dev, "boot_vga"), "0\n");
            LinuxAsusWmi.InvalidateGpuPresenceCache();
        }

        /// <summary>PCIe slot dir with an address file, as pciehp exposes.</summary>
        public void WriteFakeSlot(string slot, string address)
        {
            string dir = Path.Combine(TempRoot, "sys", "bus", "pci", "slots", slot);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "address"), address + "\n");
        }
    }

    public static void Scenario(string name, Action<Sandbox> body)
    {
        try
        {
            using var sb = new Sandbox(name);
            body(sb);
            Console.WriteLine($"  PASS  {name}");
            Passed++;
        }
        catch (AssertException ex)
        {
            Console.WriteLine($"  FAIL  {name}");
            Console.WriteLine($"        {ex.Message}");
            Failed++;
            FailedNames.Add(name);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  ERROR {name}: {ex.GetType().Name}: {ex.Message}");
            Console.WriteLine(ex.StackTrace);
            Failed++;
            FailedNames.Add(name);
        }
    }

    public static void Assert(bool cond, string message)
    {
        if (!cond)
            throw new AssertException(message);
    }

    public static void AssertEqual<T>(T expected, T actual, string what)
    {
        if (!Equals(expected, actual))
            throw new AssertException($"{what}: expected {expected}, got {actual}");
    }
}

public sealed class AssertException : Exception
{
    public AssertException(string message) : base(message) { }
}
