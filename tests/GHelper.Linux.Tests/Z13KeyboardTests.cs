// Z13 detachable keyboard: when the lighting is sent again, from fake sysfs and
// procfs trees under the test root.

using GHelper.Linux.Input;
using GHelper.Linux.USB;

namespace GHelper.Linux.Tests;

public static class Z13KeyboardTests
{
    private static string Root => Environment.GetEnvironmentVariable("GHELPER_TEST_ROOT")!;
    private static string HidDevices => Path.Combine(Root, "sys", "bus", "hid", "devices");
    private static string LidDir => Path.Combine(Root, "proc", "acpi", "button", "lid", "LID");

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Z13 keyboard ---");

        Harness.Scenario("Z13Keyboard_ReattachSendsLighting", _ =>
        {
            Settle("0003:0B05:1A30.0001", "open");
            int start = Aura.Reapplied;

            Keyboard();
            Ticks(2);
            Harness.AssertEqual(start, Aura.Reapplied, "after detach");

            Keyboard("0003:0B05:1A30.0002", "0003:0B05:1A30.0003");
            Ticks(1);
            Harness.AssertEqual(start, Aura.Reapplied, "after one reading");
            Ticks(1);
            Harness.AssertEqual(start + 1, Aura.Reapplied, "after attach");
            Ticks(2);
            Harness.AssertEqual(start + 1, Aura.Reapplied, "no change");
        });

        // New device names without a detached reading, as after a resume.
        Harness.Scenario("Z13Keyboard_NewDeviceNamesSendLighting", _ =>
        {
            Settle("0003:0B05:1A30.0004", "open");
            int start = Aura.Reapplied;

            Keyboard("0003:0B05:1A30.0005");
            Ticks(2);
            Harness.AssertEqual(start + 1, Aura.Reapplied, "after new names");
        });

        Harness.Scenario("Z13Keyboard_ShortDropIgnored", _ =>
        {
            Settle("0003:0B05:1A30.0006", "open");
            int start = Aura.Reapplied;

            Keyboard();
            Ticks(1);
            Keyboard("0003:0B05:1A30.0006");
            Ticks(2);
            Harness.AssertEqual(start, Aura.Reapplied, "after a short drop");
        });

        Harness.Scenario("Z13Keyboard_LidOpenSendsLighting", _ =>
        {
            Settle("0003:0B05:1A30.0007", "open");
            int start = Aura.Reapplied;

            Lid("closed");
            Ticks(1);
            Harness.AssertEqual(start, Aura.Reapplied, "after lid close");
            Lid("open");
            Ticks(1);
            Harness.AssertEqual(start + 1, Aura.Reapplied, "after lid open");
            Ticks(1);
            Harness.AssertEqual(start + 1, Aura.Reapplied, "lid stays open");
        });

        Harness.Scenario("Z13Keyboard_OtherHidDevicesIgnored", _ =>
        {
            Settle("0003:0B05:1A30.0008", "open");
            int start = Aura.Reapplied;

            Keyboard("0003:0B05:1A30.0008", "0003:0B05:18C6.0009");
            Ticks(2);
            Harness.AssertEqual(start, Aura.Reapplied, "after the lightbar appears");
        });
    }

    // Known state: the keyboard and lid as given, confirmed by two readings.
    private static void Settle(string keyboard, string lid)
    {
        Keyboard(keyboard);
        Lid(lid);
        Ticks(2);
    }

    private static void Keyboard(params string[] names)
    {
        if (Directory.Exists(HidDevices))
            Directory.Delete(HidDevices, recursive: true);
        Directory.CreateDirectory(HidDevices);
        foreach (var name in names)
            Directory.CreateDirectory(Path.Combine(HidDevices, name));
    }

    private static void Lid(string state)
    {
        Directory.CreateDirectory(LidDir);
        File.WriteAllText(Path.Combine(LidDir, "state"), $"state:      {state}\n");
    }

    private static void Ticks(int n)
    {
        for (int i = 0; i < n; i++)
            Z13Keyboard.Tick();
    }
}
