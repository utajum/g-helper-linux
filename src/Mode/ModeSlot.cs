using GHelper.Linux.Helpers;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Mode;

/// <summary>
/// The mode that the app remembers for each power source: battery, AC adapter
/// and USB-C charger. Until a mode is set on a USB-C charger, the AC mode is used.
/// </summary>
public static class ModeSlot
{
    private const string Battery = "performance_0";
    private const string Ac = "performance_1";
    private const string UsbC = "performance_2";

    // asus-armoury charge_mode: 0 = battery, 1 = AC adapter, 2 = USB-C charger,
    // 3 = both, the AC adapter charges (AC slot).
    private const int ChargeModeUsbC = 2;

    /// <summary>Config key for the present power source.</summary>
    public static string Key() =>
        KeyFor(App.Power?.IsOnAcPower() ?? true, SysfsHelper.ReadFromAnyBackend(AsusAttributes.ChargeMode));

    /// <summary>Remembered mode for the present power source, or -1.</summary>
    public static int Read() => ReadFor(Key());

    internal static string KeyFor(bool onAc, int chargeMode) =>
        !onAc ? Battery : chargeMode == ChargeModeUsbC ? UsbC : Ac;

    internal static int ReadFor(string key)
    {
        int mode = AppConfig.Get(key, -1);
        return mode < 0 && key == UsbC ? AppConfig.Get(Ac, -1) : mode;
    }
}
