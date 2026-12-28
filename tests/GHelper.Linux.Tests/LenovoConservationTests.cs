// Lenovo conservation mode: the firmware stops at 80% on models from 2022, at 60% on older ones.

using GHelper.Linux.Platform.Linux.Lenovo;

namespace GHelper.Linux.Tests;

public static class LenovoConservationTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Lenovo conservation mode ---");

        Harness.Scenario("LenovoConservation_CapByModelYear", _ =>
        {
            foreach (var model in new[] { "LOQ 15AHP9", "Legion 5 15ARH7H", "Legion Pro 7 16IAX10H", "Legion R9000P ARX8", "Yoga 7 16IAH7", "IdeaPad Slim 3 15AMN8", "Legion Go 8APU1", "Legion Go S 8ARP1" })
                Harness.Assert(LenovoDetection.ConservesAt80(model), model + " stops at 80%");

            foreach (var model in new[] { "Legion 5 15ACH6H", "Legion 7 16ACHg6", "IdeaPad 5 15ITL05", "Lenovo YOGA 920-13IKB", "Lenovo Legion Y530-15ICH-1060", "", null })
                Harness.Assert(!LenovoDetection.ConservesAt80(model), model + " stops at 60%");
        });
    }
}
