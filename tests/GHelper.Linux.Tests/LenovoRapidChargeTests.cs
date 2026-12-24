// Lenovo rapid charge ("Fast" in charge_types) and the charge limit, which is written at each start and resume.

using GHelper.Linux.Platform.Linux;
using GHelper.Linux.Platform.Linux.Lenovo;

namespace GHelper.Linux.Tests;

public static class LenovoRapidChargeTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Lenovo rapid charge ---");

        Harness.Scenario("LenovoRapidCharge_StaysOnWithoutALimit", _ =>
        {
            string battery = Path.Combine(SysfsHelper.PowerSupply, "BAT0");
            string types = Path.Combine(battery, "charge_types");
            Directory.CreateDirectory(battery);
            File.WriteAllText(Path.Combine(battery, "type"), "Battery\n");
            File.WriteAllText(types, "[Fast] Standard Long_Life\n");
            var wmi = new LinuxLenovoWmi();

            Harness.Assert(wmi.SetBatteryChargeLimit(100), "100% is set");
            Harness.AssertEqual("[Fast] Standard Long_Life\n", File.ReadAllText(types), "100% with rapid charge on");

            wmi.SetBatteryChargeLimit(60);
            Harness.AssertEqual("Long_Life", File.ReadAllText(types), "60% with rapid charge on");

            File.WriteAllText(types, "Fast Standard [Long_Life]\n");
            wmi.SetBatteryChargeLimit(100);
            Harness.AssertEqual("Standard", File.ReadAllText(types), "100% with conservation on");
        });

        Directory.Delete(SysfsHelper.PowerSupply, recursive: true);
    }
}
