using GHelper.Linux.Helpers;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Gpu;

/// <summary>dGPU side of an XG Mobile switch: the firmware swaps the internal dGPU and the dock GPU behind one root port.</summary>
internal static class XgMobileGpu
{
    /// <summary>
    /// Before the switch: keep the root port awake (while it is runtime-suspended
    /// the firmware call hangs ~30 s and fails), unload the dGPU driver and drop
    /// its PCI nodes. False when the driver stays loaded.
    /// </summary>
    internal static bool Release()
    {
        DgpuPci.WakeBridge();
        if (DgpuPci.Find() == null)
            return true;
        if (!DgpuDriver.TryRelease())
            return false;
        DgpuPci.DropNodes();
        return true;
    }

    /// <summary>After the switch: rescan until a dGPU shows up, then load its driver. False when none comes up.</summary>
    internal static bool Attach()
    {
        bool docked = IsDocked();
        // The firmware can leave the internal dGPU off after the dock turns off.
        if (!docked && AppConfig.GetString("gpu_mode") != "eco" && App.Wmi?.GetGpuEco() == true)
            App.Wmi.SetGpuEco(false);
        for (int i = 0; i < 3 && DgpuPci.Find() == null; i++)
        {
            SysfsHelper.WriteAttribute("/sys/bus/pci/rescan", "1");
            DgpuPci.WaitForNode(5000);
        }
        bool ok = DgpuPci.Find() != null && DgpuDriver.Load();
        // Internal dGPU back: it and the root port may autosuspend again.
        if (ok && !docked)
            DgpuPci.SetRuntimePmAuto();
        DgpuDriver.RestartStoppedHolderServices();
        if (ok)
        {
            NVidia.LinuxNvidiaGpuControl.ResetSmiBreaker();
            NVidia.GpuQueryGate.Resume();
        }
        else
            NVidia.GpuQueryGate.Hold("XG Mobile switch");
        Logger.WriteLine($"XGMobile: dGPU {(ok ? "ready" : "missing")} after switch (docked={docked})");
        return ok;
    }

    /// <summary>
    /// 2021 Flow X13 (GV301Q): resume from s2idle freezes while the dock is on,
    /// unless amd_pmc is unbound. Unbind it while the dock is on and bind it back
    /// when the dock is off. The cost is no deep S0i3 sleep while docked.
    /// </summary>
    internal static void SyncSleepFix(bool allowPkexec = true)
    {
        string driver = SysfsHelper.HostPath("/sys/bus/platform/drivers/amd_pmc");
        if (!AppConfig.ContainsModel("GV301Q") || !Directory.Exists(driver))
            return;
        bool bound = Directory.EnumerateFileSystemEntries(driver, "AMD*:*").Any();
        bool docked = IsDocked();
        if (docked != bound)
            return;
        string verb = docked ? "unbind" : "bind";
        var r = SysfsHelper.RunSudoOrPkexec(SysfsHelper.GpuHelperPath, new[] { "amd-pmc", verb },
            sudoTimeoutMs: 5000, allowPkexec: allowPkexec);
        Logger.WriteLine($"XGMobile: amd-pmc {verb} {(r != null ? "OK" : "FAILED")}");
    }

    private static bool IsDocked() => SysfsHelper.ReadFromAnyBackend(AsusAttributes.EgpuEnable, 0) > 0;
}
