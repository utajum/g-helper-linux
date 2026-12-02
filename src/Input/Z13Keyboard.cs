using System.Runtime.InteropServices;
using GHelper.Linux.Helpers;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Input;

/// <summary>
/// ROG Flow Z13 detachable keyboard. Every 2 s it reads the keyboard and the lid.
/// When the keyboard comes back, the hotkey listener opens its new input devices and
/// the lighting is sent again. The lighting is also sent again when the lid opens.
/// With the "tablet_mode_switch" setting, a virtual switch reports tablet mode while
/// the keyboard is detached, so the desktop can rotate and show the on-screen keyboard.
/// </summary>
internal static class Z13Keyboard
{
    // ROG_Z13_FOLIO in the kernel hid-ids.h, the same on the 2023 and 2025 models.
    private const string KeyboardPattern = "0003:0B05:1A30.*";
    private const string ConfigKey = "tablet_mode_switch";
    private const int PollMs = 2000;

    private static readonly object _lock = new();
    private static string? _lastReading;
    private static string? _keyboardDevices;  // confirmed HID device names, "" when detached
    private static bool? _lidOpen;
    private static int _switchFd = -1;
    private static bool? _switchTablet;
    private static bool _switchLogged;

    public static void Start()
    {
        if (!AppConfig.IsZ13())
            return;
        new Thread(() =>
        {
            while (true)
            {
                try
                { Tick(); }
                catch (Exception ex) { Logger.WriteLine($"Z13Keyboard: {ex.Message}"); }
                Thread.Sleep(PollMs);
            }
        })
        { Name = "Z13Keyboard", IsBackground = true }.Start();
    }

    /// <summary>One reading of the keyboard and the lid. Internal for tests.</summary>
    internal static void Tick()
    {
        string keyboard = ReadKeyboardDevices();
        bool? lidOpen = ReadLidOpen();
        bool attached = false;
        bool lidOpened;
        lock (_lock)
        {
            // A change counts after two equal readings. This gives udev time to set
            // the node permissions, and a short drop during resume is ignored.
            if (keyboard == _lastReading && keyboard != _keyboardDevices)
            {
                attached = _keyboardDevices != null && keyboard.Length > 0;
                _keyboardDevices = keyboard;
                Logger.WriteLine(keyboard.Length > 0 ? $"Z13 keyboard attached: {keyboard}" : "Z13 keyboard detached");
            }
            _lastReading = keyboard;
            SyncTabletSwitchLocked();
            lidOpened = _lidOpen == false && lidOpen == true;
            _lidOpen = lidOpen;
        }

        if (attached)
        {
            (App.Wmi as LinuxAsusWmi)?.RescanEventDevices();
            USB.Aura.Reapply("Keyboard attached");
        }
        else if (lidOpened)
        {
            USB.Aura.Reapply("Lid open");
        }
    }

    // Sorted HID device names of the keyboard. A reattached keyboard gets new names.
    private static string ReadKeyboardDevices()
    {
        string dir = SysfsHelper.HostPath("/sys/bus/hid/devices");
        if (!Directory.Exists(dir))
            return "";
        return string.Join(",", Directory.EnumerateFileSystemEntries(dir, KeyboardPattern)
            .Select(p => Path.GetFileName(p))
            .Order(StringComparer.Ordinal));
    }

    // ACPI lid state ("state:      open"), or null when there is no lid.
    private static bool? ReadLidOpen()
    {
        string dir = SysfsHelper.HostPath("/proc/acpi/button/lid");
        if (!Directory.Exists(dir))
            return null;
        foreach (var lid in Directory.EnumerateDirectories(dir))
        {
            string? state = SysfsHelper.ReadAttributeSilent(Path.Combine(lid, "state"));
            if (state != null)
                return state.EndsWith("open");
        }
        return null;
    }

    /// <summary>Saved setting. Setting it creates or removes the tablet-mode switch at once.</summary>
    public static bool TabletSwitchEnabled
    {
        get => AppConfig.Is(ConfigKey);
        set
        {
            AppConfig.Set(ConfigKey, value ? 1 : 0);
            lock (_lock)
                SyncTabletSwitchLocked();
        }
    }

    private static void SyncTabletSwitchLocked()
    {
        if (!TabletSwitchEnabled || _keyboardDevices == null)
        {
            CloseSwitch();
            return;
        }
        if (_switchFd < 0 && !OpenSwitch())
            return;

        bool tablet = _keyboardDevices.Length == 0;
        if (_switchTablet == tablet)
            return;
        // A failed write drops the switch; the next reading creates it again.
        if (!Emit(EvdevInterop.EV_SW, EvdevInterop.SW_TABLET_MODE, tablet ? 1 : 0)
            || !Emit(EvdevInterop.EV_SYN, EvdevInterop.SYN_REPORT, 0))
        {
            Logger.WriteLine($"Z13 tablet mode: write failed (errno={Marshal.GetLastWin32Error()})");
            CloseSwitch();
            return;
        }
        _switchTablet = tablet;
        Logger.WriteLine($"Z13 tablet mode: {(tablet ? "on" : "off")}");
    }

    private static bool OpenSwitch()
    {
        int fd = EvdevInterop.open("/dev/uinput",
            EvdevInterop.O_WRONLY | EvdevInterop.O_NONBLOCK | EvdevInterop.O_CLOEXEC);
        if (fd < 0)
        {
            LogSwitchFailure($"open /dev/uinput failed (errno={Marshal.GetLastWin32Error()})");
            return false;
        }

        var dev = new EvdevInterop.UinputUserDev
        {
            name = "G-Helper Tablet Mode Switch",
            id = new EvdevInterop.InputId
            {
                bustype = EvdevInterop.BUS_VIRTUAL,
                vendor = 0x0FAC,
                product = 0x6772,
                version = 1,
            },
            absmax = new int[64],
            absmin = new int[64],
            absfuzz = new int[64],
            absflat = new int[64],
        };
        int size = Marshal.SizeOf<EvdevInterop.UinputUserDev>();
        IntPtr buf = Marshal.AllocHGlobal(size);
        bool created;
        try
        {
            Marshal.StructureToPtr(dev, buf, false);
            created = EvdevInterop.ioctl_int(fd, EvdevInterop.UI_SET_EVBIT, EvdevInterop.EV_SW) >= 0
                && EvdevInterop.ioctl_int(fd, EvdevInterop.UI_SET_SWBIT, EvdevInterop.SW_TABLET_MODE) >= 0
                && EvdevInterop.write(fd, buf, (ulong)size) == size
                && EvdevInterop.ioctl_uint(fd, EvdevInterop.UI_DEV_CREATE, 0) >= 0;
        }
        finally
        {
            Marshal.DestroyStructure<EvdevInterop.UinputUserDev>(buf);
            Marshal.FreeHGlobal(buf);
        }
        if (!created)
        {
            LogSwitchFailure($"creating the switch failed (errno={Marshal.GetLastWin32Error()})");
            EvdevInterop.close(fd);
            return false;
        }

        _switchFd = fd;
        _switchTablet = false; // a new switch starts off
        Logger.WriteLine("Z13 tablet mode: switch created");
        return true;
    }

    // Once per failure streak: the poll retries every 2 s.
    private static void LogSwitchFailure(string message)
    {
        if (!_switchLogged)
            Logger.WriteLine($"Z13 tablet mode: {message}");
        _switchLogged = true;
    }

    private static void CloseSwitch()
    {
        _switchLogged = false;
        if (_switchFd < 0)
            return;
        EvdevInterop.ioctl_uint(_switchFd, EvdevInterop.UI_DEV_DESTROY, 0);
        EvdevInterop.close(_switchFd);
        _switchFd = -1;
        _switchTablet = null;
        Logger.WriteLine("Z13 tablet mode: switch removed");
    }

    private static bool Emit(ushort type, ushort code, int value)
    {
        var ev = new EvdevInterop.InputEvent { type = type, code = code, value = value };
        IntPtr buf = Marshal.AllocHGlobal(EvdevInterop.InputEventSize);
        try
        {
            Marshal.StructureToPtr(ev, buf, false);
            return EvdevInterop.write(_switchFd, buf, (ulong)EvdevInterop.InputEventSize) == EvdevInterop.InputEventSize;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
