namespace GHelper.Linux.Platform.Linux;

/// <summary>
/// Intel CPU undervolting via the OC voltage-offset mailbox (MSR 0x150),
/// applied to the core (plane 0) and cache (plane 2) planes through the root
/// gpu-helper "msr-uv" subcommand.
///
/// Analogous to RyzenSmu for AMD: the public surface is IsAvailable + Apply /
/// Reset, but the offset is expressed in millivolts (negative = undervolt)
/// rather than Curve Optimizer steps. Non-persistent: the MSR resets on reboot,
/// so g-helper re-applies the saved per-mode offset on each mode change (the
/// shared "auto_uv" flag).
///
/// Availability is CPU-vendor based (the helper loads the msr module on demand).
/// <see cref="IsLocked"/> reads the two firmware lock bits, which most ASUS
/// BIOSes set. Any other refusal is only known after an apply: the helper
/// reports the decoded readback and <see cref="Apply"/> verifies the offset took effect.
/// </summary>
public sealed class IntelUndervolt
{
    // Bounded undervolt-only range. -150 mV is a conservative ceiling for core
    // offsets on mobile Raptor Lake; the helper enforces the same clamp.
    public const int MinOffsetMv = -150;
    public const int MaxOffsetMv = 0;

    public bool IsAvailable { get; }
    public string UnavailableReason { get; } = "";
    public int LastReadbackMv { get; private set; }

    private string? _lockBits;

    /// <summary>
    /// True when the firmware refuses an undervolt from the OS: Overclocking
    /// Lock (MSR 0x194 bit 20) or UnderVolt Protection (MSR 0x195 bit 1) is
    /// set. False when the bits cannot be read.
    /// </summary>
    public bool IsLocked => IsLockOutput(LockBits);

    /// <summary>
    /// The helper output "oc_lock=.. uvp=..", read once without an auth
    /// prompt; empty when it cannot be read.
    /// </summary>
    public string LockBits => _lockBits ??= ReadLockBits();

    private static bool IsLockOutput(string output) =>
        ParseReadback(output, "oc_lock") == 1 || ParseReadback(output, "uvp") == 1;

    private static string ReadLockBits()
    {
        var (stdout, _, exit) = SysfsHelper.RunSudoOrPkexecEx(
            SysfsHelper.GpuHelperPath, new[] { "msr-uv", "lock" }, allowPkexec: false);
        if (exit != 0 || stdout == null)
            return "";
        string bits = stdout.Trim();
        if (IsLockOutput(bits))
            Helpers.Logger.WriteLine($"Intel CPU undervolt: locked by the firmware ({bits})");
        return bits;
    }

    public IntelUndervolt()
    {
        if (!IsGenuineIntel())
        {
            UnavailableReason = "not an Intel CPU";
            return;
        }
        IsAvailable = true;
    }

    private static bool IsGenuineIntel()
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/cpuinfo"))
            {
                if (line.StartsWith("vendor_id", StringComparison.Ordinal))
                    return line.Contains("GenuineIntel", StringComparison.Ordinal);
            }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Apply a core+cache voltage offset in mV (clamped to [-150, 0]). Returns
    /// true only when the helper readback confirms the offset took effect; a
    /// firmware-locked mailbox reads back 0 and is reported as a failure.
    /// </summary>
    public bool Apply(int mv)
    {
        if (!IsAvailable || IsLocked)
            return false;

        mv = Math.Clamp(mv, MinOffsetMv, MaxOffsetMv);
        var (stdout, stderr, exit) = SysfsHelper.RunSudoOrPkexecEx(
            SysfsHelper.GpuHelperPath, new[] { "msr-uv", mv.ToString() },
            sudoTimeoutMs: 5000, pkexecTimeoutMs: 15000);

        if (exit != 0 || stdout == null)
        {
            Helpers.Logger.WriteLine($"IntelUndervolt: msr-uv {mv} failed (exit {exit}): {stderr.Trim()}");
            return false;
        }

        int core = ParseReadback(stdout, "core");
        LastReadbackMv = core;

        // Encoding rounds at ~1 mV granularity; allow a small tolerance.
        if (core == int.MinValue || Math.Abs(core - mv) > 3)
        {
            Helpers.Logger.WriteLine(
                $"IntelUndervolt: requested {mv} mV but readback core={core} mV - mailbox may be firmware-locked");
            return false;
        }

        Helpers.Logger.WriteLine($"IntelUndervolt: applied core+cache {mv} mV (readback {core})");
        return true;
    }

    /// <summary>Restore stock voltage (offset 0).</summary>
    public bool Reset() => Apply(0);

    // Parse "core=<mv> cache=<mv>" from the helper output.
    private static int ParseReadback(string output, string key)
    {
        foreach (var tok in output.Split(
                     new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = tok.IndexOf('=');
            if (eq > 0 && tok.AsSpan(0, eq).SequenceEqual(key)
                && int.TryParse(tok.AsSpan(eq + 1), out int v))
                return v;
        }
        return int.MinValue;
    }
}
