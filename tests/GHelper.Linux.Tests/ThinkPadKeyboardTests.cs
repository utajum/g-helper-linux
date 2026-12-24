// ThinkPad keyboard light: thinkpad_acpi names the LED tpacpi::kbd_backlight. Runs first: the LED path is cached.

using GHelper.Linux.Platform.Linux;
using GHelper.Linux.Platform.Linux.Lenovo;

namespace GHelper.Linux.Tests;

public static class ThinkPadKeyboardTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- ThinkPad keyboard light ---");

        Harness.Scenario("ThinkPadKeyboard_LedIsFound", _ =>
        {
            string led = Path.Combine(SysfsHelper.Leds, "tpacpi::kbd_backlight");
            Directory.CreateDirectory(led);
            File.WriteAllText(Path.Combine(led, "max_brightness"), "2\n");
            File.WriteAllText(Path.Combine(led, "brightness"), "1\n");
            var wmi = new LinuxLenovoWmi();

            Harness.AssertEqual(1, wmi.GetKeyboardBrightness(), "level");
            Harness.AssertEqual(2, wmi.KbdMaxBrightness, "levels");
            wmi.SetKeyboardBrightness(2);
            Harness.AssertEqual("2", File.ReadAllText(Path.Combine(led, "brightness")).Trim(), "new level");
        });

        Directory.Delete(SysfsHelper.Leds, recursive: true);
    }
}
