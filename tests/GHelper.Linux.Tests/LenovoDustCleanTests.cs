// Lenovo dust cleaning through the ideapad fan_mode attribute.

using GHelper.Linux.Platform.Linux.Lenovo;

namespace GHelper.Linux.Tests;

public static class LenovoDustCleanTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Lenovo dust cleaning ---");

        Harness.Scenario("LenovoDustClean_EndsWithAModeTheKernelTakes", _ =>
        {
            Harness.AssertEqual(0, LenovoDetection.FanModeAfterCleaning(133), "IdeaPad Pro 5 16AHP9 reads 133 for 0");
            Harness.AssertEqual(0, LenovoDetection.FanModeAfterCleaning(3), "3 is refused");
            Harness.AssertEqual(0, LenovoDetection.FanModeAfterCleaning(2), "2 is dust cleaning");
            Harness.AssertEqual(0, LenovoDetection.FanModeAfterCleaning(-1), "not readable");
            Harness.AssertEqual(1, LenovoDetection.FanModeAfterCleaning(1), "standard");
            Harness.AssertEqual(4, LenovoDetection.FanModeAfterCleaning(4), "efficient thermal dissipation");
        });
    }
}
