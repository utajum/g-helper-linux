// Fan speeds of a Lenovo laptop: the hwmon name depends on the kernel driver.

using GHelper.Linux.Platform.Linux;
using GHelper.Linux.Platform.Linux.Lenovo;

namespace GHelper.Linux.Tests;

public static class LenovoFanNameTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Lenovo fan drivers ---");

        Harness.Scenario("LenovoFanNames_ThinkPadAndLegionModule", _ =>
        {
            // Legion 5 15AHP11: acpi_fan is there too and reads 160000 RPM.
            AddHwmon("hwmon0", "acpi_fan");
            foreach (var name in new[] { "thinkpad", "legion_hwmon" })
                Harness.AssertEqual(AddHwmon("hwmon1", name),
                    SysfsHelper.FindHwmonByNameWithFile("fan1_input", LenovoSysfs.FanHwmonNames), name);
        });

        Directory.Delete(SysfsHelper.Hwmon, recursive: true);
    }

    private static string AddHwmon(string dir, string name)
    {
        dir = Path.Combine(SysfsHelper.Hwmon, dir);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "name"), name + "\n");
        File.WriteAllText(Path.Combine(dir, "fan1_input"), "3000\n");
        return dir;
    }
}
