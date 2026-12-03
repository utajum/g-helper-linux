// Key codes without a scan code: the keyboard brightness keys map to the
// legacy events for down (197) and up (196).

using GHelper.Linux.Input;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Tests;

public static class HotkeyMapTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Hotkey map ---");

        Harness.Scenario("HotkeyMap_KeyboardBrightnessKeys", _ =>
        {
            Harness.AssertEqual(197, LinuxAsusWmi.MapLinuxKeyToLegacyEvent(EvdevInterop.KEY_KBDILLUMDOWN), "brightness down");
            Harness.AssertEqual(196, LinuxAsusWmi.MapLinuxKeyToLegacyEvent(EvdevInterop.KEY_KBDILLUMUP), "brightness up");
        });
    }
}
