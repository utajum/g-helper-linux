// Lenovo "custom" platform profile: the firmware takes CPU power limits only there.

using GHelper.Linux.Helpers;
using GHelper.Linux.Platform.Linux.Lenovo;

namespace GHelper.Linux.Tests;

public static class LenovoCustomProfileTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Lenovo custom profile ---");

        Harness.Scenario("LenovoCustomProfile_UdevRuleOpensClassNode", _ =>
        {
            // The kernel refuses "custom" in /sys/firmware/acpi/platform_profile (EINVAL).
            string rules = File.ReadAllText(Path.Combine(HoverHelpTests.RepoRoot(), "install", "90-ghelper.rules"));
            string lenovo = rules.Split("#@section ").Single(s => s.StartsWith("lenovo\n"));
            Harness.Assert(lenovo.Contains("SUBSYSTEM==\"platform-profile\", ATTR{name}==\"lenovo-wmi-gamezone\"")
                && lenovo.Contains("chmod 0666 $sys$devpath/profile'"), "rule for the gamezone class node");
        });

        Harness.Scenario("LenovoCustomProfile_KeepsTheAppMode", _ =>
        {
            AppConfig.Set("mode_base_3", 1);
            foreach (var (mode, expected) in new[] { (0, 0), (1, 1), (2, 2), (3, 1) })
            {
                AppConfig.Set("performance_mode", mode);
                Harness.AssertEqual(expected, LinuxLenovoWmi.MapProfileToMode("custom"), $"custom in mode {mode}");
            }
        });
    }
}
