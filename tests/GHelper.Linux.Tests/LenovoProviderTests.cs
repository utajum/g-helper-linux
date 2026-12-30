// Platform profile of a Lenovo laptop: the gamezone class node, next to the file that joins all providers.

using GHelper.Linux.Platform.Linux;
using GHelper.Linux.Platform.Linux.Lenovo;

namespace GHelper.Linux.Tests;

public static class LenovoProviderTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Lenovo profile providers ---");

        // Legion 5 15AGP11 after Fn+Q: amd-pmf keeps its profile, so the joined file reads "custom".
        Harness.Scenario("LenovoProviders_ReadsGamezoneNextToAmdPmf", _ =>
        {
            Write("firmware/acpi/platform_profile", "custom");
            Write("firmware/acpi/platform_profile_choices", "low-power balanced performance");
            Write("class/platform-profile/platform-profile-0/name", "lenovo-wmi-gamezone");
            Write("class/platform-profile/platform-profile-0/profile", "low-power");
            Write("class/platform-profile/platform-profile-1/name", "amd-pmf");
            Write("class/platform-profile/platform-profile-1/profile", "balanced");
            Harness.AssertEqual(2, new LinuxLenovoWmi().GetThrottleThermalPolicy(), "mode after Fn+Q to Quiet");
            Harness.Assert(LenovoDetection.HasCustomProfile(), "custom for the CPU power limits");
        });

        // The kernel refuses "custom" in the joined file (EINVAL).
        Harness.Scenario("LenovoProviders_WritesCustomToGamezone", _ =>
        {
            Write("firmware/acpi/platform_profile", "balanced");
            Write("firmware/acpi/platform_profile_choices", "low-power balanced performance custom");
            Write("class/platform-profile/platform-profile-0/name", "lenovo-wmi-gamezone");
            string profile = Write("class/platform-profile/platform-profile-0/profile", "balanced");
            new LinuxPowerManager().SetPlatformProfile("custom");
            Harness.AssertEqual("custom", File.ReadAllText(profile), "gamezone class node");
        });

        Directory.Delete(SysfsHelper.HostPath("/sys/firmware"), recursive: true);
        Directory.Delete(SysfsHelper.HostPath("/sys/class/platform-profile"), recursive: true);
    }

    private static string Write(string path, string value)
    {
        path = SysfsHelper.HostPath("/sys/" + path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, value);
        return path;
    }
}
