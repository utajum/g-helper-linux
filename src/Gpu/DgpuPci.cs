using GHelper.Linux.Helpers;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Gpu;

// Mirror of supergfxctl pci_device.rs:673 (iter.rev() unbind before power change).
internal record UnbindRecord(string Bdf, string DriverName);

/// <summary>The dGPU on the PCI bus: discovery, slot and bridge cache, and privileged bus operations.</summary>
internal static class DgpuPci
{
    private sealed record Display(string Dev, string Vendor, string Class)
    {
        public string Bdf => Path.GetFileName(Dev);
        public bool IsGraphics => Class.StartsWith("0x0300", StringComparison.Ordinal)
            || Class.StartsWith("0x0302", StringComparison.Ordinal)
            || (Vendor == "0x1002" && Class.StartsWith("0x0380", StringComparison.Ordinal));
        public bool IsIntelIgpu => Vendor == "0x8086" && Bdf.EndsWith(":00:02.0", StringComparison.Ordinal);
        public bool BehindAmdSwitch => ParentVendor(Dev) == "0x1002";
        public bool HasPanel => SysfsHelper.HasInternalDisplay(Dev);
        public bool BootVga => SysfsHelper.ReadInt(Path.Combine(Dev, "boot_vga"), 0) == 1;
        public bool DrivesPanel => HasPanel || BootVga;
    }

    private static Display[] Displays()
    {
        string devices = SysfsHelper.HostPath("/sys/bus/pci/devices");
        if (!Directory.Exists(devices))
            return [];

        try
        {
            return Directory.EnumerateDirectories(devices)
                .Select(dev => (Dev: dev, Class: SysfsHelper.ReadAttribute(Path.Combine(dev, "class")) ?? ""))
                .Where(d => d.Class.StartsWith("0x03", StringComparison.Ordinal))
                .Select(d => new Display(d.Dev, SysfsHelper.ReadAttribute(Path.Combine(d.Dev, "vendor"))?.ToLowerInvariant() ?? "", d.Class))
                .OrderByDescending(d => d.Vendor == "0x10de")
                .ThenBy(d => d.Bdf, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception ex)
        {
            Logger.WriteLine($"GPUModeControl: PCI display scan failed: {ex.Message}");
            return [];
        }
    }

    // In Ultimate the dGPU owns both boot_vga and eDP. A dark Radeon beside
    // NVIDIA is not evidence of a second dGPU. A Radeon switch or a separate
    // integrated display controller identifies a discrete Radeon even then.
    private static bool IsAmdDgpu(Display gpu, Display[] displays)
    {
        if (gpu.BehindAmdSwitch)
            return displays.Length > 1 || !gpu.DrivesPanel;
        if (displays.Length == 1)
            return !gpu.DrivesPanel && ParentVendor(gpu.Dev) != "0x1022";
        if (displays.Any(d => d.IsIntelIgpu))
            return !gpu.BootVga || gpu.HasPanel
                || displays.Any(d => d.IsIntelIgpu && d.HasPanel)
                || SysfsHelper.ReadFromAnyBackend(AsusAttributes.GpuMuxMode) == 0;

        // Without a Radeon switch, two AMD functions can trade the same panel
        // across boots, while latching gpu_mux_mode changes sysfs before reboot.
        // Lock identity per boot + panel owner so a post-latch MUX read cannot
        // flip classification onto the dark iGPU.
        if (displays.Length == 2 && displays.All(d => d.Vendor == "0x1002"))
        {
            var other = displays[0] == gpu ? displays[1] : displays[0];
            if (other.BehindAmdSwitch)
                return false;
            return ResolveSwitchlessDualAmd(displays) == gpu.Bdf;
        }
        return !gpu.DrivesPanel && displays.Any(d => d != gpu && (d.Vendor is "0x1002" or "0x8086")
            && !d.BehindAmdSwitch && d.DrivesPanel);
    }

    private const string DgpuBootDualAmdKey = "dgpu_boot_dual_amd";

    private static readonly string CurrentBootId = ReadBootId();

    private static string ReadBootId()
    {
        try
        {
            string id = File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim();
            if (!string.IsNullOrEmpty(id))
                return id;
        }
        catch { }
        return $"pid-{Environment.ProcessId}";
    }

    private static string? ResolveSwitchlessDualAmd(Display[] displays, int? muxOverride = null)
    {
        var panel = displays.FirstOrDefault(d => d.DrivesPanel);
        var dark = displays.FirstOrDefault(d => !d.DrivesPanel);
        if (panel == null || dark == null)
            return null;

        string? stored = AppConfig.GetString(DgpuBootDualAmdKey);
        if (!string.IsNullOrEmpty(stored))
        {
            string[] parts = stored.Split('|');
            if (parts.Length == 3 && parts[0] == CurrentBootId && parts[1] == panel.Bdf
                && (parts[2] == panel.Bdf || parts[2] == dark.Bdf))
                return parts[2];
        }

        int mux = muxOverride is >= 0 ? muxOverride.Value : SysfsHelper.ReadFromAnyBackend(AsusAttributes.GpuMuxMode);
        string dgpuBdf = mux == 0 ? panel.Bdf : dark.Bdf;
        if (mux >= 0)
            AppConfig.Set(DgpuBootDualAmdKey, $"{CurrentBootId}|{panel.Bdf}|{dgpuBdf}");
        return dgpuBdf;
    }

    /// <summary>Snapshot pre-latch switchless dual-AMD identity before writing a new MUX mode.</summary>
    internal static void RememberDualAmdIdentity(Func<int> readCurrentMux)
    {
        var displays = Displays();
        if (displays.Length == 2 && displays.All(d => d.Vendor == "0x1002" && !d.BehindAmdSwitch))
            ResolveSwitchlessDualAmd(displays, readCurrentMux());
    }

    /// <summary>Find a discrete VGA, 3D, or AMD other-display (0x0380) function, even before its driver binds.
    /// Classify against the whole bus before applying a vendor filter.</summary>
    internal static (string bdf, string vendor)? Find(string? onlyVendor = null)
        => FindDisplay(Displays(), onlyVendor) is { } gpu ? (gpu.Bdf, gpu.Vendor) : null;

    /// <summary>The eBPF filter must leave the iGPU and the current panel owner visible.</summary>
    internal static string? FindHideable() => FindDisplay(Displays(), hideable: true)?.Bdf;

    private static Display? FindDisplay(Display[] displays, string? onlyVendor = null, bool hideable = false)
    {
        try
        {
            foreach (var gpu in displays)
            {
                if (!gpu.IsGraphics || (onlyVendor != null && !gpu.Vendor.Equals(onlyVendor, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (gpu.Vendor == "0x1002" && !IsAmdDgpu(gpu, displays))
                    continue;
                if (hideable ? CanHide(gpu, displays) : gpu.Vendor is "0x10de" or "0x1002")
                    return gpu;
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine($"GPUModeControl: FindDgpuPciDevice failed: {ex.Message}");
        }
        return null;
    }

    internal static (string? Slot, bool BlockDriver) AmdEcoTarget()
    {
        try
        {
            var displays = Displays();
            if (displays.Length is not (1 or 2))
                return default;

            bool fallback = displays.Length >= 2
                && !displays.Any(d => d.Vendor == "0x10de")
                && !displays.Any(d => d.Vendor == "0x1002" && d.BehindAmdSwitch);

            string? slot = null, igpuVendor = null, igpuSlot = null;
            foreach (var d in displays)
            {
                if (d.Vendor is not ("0x1002" or "0x8086"))
                    continue;
                // The MUX may already be latched to hybrid while the dGPU still owns eDP.
                // Older Radeons without an AMD PCIe switch fall back to the non-boot / non-panel check.
                if (d.Vendor == "0x1002" && (d.BehindAmdSwitch || (fallback && !d.DrivesPanel)))
                {
                    if (d.Class is "0x030000" or "0x030200" or "0x038000")
                        slot = Path.GetFileNameWithoutExtension(d.Bdf);
                }
                else
                {
                    igpuVendor = d.Vendor;
                    igpuSlot = Path.GetFileNameWithoutExtension(d.Bdf);
                }
            }
            if (igpuVendor == null)
                return default;
            if (displays.Length == 1)
                slot = GpuBootFiles.PreviousAmdSlot();
            if (slot == null || slot == igpuSlot
                || !System.Text.RegularExpressions.Regex.IsMatch(slot, @"^0000:[0-9a-f]{2}:[01][0-9a-f]$"))
                return default;
            return (slot, igpuVendor == "0x8086");
        }
        catch (Exception ex)
        {
            Logger.WriteLine($"GPUModeControl: AMD Eco detection failed: {ex.Message}");
            return default;
        }
    }

    private static bool CanHide(Display gpu, Display[] displays)
    {
        if (gpu.IsIntelIgpu || gpu.HasPanel)
            return false;
        // Hybrid G14: NVIDIA reports boot_vga=1 but the iGPU (possibly class 0x0380) has the panel.
        return !gpu.BootVga || (gpu.Vendor == "0x10de" && displays.Any(d => d != gpu && d.HasPanel));
    }

    /// <summary>AMD dGPU with a DRM card. Eco and XG Mobile can change the bus between calls.</summary>
    internal static string? FindAmd(bool hideable = false)
    {
        var gpu = FindDisplay(Displays(), "0x1002", hideable);
        return gpu != null && Directory.Exists(Path.Combine(gpu.Dev, "drm")) ? gpu.Bdf : null;
    }

    /// <summary>
    /// Find NVIDIA dGPU PCI address by walking the nvidia driver's bound devices.
    /// Returns null if nvidia is unbound (e.g., dGPU in Eco mode).
    /// </summary>
    internal static string? FindNvidiaBound()
    {
        try
        {
            string driverDir = "/sys/bus/pci/drivers/nvidia";
            if (!Directory.Exists(driverDir))
                return null;

            foreach (var item in Directory.GetFileSystemEntries(driverDir))
            {
                string name = Path.GetFileName(item);
                if (System.Text.RegularExpressions.Regex.IsMatch(name, @"^[0-9a-f]{4}:[0-9a-f]{2}:[0-9a-f]{2}\.[0-9]$"))
                    return name;
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine($"GPUModeControl: FindNvidiaPciAddress failed: {ex.Message}");
        }
        return null;
    }

    /// <summary>Reading runtime_status never wakes the device. Null when absent or unreadable.</summary>
    internal static string? RuntimeStatus()
        => FindDisplay(Displays()) is { } gpu ? SysfsHelper.ReadAttribute(Path.Combine(gpu.Dev, "power/runtime_status")) : null;

    /// <summary>The dGPU drives the panel and no other GPU is on the bus: a CPU without an iGPU.</summary>
    internal static bool IsOnlyGpu()
    {
        try
        {
            return Displays() is [var gpu] && gpu.IsGraphics && gpu.DrivesPanel
                && (gpu.Vendor == "0x10de" || (gpu.Vendor == "0x1002" && gpu.BehindAmdSwitch));
        }
        catch { return false; }
    }

    // Radeon switch ports use 0x1002, AMD CPU bridges use 0x1022.
    private static string? ParentVendor(string dev)
    {
        string? parent = Path.GetDirectoryName(new DirectoryInfo(dev).ResolveLinkTarget(true)?.FullName);
        return parent == null ? null : SysfsHelper.ReadAttribute(Path.Combine(parent, "vendor"))?.ToLowerInvariant();
    }

    /// <summary>Read power/runtime_status for a PCI device. Returns "active"/"suspended"/etc.</summary>
    internal static string ReadRuntimeStatus(string pciAddr)
    {
        string path = SysfsHelper.HostPath($"/sys/bus/pci/devices/{pciAddr}/power/runtime_status");
        return SysfsHelper.ReadAttribute(path) ?? "active";
    }

    /// <summary>Number of PCI functions with a display class (0x03xxxx: VGA,
    /// 3D, other display controllers). Vendor-agnostic, driver not needed.</summary>
    internal static int CountDisplayFunctions() => Displays().Length;

    /// <summary>
    /// dGPU graphics function is on the bus but no driver is bound to it.
    /// Happens when an Eco release fails halfway (the PCI unbind completed
    /// after our timeout, so the rollback never rebound it).
    /// </summary>
    internal static bool PresentButDriverless()
    {
        var dev = Find();
        if (dev == null)
            return false;
        return !Directory.Exists(SysfsHelper.HostPath($"/sys/bus/pci/devices/{dev.Value.bdf}/driver"));
    }

    /// <summary>
    /// Bind any driverless dGPU PCI function back to its driver. The normal
    /// rescan path auto-probes, so this no-ops then; it only acts in the
    /// recovery case where the device stayed on the bus unbound (modprobe
    /// alone does not re-probe an already-enumerated device).
    /// </summary>
    internal static void EnsureBound(string gfxBdf, bool isAmd)
    {
        string gfxDriver = isAmd ? "amdgpu" : "nvidia";
        foreach (var node in Functions(gfxBdf))
        {
            string devDir = SysfsHelper.HostPath($"/sys/bus/pci/devices/{node}");
            if (Directory.Exists(Path.Combine(devDir, "driver")))
                continue;

            string cls = SysfsHelper.ReadAttribute(Path.Combine(devDir, "class")) ?? "";
            string? driver = null;
            if (cls.StartsWith("0x0300", StringComparison.Ordinal)
                || cls.StartsWith("0x0302", StringComparison.Ordinal)
                || (isAmd && cls.StartsWith("0x0380", StringComparison.Ordinal)))
                driver = gfxDriver;
            else if (cls.StartsWith("0x0403", StringComparison.Ordinal))
                driver = "snd_hda_intel";
            if (driver == null)
                continue;

            Logger.WriteLine($"GPUModeControl: {node} driverless (class {cls}) - binding to {driver}");
            bool ok = RunPciAction("pci-bind", driver, node, sudoTimeoutMs: 15000);
            Logger.WriteLine($"GPUModeControl: bind {node} -> {driver} = {(ok ? "OK" : "FAILED")}");
        }
    }

    /// <summary>Poll for the dGPU node without running the escalation ladder.</summary>
    internal static bool WaitForNode(int timeoutMs)
    {
        int waited = 0;
        while (waited < timeoutMs)
        {
            if (Find() != null)
                return true;
            Thread.Sleep(500);
            waited += 500;
        }
        return false;
    }

    /// <summary>
    /// Poll for the dGPU with an escalating recovery ladder. Beyond the basic
    /// slot-power + rescan loop, three increasingly aggressive steps fire while
    /// the device stays missing:
    ///   4s  wake the parent root port (power/control=on) - a runtime-suspended
    ///       bridge in D3cold enumerates nothing on rescan, the most common
    ///       cause of "NVRM: No NVIDIA GPU found" loops after Eco
    ///   8s  bounce dgpu_disable 1 -> 0 so the firmware re-runs its power-on
    ///       sequence from scratch
    ///   12s remove the bridge from the device tree and rescan - full fresh
    ///       re-enumeration of the hierarchy, clears stale config state
    /// </summary>
    internal static bool WaitForDevice(int timeoutMs, Action bounceFirmware)
    {
        int waited = 0;
        int attempt = 0;
        bool bridgeWoken = false, disableBounced = false, bridgeReset = false;
        while (waited < timeoutMs)
        {
            if (Find() != null)
            {
                Logger.WriteLine($"GPUModeControl: dGPU present after {waited}ms ({attempt} rescan(s))");
                return true;
            }

            if (waited >= 4000 && !bridgeWoken)
            {
                bridgeWoken = true;
                WakeBridge();
            }
            else if (waited >= 8000 && !disableBounced)
            {
                disableBounced = true;
                bounceFirmware();
            }
            else if (waited >= 12000 && !bridgeReset)
            {
                bridgeReset = true;
                ResetBridge();
            }

            // Re-assert slot power (idempotent) then re-trigger enumeration;
            // SetGpuEco already did the first rescan.
            PowerOnSlot();
            SysfsHelper.WriteAttribute("/sys/bus/pci/rescan", "1");
            attempt++;
            Thread.Sleep(1000);
            waited += 1000;
        }
        return Find() != null;
    }

    /// Escalation step 1: force the dGPU's parent root port out of runtime
    /// suspend. While the bridge sits in D3cold its link is down and a bus
    /// rescan cannot see the dGPU at all.
    internal static void WakeBridge()
    {
        string? bridge = ResolveBridge();
        if (string.IsNullOrEmpty(bridge))
        {
            Logger.WriteLine("GPUModeControl: escalation - bridge unknown, cannot wake");
            return;
        }
        string status = SysfsHelper.ReadAttribute(
            SysfsHelper.HostPath($"/sys/bus/pci/devices/{bridge}/power/runtime_status"))?.Trim() ?? "?";
        Logger.WriteLine($"GPUModeControl: escalation - waking bridge {bridge} (runtime_status={status})");
        RunPciPower(bridge!, "on");
    }

    /// Escalation step 3 (last resort): drop the parent root port from the
    /// device tree and rescan. The rescan re-discovers the bridge from the
    /// root complex and re-enumerates everything behind it from scratch,
    /// clearing any stale state that blocked the dGPU from re-appearing.
    internal static void ResetBridge()
    {
        string? bridge = ResolveBridge();
        if (string.IsNullOrEmpty(bridge))
        {
            Logger.WriteLine("GPUModeControl: escalation - bridge unknown, cannot reset");
            return;
        }
        if (!Directory.Exists(SysfsHelper.HostPath($"/sys/bus/pci/devices/{bridge}")))
        {
            Logger.WriteLine($"GPUModeControl: escalation - bridge {bridge} not in device tree, rescan only");
            SysfsHelper.WriteAttribute("/sys/bus/pci/rescan", "1");
            return;
        }
        Logger.WriteLine($"GPUModeControl: escalation - removing bridge {bridge} + full rescan");
        RunPciRemove(bridge!);
        Thread.Sleep(500);
        SysfsHelper.WriteAttribute("/sys/bus/pci/rescan", "1");
    }

    private const string DgpuSlotKey = "dgpu_pci_slot";

    private const string DgpuBridgeKey = "dgpu_pci_bridge";

    private const string DgpuBdfKey = "dgpu_pci_bdf";

    private const string DgpuSlotMissKey = "dgpu_slot_miss";

    private static void ClearCache()
    {
        AppConfig.Remove(DgpuSlotKey);
        AppConfig.Remove(DgpuBridgeKey);
        AppConfig.Remove(DgpuBdfKey);
        AppConfig.Set(DgpuSlotMissKey, 0);
    }

    // Never carry a bridge or slot across a change of GPU. In Eco a real
    // cached dGPU is absent; a cached address occupied by the iGPU is stale.
    private static string? ResolveBdf()
    {
        string? cached = AppConfig.GetString(DgpuBdfKey);
        var displays = Displays();
        string? bdf = FindDisplay(displays)?.Bdf;
        if (cached == bdf)
            return bdf;

        if (bdf != null || (!string.IsNullOrEmpty(cached) && displays.Any(d => d.Bdf == cached)))
            ClearCache();
        if (bdf != null)
            AppConfig.Set(DgpuBdfKey, bdf);
        return bdf;
    }

    internal static void CacheSlot()
    {
        try
        {
            ResolveSlot();
            ResolveBridge();
            ValidateCacheAtStartup();
        }
        catch (Exception ex) { Logger.WriteLine($"GPUModeControl: CacheDgpuSlotIfPresent failed: {ex.Message}"); }
    }

    /// <summary>
    /// Once per app start: age out a dGPU cache that no longer matches this
    /// machine (config imported from another system, or hardware swap).
    /// While the dGPU is merely hidden (Eco artifacts / validated slot) the
    /// cache is legitimate and the counter resets. After 3 consecutive
    /// starts with no evidence, the cached keys are dropped so
    /// <see cref="GPUModeControl.HasSecondGpu"/> stops reporting a phantom dGPU.
    /// </summary>
    private static void ValidateCacheAtStartup()
    {
        if (string.IsNullOrEmpty(AppConfig.GetString(DgpuSlotKey))
            && string.IsNullOrEmpty(AppConfig.GetString(DgpuBdfKey)))
            return;

        bool evidence = Find() != null
            || GpuBootFiles.EcoBlocksPresent()
            || ValidatedSlotCached();
        if (evidence)
        {
            if (AppConfig.Get(DgpuSlotMissKey, 0) != 0)
                AppConfig.Set(DgpuSlotMissKey, 0);
            return;
        }

        int misses = AppConfig.Get(DgpuSlotMissKey, 0) + 1;
        if (misses < 3)
        {
            AppConfig.Set(DgpuSlotMissKey, misses);
            Logger.WriteLine($"GPUModeControl: cached dGPU slot unverified ({misses}/3)");
            return;
        }
        ClearCache();
        Logger.WriteLine("GPUModeControl: cleared stale dGPU cache (no dGPU evidence on 3 consecutive starts)");
    }

    /// <summary>
    /// The dGPU's parent PCI bridge (root port), resolved live while the device
    /// is present and cached in config so recovery can target the bridge even
    /// after the dGPU vanished from the bus (Eco, failed re-enable).
    /// </summary>
    internal static string? ResolveBridge()
    {
        string? bdf = ResolveBdf();
        if (!string.IsNullOrEmpty(bdf))
        {
            try
            {
                var devDir = new DirectoryInfo(SysfsHelper.HostPath($"/sys/bus/pci/devices/{bdf}"));
                string real = devDir.ResolveLinkTarget(true)?.FullName ?? devDir.FullName;
                string parent = Path.GetFileName(Path.GetDirectoryName(real) ?? "");
                // Parent must itself be a BDF (root port); the top-level
                // "pci0000:00" host bridge node is not removable/powerable.
                if (parent.Contains(':') && parent.Contains('.'))
                {
                    if (AppConfig.GetString(DgpuBridgeKey) != parent)
                    {
                        AppConfig.Set(DgpuBridgeKey, parent);
                        Logger.WriteLine($"GPUModeControl: cached dGPU parent bridge {parent} (bdf {bdf})");
                    }
                    return parent;
                }
            }
            catch (Exception ex)
            {
                Logger.WriteLine($"GPUModeControl: ResolveDgpuBridge failed: {ex.Message}");
            }
        }
        return AppConfig.GetString(DgpuBridgeKey);
    }

    internal static string? ResolveSlot()
    {
        string? bdf = ResolveBdf();
        if (!string.IsNullOrEmpty(bdf))
        {
            string? slot = FindSlot(bdf!);
            if (!string.IsNullOrEmpty(slot))
            {
                if (AppConfig.GetString(DgpuSlotKey) != slot)
                {
                    AppConfig.Set(DgpuSlotKey, slot!);
                    Logger.WriteLine($"GPUModeControl: cached dGPU PCIe slot {slot} (bdf {bdf})");
                }
                return slot;
            }
        }
        return AppConfig.GetString(DgpuSlotKey);
    }

    /// <summary>
    /// True when the cached dGPU slot refers to THIS machine: the slot dir
    /// exists and its address matches the cached dGPU BDF. Old configs that
    /// predate the BDF cache fall back to slot-dir existence only.
    /// </summary>
    internal static bool ValidatedSlotCached()
    {
        string? slot = AppConfig.GetString(DgpuSlotKey);
        if (string.IsNullOrEmpty(slot))
            return false;
        string slotDir = SysfsHelper.HostPath($"/sys/bus/pci/slots/{slot}");
        if (!Directory.Exists(slotDir))
            return false;
        string? cachedBdf = AppConfig.GetString(DgpuBdfKey);
        if (string.IsNullOrEmpty(cachedBdf))
            return true; // legacy cache: slot presence is all we have
        string addr = SysfsHelper.ReadAttribute(Path.Combine(slotDir, "address")) ?? "";
        return addr.Length > 0
            && cachedBdf.StartsWith(addr, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Find the PCIe slot whose address matches the dGPU BDF. Slot addresses are
    /// the function-less form (e.g. "0000:01:00"), so the dGPU BDF
    /// "0000:01:00.0" starts with it.
    /// </summary>
    private static string? FindSlot(string bdf)
    {
        try
        {
            string slotsDir = SysfsHelper.HostPath("/sys/bus/pci/slots");
            if (!Directory.Exists(slotsDir))
                return null;
            foreach (var dir in Directory.GetDirectories(slotsDir))
            {
                string addrPath = Path.Combine(dir, "address");
                if (!File.Exists(addrPath))
                    continue;
                string addr = File.ReadAllText(addrPath).Trim();
                if (addr.Length > 0 && bdf.StartsWith(addr, StringComparison.OrdinalIgnoreCase))
                    return Path.GetFileName(dir);
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine($"GPUModeControl: FindDgpuSlot failed: {ex.Message}");
        }
        return null;
    }

    /// <summary>
    /// Write 1 to the dGPU PCIe slot's power file via gpu-helper (root-only), so
    /// the pciehp controller powers the slot and trains the link. Idempotent:
    /// skips when already powered, no-op (logs) when the slot is unknown.
    /// </summary>
    internal static void PowerOnSlot()
    {
        string? slot = ResolveSlot();
        if (string.IsNullOrEmpty(slot))
        {
            Logger.WriteLine("GPUModeControl: dGPU PCIe slot unknown - cannot assert slot power (rescan only)");
            return;
        }
        int cur = SysfsHelper.ReadInt(SysfsHelper.HostPath($"/sys/bus/pci/slots/{slot}/power"), -1);
        if (cur == 1)
            return;
        bool ok = RunSlotPower(slot!, "1");
        Logger.WriteLine($"GPUModeControl: slot-power {slot} = 1 ({(ok ? "OK" : "FAILED")}) [was {cur}]");
    }

    /// <summary>Cut slot power after dgpu_disable=1 as extra insurance.</summary>
    internal static void PowerOffSlot()
    {
        string? slot = ResolveSlot();
        if (string.IsNullOrEmpty(slot))
            return;
        int cur = SysfsHelper.ReadInt(SysfsHelper.HostPath($"/sys/bus/pci/slots/{slot}/power"), -1);
        if (cur == 0)
            return;
        bool ok = RunSlotPower(slot!, "0");
        Logger.WriteLine($"GPUModeControl: slot-power {slot} = 0 ({(ok ? "OK" : "FAILED")}) [was {cur}]");
    }

    private static bool RunSlotPower(string slot, string value)
    {
        var r = SysfsHelper.RunSudoOrPkexec(
            SysfsHelper.GpuHelperPath, new[] { "slot-power", slot, value },
            sudoTimeoutMs: 10000, pkexecTimeoutMs: 60000);
        return r != null;
    }

    internal static List<UnbindRecord> BoundFunctions(string dgpuBdf)
    {
        // dgpuBdf = "0000:01:00.0" -> prefix "0000:01:00"
        int dotIx = dgpuBdf.LastIndexOf('.');
        if (dotIx < 0)
            return new List<UnbindRecord>();
        string prefix = dgpuBdf.Substring(0, dotIx);

        string root = SysfsHelper.HostPath("/sys/bus/pci/devices/");
        var results = new List<UnbindRecord>();
        if (!Directory.Exists(root))
            return results;

        foreach (var dir in Directory.GetDirectories(root))
        {
            string bdf = Path.GetFileName(dir);
            if (!bdf.StartsWith(prefix + ".", StringComparison.Ordinal))
                continue;

            string driverLink = Path.Combine(dir, "driver");
            if (!Directory.Exists(driverLink))
            {
                Logger.WriteLine($"GPUModeControl: {bdf} no driver bound, skipping");
                continue;
            }
            string? driverName = null;
            try
            { driverName = Path.GetFileName(new DirectoryInfo(driverLink).ResolveLinkTarget(true)?.FullName ?? ""); }
            catch { }
            if (string.IsNullOrEmpty(driverName))
            {
                Logger.WriteLine($"GPUModeControl: {bdf} could not resolve driver symlink, skipping");
                continue;
            }
            results.Add(new UnbindRecord(bdf, driverName));
        }
        results.Sort((a, b) => string.CompareOrdinal(a.Bdf, b.Bdf));
        return results;
    }

    /// <summary>
    /// All PCI function nodes of the dGPU (e.g. 0000:01:00.0/.1/.2/.3),
    /// regardless of whether a driver is bound. Used to apply runtime-PM
    /// (power/control) to every function after a Standard re-enable.
    /// </summary>
    private static List<string> Functions(string dgpuBdf)
    {
        var results = new List<string>();
        int dotIx = dgpuBdf.LastIndexOf('.');
        string prefix = dotIx < 0 ? dgpuBdf : dgpuBdf.Substring(0, dotIx);
        string root = SysfsHelper.HostPath("/sys/bus/pci/devices/");
        if (!Directory.Exists(root))
            return results;
        foreach (var dir in Directory.GetDirectories(root))
        {
            string bdf = Path.GetFileName(dir);
            if (bdf.StartsWith(prefix + ".", StringComparison.Ordinal))
                results.Add(bdf);
        }
        results.Sort(StringComparer.Ordinal);
        return results;
    }

    internal static bool RunPciAction(string action, string driver, string bdf, int sudoTimeoutMs = 10000)
    {
        var r = SysfsHelper.RunSudoOrPkexec(
            SysfsHelper.GpuHelperPath, new[] { action, driver, bdf },
            sudoTimeoutMs: sudoTimeoutMs, pkexecTimeoutMs: 60000);
        return r != null;
    }

    internal static bool RunPciRemove(string bdf)
    {
        var r = SysfsHelper.RunSudoOrPkexec(
            SysfsHelper.GpuHelperPath, new[] { "pci-remove", bdf },
            sudoTimeoutMs: 10000, pkexecTimeoutMs: 60000);
        return r != null;
    }

    private static bool RunPciPower(string bdf, string value)
    {
        var r = SysfsHelper.RunSudoOrPkexec(
            SysfsHelper.GpuHelperPath, new[] { "pci-power", bdf, value },
            sudoTimeoutMs: 5000, pkexecTimeoutMs: 30000);
        return r != null;
    }

    /// <summary>
    /// Set power/control=auto on every dGPU PCI function after Standard
    /// re-enable so the device can runtime-suspend when idle (supergfxctl
    /// set_runtime_pm Auto). Best-effort - never fails the switch.
    /// </summary>
    internal static void SetRuntimePmAuto()
    {
        string? bdf = Find()?.bdf;
        if (string.IsNullOrEmpty(bdf))
            return;
        foreach (var node in Functions(bdf!))
        {
            if (File.Exists(SysfsHelper.HostPath($"/sys/bus/pci/devices/{node}/power/control")))
                RunPciPower(node, "auto");
        }

        // The recovery ladder may have forced the parent bridge to power/control=on;
        // return it to the kernel default so the link can runtime-suspend again.
        string? bridge = ResolveBridge();
        if (!string.IsNullOrEmpty(bridge)
            && File.Exists(SysfsHelper.HostPath($"/sys/bus/pci/devices/{bridge}/power/control")))
            RunPciPower(bridge!, "auto");
    }

    /// <summary>
    /// Remove all dGPU PCI functions from the bus. Reduces power draw on
    /// systems without firmware dgpu_disable. The udev rule prevents
    /// re-enumeration on rescan; live-standard reverses this.
    /// </summary>
    internal static void RemoveFunctions()
    {
        var displays = Displays();
        var dev = FindDisplay(displays);
        if (dev == null || !CanHide(dev, displays))
        {
            Logger.WriteLine("GPUModeControl: PciRemoveDgpuFunctions - no removable dGPU on bus");
            return;
        }

        ResolveSlot();
        ResolveBridge();

        foreach (var node in Functions(dev.Bdf))
        {
            Logger.WriteLine($"GPUModeControl: PCI-removing {node}");
            RunPciRemove(node);
        }
    }

    /// <summary>
    /// Drop the dGPU PCI nodes right before writing dgpu_disable=1.
    /// Firmware cuts the rail but leaves the devices enumerated, and their
    /// sysfs attributes are kernel-cached, so the next Standard switch sees a
    /// live-looking node, loads nvidia against a dead GPU and gets
    /// "fell off the bus". Removing first makes re-appearance after rescan a
    /// real signal. Best-effort - never blocks the Eco write.
    /// </summary>
    internal static void DropNodes()
    {
        if (SysfsHelper.IsTestMode)
            return;
        try
        { RemoveFunctions(); }
        catch (Exception ex)
        { Logger.WriteLine($"GPUModeControl: DropDgpuPciNodes failed: {ex.Message}"); }
    }
}
