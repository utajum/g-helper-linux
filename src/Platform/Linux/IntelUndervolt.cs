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
/// Availability is CPU-vendor based (the helper loads the msr module on demand),
/// minus the BIOS projects in LockedBios. On any other BIOS, whether the firmware
/// honours the write is only known after an apply: the helper reports the decoded
/// readback and <see cref="Apply"/> verifies the offset took effect.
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

    // Newest BIOS of these projects has UnderVolt Protection or Overclocking Lock on by default (hidden setup options), so it refuses an offset.
    private static readonly HashSet<string> LockedBios = new(StringComparer.OrdinalIgnoreCase)
    {
        "A7406CMA", "B1402CVA", "B1403CTA", "B1403CVA", "B1502CVA", "B1503CTA", "B1503CVA", "B2402CVA", "B2402FVA", "B2502CVA",
        "B2502FVA", "B3402FVA", "B3404CMA", "B3404CVA", "B3404CVF", "B3405CAA", "B3405CCA", "B3405CVA", "B3406CCA", "B3406CMA",
        "B3604CMA", "B3604CVA", "B3604CVF", "B3605CAA", "B3605CCA", "B3605CVA", "B3606CCA", "B3606CMA", "B5402CVA", "B5402FVA",
        "B5404CMA", "B5404CVA", "B5404CVF", "B5405CAA", "B5405CCA", "B5405CVA", "B5406FMA", "B5604CMA", "B5604CVA", "B5604CVF",
        "B5605CAA", "B5605CCA", "B5605CVA", "B7402FVA", "B9403CVAR", "B9406CAA", "BR1104CGA", "BR1104CTA", "BR1104FGA", "BR1104FTA",
        "BR1204CGA", "BR1204CTA", "BR1204FGA", "BR1204FTA", "E1404GA", "E1404TA", "E1504GA", "E1504TA", "FX507VI", "FX507VU",
        "FX507VV", "FX507ZI4", "FX507ZU4", "FX507ZV4", "FX517ZC", "FX517ZE", "FX517ZM", "FX517ZR", "FX607VJ", "FX607VJB",
        "FX607VJG", "FX607VJR", "FX607VU", "FX608JH", "FX608JHI", "FX608JHR", "FX608JM", "FX608JMI", "FX608JMR", "FX608JP",
        "FX608JPR", "FX608LM", "FX608LMG", "FX608LP", "FX608LPG", "FX610JH", "FX610JM", "FX610JP", "FX707VI", "FX707VJ4",
        "FX707VJB", "FX707VU", "FX707VV", "FX707ZI4", "FX707ZU4", "FX707ZV4", "G533ZM", "G533ZS", "G533ZW", "G533ZX",
        "G615JH", "G615JHR", "G615JM", "G615JMR", "G615JPR", "G615LH", "G615LM", "G615LP", "G615LR", "G615LW",
        "G635LR", "G635LW", "G635LX", "G733ZM", "G733ZS", "G733ZW", "G733ZX", "G815JHR", "G815JMR", "G815JPR",
        "G815LM", "G815LP", "G815LR", "G815LW", "G835LR", "G835LW", "G835LWG", "G835LX", "G835LXG", "GU405AM",
        "GU405AP", "GU405AR", "GU405AW", "GU603HE", "GU603HM", "GU603HR", "GU603VI", "GU603VU", "GU603VV", "GU603ZEB",
        "GU603ZI", "GU603ZM", "GU603ZU", "GU603ZV", "GU603ZW", "GU604VI", "GU604VY", "GU604VZ", "GU605CM", "GU605CP",
        "GU605CR", "GU605CW", "GU605CX", "GU605MI", "GU605MU", "GU605MV", "GU605MY", "GU605MZ", "GU606AM", "GU606AP",
        "GU606AR", "GU606AW", "GU606AX", "GV601VI", "GV601VU", "GV601VV", "GX651AR", "GX651AX", "GX703HM", "GX703HR",
        "GX703HS", "GZ301VF", "GZ301VIC", "GZ301VU", "GZ301VV", "K3405VA", "K3405VC", "K3405VF", "K3405ZF", "K3504VA",
        "K3604VA", "K3605VC", "K3605VU", "K3605VV", "K3605ZC", "K3605ZF", "K3605ZU", "K3605ZV", "K3704VA", "K5404VA",
        "K5504VA", "K5504VN", "K6502VJ", "K6604JI", "K6604JV", "N6506CU", "N6506MU", "N6506MV", "P1403CVA", "P1403CVAY",
        "P1503CVA", "P1503CVAY", "P3405CVA", "P3406CCA", "P3406CMA", "P3605CVA", "P3606CCA", "P3606CMA", "P5405CAA", "P5405CSA",
        "P5406CCA", "P5605CAA", "P5606CCA", "S3407AA", "S3407CA", "S3407VA", "S3607AA", "S3607CA", "S3607VA", "S5406MA",
        "S5406SA", "S5452MA", "S5506MA", "S5606CA", "S5606MA", "S5652MA", "T3304GA", "TP3407AA", "TP3407SA", "TP3604VA",
        "TP3607AA", "TP3607SA", "TP3607SH", "UP3404VA", "UX3404VA", "UX3404VC", "UX3405CA", "UX3405MA", "UX3480AA", "UX482EAR",
        "UX482EGR", "UX5304MA", "UX5304VA", "UX5406AA", "UX5406SA", "UX5606SA", "UX564PH", "UX6404VI", "UX6404VV", "UX8406CA",
        "UX8406MA", "UX8407AA", "V3607VH", "V3607VJ", "V3607VM", "V3607VP", "V3607VU", "W730G5T", "X1404MA", "X1404MAF",
        "X1404VA", "X1404VAP", "X1404VAPB", "X1404VAPBF", "X1404VAPF", "X1405VA", "X1405VAP", "X1407AA", "X1407CA", "X1502VA",
        "X1502ZA", "X1504MA", "X1504VA", "X1504VAP", "X1504VAPB", "X1504VAPBF", "X1504VAPF", "X1505VA", "X1505ZA", "X1605EA",
        "X1605PA", "X1605VA", "X1605VAP", "X1605VAPBF", "X1605ZA", "X1607AA", "X1607CA", "X1704MAF", "X1704VA", "X1704VAP",
        "X1704VAPBF", "X1704VAPF", "X3400PA", "X3400PH", "X3500PA", "X3500PC", "X3500PH", "X7400PA", "X7400PC", "X7600PC",
    };

    public IntelUndervolt()
    {
        if (!IsGenuineIntel())
        {
            UnavailableReason = "not an Intel CPU";
            return;
        }
        // DMI bios_version is "<project>.<version>".
        if (Helpers.AppConfig.GetBiosAndModel().modelShort is { } project && LockedBios.Contains(project))
        {
            UnavailableReason = "locked by the BIOS on this model";
            Helpers.Logger.WriteLine("Intel CPU undervolt: " + UnavailableReason);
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
        if (!IsAvailable)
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
