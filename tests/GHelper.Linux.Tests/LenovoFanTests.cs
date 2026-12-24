// Fan speeds of a Lenovo laptop: the fan numbers of the kernel hwmon have gaps.

using GHelper.Linux.Platform.Linux;
using GHelper.Linux.Platform.Linux.Lenovo;

namespace GHelper.Linux.Tests;

public static class LenovoFanTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Lenovo fans ---");

        Harness.Scenario("LenovoFans_NumbersHaveGaps", _ =>
        {
            Check(1, 2, 4); // Legion R9000P ADR10, Legion Pro 7 16IAX10H
            Check(1, 4); // Yoga Pro 7 14IAH10
            Check(1, 2);
        });
    }

    private static void Check(params int[] fans)
    {
        string hwmon = SysfsHelper.HostPath("/sys/class/hwmon/hwmon0");
        Directory.CreateDirectory(hwmon);
        foreach (int fan in fans)
            File.WriteAllText(Path.Combine(hwmon, $"fan{fan}_input"), "3000\n");
        string found = string.Join(' ', LenovoSysfs.FanInputs(hwmon).Select(Path.GetFileName));
        Directory.Delete(hwmon, recursive: true);
        Harness.AssertEqual(string.Join(' ', fans.Select(fan => $"fan{fan}_input")), found, "fans in order");
    }
}
