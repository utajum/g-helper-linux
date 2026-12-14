using GHelper.Linux.Platform;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Mode;

/// <summary>
/// The CPU power limits this machine can set. Some boards expose no ppt_*
/// attribute at all (Intel FX706HM, issue #365), so a limit is offered and
/// written only when it has a backend.
/// </summary>
public readonly record struct CpuPowerLimits(bool Pl1, bool Pl2, bool Fppt)
{
    public bool Any => Pl1 || Pl2 || Fppt;

    public static CpuPowerLimits For(IHardwareControl? wmi) => wmi == null
        ? default
        : new(wmi.IsPptLimitSupported(AsusAttributes.PptPl1Spl),
              wmi.IsPptLimitSupported(AsusAttributes.PptPl2Sppt),
              wmi.IsFeatureSupported(AsusAttributes.PptFppt));
}
