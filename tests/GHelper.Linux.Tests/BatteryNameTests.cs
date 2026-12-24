// Battery maker and model: some firmware gives a byte buffer, which the kernel shows as hex text.

using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Tests;

public static class BatteryNameTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Battery name ---");

        Harness.Scenario("BatteryName_HexBytes", _ =>
        {
            // IdeaPad Gaming 3 15ACH6
            Harness.AssertEqual("SMP", SysfsHelper.DecodeHexBytes("0x53 0x4D 0x50 0x00 0x32 0x30 0x32 0x30 0x00 0x00 0x00 0x00"), "maker");
            Harness.AssertEqual("L20M3PC2", SysfsHelper.DecodeHexBytes("0x4C 0x32 0x30 0x4D 0x33 0x50 0x43 0x32"), "model");
            Harness.AssertEqual("L20M3PC2", SysfsHelper.DecodeHexBytes("0x4C 0x32 0x30 0x4D 0x33 0x50 0x43 0x32 0x00 0x00 0x00 0x00 0x0"), "cut at 63 characters");
            foreach (var text in new[] { "L23B4PK4", "5B10W51826 0x41", "0x41-X", "", null })
                Harness.AssertEqual(text, SysfsHelper.DecodeHexBytes(text), "other text");
        });
    }
}
