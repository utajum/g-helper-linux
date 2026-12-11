using System.Globalization;
using System.Runtime.InteropServices;

namespace GHelper.Linux.Input;

/// <summary>
/// Whether one key is down right now (EVIOCGKEY), on the keyboards that have it and that
/// this user can read. Opens only those devices: closing an evdev device takes milliseconds.
/// </summary>
internal sealed class KeyState : IDisposable
{
    private const uint Bytes = 0x2ff / 8 + 1;

    private readonly ushort _code;
    private readonly List<int> _fds;
    private readonly IntPtr _buf = Marshal.AllocHGlobal((int)Bytes);

    private KeyState(ushort code, List<int> fds)
    {
        _code = code;
        _fds = fds;
    }

    /// <summary>Opens the readable devices that have the key; null when there is none.</summary>
    internal static KeyState? Open(ushort code)
    {
        string devices;
        try
        {
            devices = File.ReadAllText("/proc/bus/input/devices");
        }
        catch (IOException)
        {
            return null;
        }
        var fds = new List<int>();
        foreach (var name in DevicesWithKey(devices, code))
        {
            int fd = EvdevInterop.open("/dev/input/" + name, EvdevInterop.O_RDONLY | EvdevInterop.O_NONBLOCK | EvdevInterop.O_CLOEXEC);
            if (fd >= 0)
                fds.Add(fd);
        }
        return fds.Count > 0 ? new KeyState(code, fds) : null;
    }

    internal bool IsDown()
    {
        foreach (int fd in _fds)
        {
            for (int i = 0; i < (int)Bytes; i++)
                Marshal.WriteByte(_buf, i, 0);
            if (EvdevInterop.ioctl_buf(fd, EvdevInterop.EVIOCGKEY(Bytes), _buf) >= 0
                && (Marshal.ReadByte(_buf, _code / 8) & (1 << (_code % 8))) != 0)
                return true;
        }
        return false;
    }

    public void Dispose()
    {
        foreach (int fd in _fds)
            EvdevInterop.close(fd);
        _fds.Clear();
        Marshal.FreeHGlobal(_buf);
    }

    /// <summary>The event devices ("event1") in /proc/bus/input/devices whose KEY bitmap
    /// has the key. The bitmap is hex words of the kernel's long size, last word first bits.</summary>
    internal static IEnumerable<string> DevicesWithKey(string procDevices, ushort code)
    {
        int bits = 8 * IntPtr.Size;
        foreach (var block in procDevices.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string? handler = null;
            string[]? words = null;
            foreach (var line in block.Split('\n'))
            {
                if (line.StartsWith("H: Handlers=", StringComparison.Ordinal))
                    handler = line[12..].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(h => h.StartsWith("event", StringComparison.Ordinal));
                else if (line.StartsWith("B: KEY=", StringComparison.Ordinal))
                    words = line[7..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            }
            if (handler == null || words == null)
                continue;
            int index = words.Length - 1 - code / bits;
            if (index >= 0 && ulong.TryParse(words[index], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong word)
                && (word >> (code % bits) & 1) != 0)
                yield return handler;
        }
    }

    /// <summary>The evdev code of a key as desktops name it in a shortcut ("F7", "Pause"), or null.</summary>
    internal static ushort? CodeOf(string name) => name switch
    {
        _ when name.Length is 2 or 3 && name[0] == 'F' && int.TryParse(name[1..], out int n) && n is >= 1 and <= 24 =>
            (ushort)(n <= 10 ? 58 + n : n <= 12 ? 76 + n : 170 + n),
        "Pause" => 119,
        "Print" => 99,
        "Insert" => 110,
        "Menu" => 127,
        "ScrollLock" => 70,
        _ => null,
    };
}
