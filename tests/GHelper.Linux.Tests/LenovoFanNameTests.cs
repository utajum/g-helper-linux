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
            string hwmon = Path.Combine(SysfsHelper.Hwmon, "hwmon0");
            Directory.CreateDirectory(hwmon);
            File.WriteAllText(Path.Combine(hwmon, "fan1_input"), "3000\n");
            foreach (var name in new[] { "thinkpad", "legion_hwmon" })
            {
                File.WriteAllText(Path.Combine(hwmon, "name"), name + "\n");
                Harness.AssertEqual(hwmon, SysfsHelper.FindHwmonByNameWithFile("fan1_input", LenovoSysfs.FanHwmonNames), name);
            }
        });

        Directory.Delete(SysfsHelper.Hwmon, recursive: true);
    }
}
