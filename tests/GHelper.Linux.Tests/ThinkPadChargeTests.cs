// ThinkPad battery limit: thinkpad_acpi has a start and an end threshold and refuses an end below the start.

using GHelper.Linux.Platform.Linux;
using GHelper.Linux.Platform.Linux.Lenovo;

namespace GHelper.Linux.Tests;

public static class ThinkPadChargeTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- ThinkPad charge thresholds ---");

        Harness.Scenario("ThinkPadCharge_StartGoesBelowTheLimit", _ =>
        {
            string battery = Path.Combine(SysfsHelper.PowerSupply, "BAT0");
            string start = Path.Combine(battery, "charge_control_start_threshold");
            string end = Path.Combine(battery, "charge_control_end_threshold");
            Directory.CreateDirectory(battery);
            File.WriteAllText(Path.Combine(battery, "type"), "Battery\n");
            var wmi = new LinuxLenovoWmi();

            foreach (var (startBefore, limit, startAfter) in new[]
            {
                (75, 60, 55), (80, 80, 75), (40, 80, 40), (0, 80, 0),
                (75, 100, 95), (0, 100, 0), (80, 90, 85),
            })
            {
                File.WriteAllText(start, $"{startBefore}\n");
                File.WriteAllText(end, "85\n");
                Harness.Assert(wmi.SetBatteryChargeLimit(limit), $"limit {limit}");
                Harness.AssertEqual(limit, SysfsHelper.ReadInt(end, -1), $"end, start was {startBefore}");
                Harness.AssertEqual(startAfter, SysfsHelper.ReadInt(start, -1), $"start {startBefore} with limit {limit}");
            }
        });

        Directory.Delete(SysfsHelper.PowerSupply, recursive: true);
    }
}
