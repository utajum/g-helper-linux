// Lenovo keys: key binding of each "Ideapad extra buttons" key code.

using GHelper.Linux.Platform.Linux.Lenovo;

namespace GHelper.Linux.Tests;

public static class LenovoKeyTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Lenovo keys ---");

        Harness.Scenario("LenovoKeys_FnN_OpensAppLikeNovo", _ =>
        {
            // ideapad-laptop sends KEY_ROOT_MENU for Fn+N (WMI key 0x2a, LLT FnN).
            Harness.AssertEqual("novo", LinuxLenovoWmi.KeyBinding(0x26a), "KEY_ROOT_MENU");
            Harness.AssertEqual("novo", LinuxLenovoWmi.KeyBinding(148), "KEY_PROG1");
            Harness.AssertEqual("novo", LinuxLenovoWmi.KeyBinding(149), "KEY_PROG2");
            Harness.AssertEqual("refresh_rate", LinuxLenovoWmi.KeyBinding(0x232), "KEY_REFRESH_RATE_TOGGLE");
            Harness.AssertEqual("star", LinuxLenovoWmi.KeyBinding(364), "KEY_FAVORITES");
            Harness.AssertEqual(null, LinuxLenovoWmi.KeyBinding(248), "KEY_MICMUTE");
        });
    }
}
