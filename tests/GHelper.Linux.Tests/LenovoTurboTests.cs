// Turbo on Lenovo is the Performance mode; Extreme is a separate choice. The kernel names differ.

using GHelper.Linux.Platform.Linux;
using GHelper.Linux.Platform.Linux.Lenovo;

namespace GHelper.Linux.Tests;

public static class LenovoTurboTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Lenovo Turbo profile ---");

        Harness.Scenario("LenovoTurbo_IsNeverExtreme", _ =>
        {
            Write("class/platform-profile/platform-profile-0/name", "lenovo-wmi-gamezone");
            Write("class/platform-profile/platform-profile-0/profile", "balanced");

            // Linux 6.17 and 6.18, firmware with Extreme: wmi-gamezone.c maps "performance" to Extreme.
            Check("low-power balanced balanced-performance performance custom", "balanced-performance", "performance");
            Check("low-power balanced performance max-power custom", "performance", "max-power");
            Check("low-power balanced performance custom", "performance", null);
            // LenovoLegionLinux 0.0.20 next to gamezone: "balanced-performance" is its custom mode.
            Check("balanced balanced-performance performance", "performance", null);
        });

        Harness.Scenario("LenovoTurbo_KeepsPerformanceAfterAKernelUpdate", _ =>
            Harness.AssertEqual("performance", LinuxPowerManager.TryResolveSupportedProfile(
                "balanced-performance", ["low-power", "balanced", "performance", "max-power", "custom"]), "saved on 6.18"));

        Directory.Delete(SysfsHelper.HostPath("/sys/firmware"), recursive: true);
        Directory.Delete(SysfsHelper.HostPath("/sys/class/platform-profile"), recursive: true);
    }

    private static void Check(string choices, string performance, string? extreme)
    {
        Write("firmware/acpi/platform_profile_choices", choices);
        Harness.AssertEqual(performance, LenovoDetection.PerformanceProfile(), $"Performance in '{choices}'");
        Harness.AssertEqual(extreme, LenovoDetection.ExtremeProfile(), $"Extreme in '{choices}'");
    }

    private static void Write(string path, string value)
    {
        path = SysfsHelper.HostPath("/sys/" + path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, value);
    }
}
