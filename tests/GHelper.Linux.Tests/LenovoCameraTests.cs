// Lenovo camera switch: some models ignore camera_power, it always reads 0 there.

using GHelper.Linux.Platform.Linux;
using GHelper.Linux.Platform.Linux.Lenovo;

namespace GHelper.Linux.Tests;

public static class LenovoCameraTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Lenovo camera switch ---");

        Harness.Scenario("LenovoCamera_IgnoredCameraPower", _ =>
        {
            string usb = SysfsHelper.HostPath("/sys/bus/usb/devices");
            AddDevice(usb, "1-2", "removable", "0e"); // webcam of the user
            AddDevice(usb, "1-4", "fixed", "e0"); // Bluetooth
            Harness.AssertEqual(null, LenovoDetection.CameraPowerWorks(false, false, usb), "camera not on the bus");

            AddDevice(usb, "1-3", "fixed", "0e"); // Legion 5 15ACH6: camera_power is 0, the camera works
            Harness.AssertEqual(false, LenovoDetection.CameraPowerWorks(false, false, usb), "camera on the bus");
            Harness.AssertEqual(true, LenovoDetection.CameraPowerWorks(true, false, usb), "camera_power is 1");

            Directory.Delete(usb, recursive: true);
            Harness.AssertEqual(false, LenovoDetection.CameraPowerWorks(false, true, usb), "camera port is off");
        });
    }

    private static void AddDevice(string usb, string name, string removable, string interfaceClass)
    {
        string device = Path.Combine(usb, name);
        Directory.CreateDirectory(device);
        Directory.CreateDirectory(device + ":1.0");
        File.WriteAllText(Path.Combine(device, "removable"), removable + "\n");
        File.WriteAllText(Path.Combine(device + ":1.0", "bInterfaceClass"), interfaceClass + "\n");
    }
}
