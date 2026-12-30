using System;
using GHelper.Linux.Helpers;

namespace GHelper.Linux.Gpu.NVidia;

/// <summary>
/// Proactive pause gate for the app's own GPU telemetry. An nvidia-smi spawned
/// while the driver is being unbound/unloaded opens /dev/nvidia* and becomes a
/// holder itself; killed on its timeout mid-ioctl it can wedge in D-state and
/// block rmmod forever. GPU mode switches pause BEFORE touching the driver and
/// resume once the dGPU is back (or let the window expire after Eco).
/// </summary>
public static class GpuQueryGate
{
    private static DateTime _pausedUntilUtc = DateTime.MinValue;
    private static bool _held;
    private static int _stuckPid;

    public static bool IsPaused => _held || DateTime.UtcNow < _pausedUntilUtc || IsStuckAlive();

    public static void Pause(TimeSpan duration, string reason)
    {
        _pausedUntilUtc = DateTime.UtcNow + duration;
        Logger.WriteLine($"GpuQueryGate: GPU queries paused for {duration.TotalSeconds:0}s ({reason})");
    }

    /// <summary>
    /// Push the pause deadline out, never in. A recovery that takes longer than
    /// its opening budget refreshes the window as it makes progress, so the
    /// gate cannot expire while the driver is still in flux. Leaves Hold() set.
    /// </summary>
    public static void Extend(TimeSpan duration, string reason)
    {
        var target = DateTime.UtcNow + duration;
        if (target <= _pausedUntilUtc)
            return;
        _pausedUntilUtc = target;
        Logger.WriteLine($"GpuQueryGate: pause extended {duration.TotalSeconds:0}s ({reason})");
    }

    /// <summary>
    /// Pause with no expiry, for a dGPU that failed to re-initialise. Every
    /// query against it spawns an nvidia-smi that blocks until its timeout, so
    /// a timed pause just resumes the spam. Cleared by Resume() on the next
    /// successful mode switch.
    /// </summary>
    public static void Hold(string reason)
    {
        _held = true;
        Logger.WriteLine($"GpuQueryGate: GPU queries held ({reason})");
    }

    /// <summary>
    /// Pause for as long as this nvidia-smi is still there. A wedged driver
    /// keeps it in uninterruptible sleep, and every later one would block behind it.
    /// </summary>
    public static void PauseWhileAlive(int pid) => _stuckPid = pid;

    private static bool IsStuckAlive()
    {
        int pid = _stuckPid;
        if (pid == 0)
            return false;
        try
        {
            if (File.ReadAllText($"/proc/{pid}/comm").Trim() == "nvidia-smi")
                return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // gone, or not ours
        Interlocked.CompareExchange(ref _stuckPid, 0, pid); // another thread can have set a new one
        return false;
    }

    public static void Resume()
    {
        _held = false;
        _stuckPid = 0;
        _pausedUntilUtc = DateTime.MinValue;
        Logger.WriteLine("GpuQueryGate: GPU queries resumed");
    }
}
