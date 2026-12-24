// Key codes without a scan code: the keyboard brightness keys map to the
// legacy events for down (197) and up (196).

using System.Reflection;
using System.Runtime.InteropServices;
using GHelper.Linux.Input;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Tests;

public static class HotkeyMapTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Hotkey map ---");

        Harness.Scenario("HotkeyMap_KeyboardBrightnessKeys", _ =>
        {
            Harness.AssertEqual(197, LinuxAsusWmi.MapLinuxKeyToLegacyEvent(EvdevInterop.KEY_KBDILLUMDOWN), "brightness down");
            Harness.AssertEqual(196, LinuxAsusWmi.MapLinuxKeyToLegacyEvent(EvdevInterop.KEY_KBDILLUMUP), "brightness up");
        });

        // The kernel has no key for scan code 0x6D, so only the scan code names the event.
        Harness.Scenario("HotkeyMap_FirmwareHibernateRequest", _ =>
        {
            Harness.AssertEqual(109, LinuxAsusWmi.MapScanCodeToLegacyEvent(0x6D), "hibernate request");
        });

        // PS/2 scan codes of Q, D, left Alt, keypad plus and volume down equal ASUS event codes.
        Harness.Scenario("FnLock_Ps2KeysReachTheApps", _ =>
        {
            foreach (var (scan, key) in new (int, ushort)[] { (0x10, 16), (0x20, 32), (0x38, 56), (0x4E, 78), (0xAE, 114) })
                Harness.Assert(FnLockPasses(EvdevInterop.BUS_I8042, scan, key), $"key {key} passes");
            Harness.Assert(!FnLockPasses(EvdevInterop.BUS_HOST, 0x10, 240), "ASUS hotkey 0x10 stays with the app");
        });
    }

    // Sends one scan code and key press through the remapper; a pipe takes the place of the virtual keyboard.
    private static bool FnLockPasses(ushort bus, int scan, ushort key)
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        const int Fd = 1000;
        var remapper = new FnLockRemapper();
        object Field(string name) => typeof(FnLockRemapper).GetField(name, Private)!.GetValue(remapper)!;

        var type = typeof(FnLockRemapper).GetNestedType("GrabbedDevice", BindingFlags.NonPublic)!;
        object device = Activator.CreateInstance(type)!;
        type.GetField("Fd")!.SetValue(device, Fd);
        type.GetField("BusType")!.SetValue(device, bus);
        ((System.Collections.IList)Field("_devices")).Add(device);

        int[] pipe = new int[2];
        EvdevInterop.pipe(pipe);
        typeof(FnLockRemapper).GetField("_uinputFd", Private)!.SetValue(remapper, pipe[1]);
        var handle = typeof(FnLockRemapper).GetMethod("HandleEvent", Private)!;
        handle.Invoke(remapper, new object[] { Fd, new EvdevInterop.InputEvent { type = EvdevInterop.EV_MSC, code = EvdevInterop.MSC_SCAN, value = scan } });
        handle.Invoke(remapper, new object[] { Fd, new EvdevInterop.InputEvent { type = EvdevInterop.EV_KEY, code = key, value = 1 } });
        EvdevInterop.close(pipe[1]);

        bool passed = false;
        IntPtr buf = Marshal.AllocHGlobal(EvdevInterop.InputEventSize);
        while (EvdevInterop.read(pipe[0], buf, EvdevInterop.InputEventSize) == EvdevInterop.InputEventSize)
        {
            var ev = Marshal.PtrToStructure<EvdevInterop.InputEvent>(buf);
            passed |= ev.type == EvdevInterop.EV_KEY && ev.code == key;
        }
        Marshal.FreeHGlobal(buf);
        EvdevInterop.close(pipe[0]);
        return passed;
    }
}
