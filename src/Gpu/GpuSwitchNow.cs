using GHelper.Linux.Gpu.NVidia;

namespace GHelper.Linux.Gpu;

/// <summary>
/// "Switch Now" for a GPU mode that apps block: close the apps that use the
/// dGPU, then release the driver and switch. The main window button and
/// "ghelper --gpu eco --force" both run it.
/// </summary>
public static class GpuSwitchNow
{
    /// <summary>
    /// A live switch is possible when the dGPU does not drive the screen
    /// (MUX 0, Ultimate) and either eBPF blocks the apps or the session is
    /// Wayland (on X11, Xorg keeps nvidia_drm loaded).
    /// </summary>
    public static bool Possible(int muxMode, bool bpf, bool wayland) =>
        muxMode != 0 && (bpf || wayland);

    /// <summary>The apps that keep the dGPU busy, from a fresh scan (the
    /// privileged scan caches up to 5 s). With eBPF, the apps it allows keep
    /// the dGPU and are not listed.</summary>
    public static IReadOnlyList<NvidiaHolder> Holders()
    {
        NvidiaProcessScanner.InvalidateScanCache();
        return Scan();
    }

    private static IReadOnlyList<NvidiaHolder> Scan() =>
        Helpers.AppConfig.IsBpfGpuBackend()
            ? Block.GpuBlockControl.HoldersToClose()
            : NvidiaProcessScanner.ScanHolders();

    /// <summary>
    /// Sends SIGTERM, then SIGKILL, to the apps on the dGPU. When one is
    /// still running, returns DriverBlocking with those apps and switches
    /// nothing; else returns the result of the switch. Blocks; call it off
    /// the UI thread.
    /// </summary>
    public static (GpuSwitchResult Result, IReadOnlyList<NvidiaHolder> Survivors) Run(GPUModeControl gpu, GpuMode target)
    {
        var snapshot = Holders();
        Helpers.Logger.WriteLine($"GpuSwitchNow: snapshot={snapshot.Count}");
        NvidiaProcessScanner.KillHoldersGracefulThenForce(snapshot, out var survivors);
        Helpers.Logger.WriteLine($"GpuSwitchNow: snapshot-accounting survivors={survivors.Count}");

        Thread.Sleep(300);
        var stillAlive = Scan();
        Helpers.Logger.WriteLine($"GpuSwitchNow: verify-scan stillAlive={stillAlive.Count}");
        if (stillAlive.Count > 0)
            return (GpuSwitchResult.DriverBlocking, stillAlive);

        return (gpu.TryReleaseAndSwitch(target), []);
    }
}
