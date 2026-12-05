// Remembered mode for each power source: battery, AC adapter, USB-C charger.

using GHelper.Linux.Helpers;
using GHelper.Linux.Mode;

namespace GHelper.Linux.Tests;

public static class ModeSlotTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Mode slot ---");

        Harness.Scenario("ModeSlot_KeyByPowerSource", _ =>
        {
            Harness.AssertEqual("performance_0", ModeSlot.KeyFor(onAc: false, chargeMode: 0), "battery");
            Harness.AssertEqual("performance_1", ModeSlot.KeyFor(onAc: true, chargeMode: 1), "AC adapter");
            Harness.AssertEqual("performance_2", ModeSlot.KeyFor(onAc: true, chargeMode: 2), "USB-C charger");
            Harness.AssertEqual("performance_1", ModeSlot.KeyFor(onAc: true, chargeMode: -1), "no charge_mode");
        });

        Harness.Scenario("ModeSlot_UsbCUsesAcModeUntilSet", _ =>
        {
            string usbC = ModeSlot.KeyFor(onAc: true, chargeMode: 2);
            string ac = ModeSlot.KeyFor(onAc: true, chargeMode: 1);
            Harness.AssertEqual(-1, ModeSlot.ReadFor(usbC), "nothing saved");

            AppConfig.Set(ac, 1);
            Harness.AssertEqual(1, ModeSlot.ReadFor(usbC), "USB-C before its own mode");

            AppConfig.Set(usbC, 2);
            Harness.AssertEqual(2, ModeSlot.ReadFor(usbC), "USB-C after its own mode");
            Harness.AssertEqual(1, ModeSlot.ReadFor(ac), "AC adapter unchanged");
        });
    }
}
