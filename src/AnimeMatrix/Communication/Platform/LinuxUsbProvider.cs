using System.ComponentModel;
using GHelper.Linux.Helpers;
using HidSharp;

namespace GHelper.Linux.AnimeMatrix.Communication.Platform;

/// <summary>
/// Linux HID transport for AnimeMatrix / Slash devices using HidSharpCore.
/// HidSharpCore wraps hidraw ioctls, so no platform-specific P/Invoke is needed.
/// </summary>
public class LinuxUsbProvider : UsbProvider
{
    private HidStream? _stream;

    /// <summary>Opens the first HID device matching vendor/product IDs with sufficient feature report length.</summary>
    public LinuxUsbProvider(ushort vendorId, ushort productId, int maxFeatureReportLength, string name = "Matrix")
        : base(vendorId, productId)
    {
        var devices = DeviceList.Local.GetHidDevices(vendorId, productId);

        HidDevice? target = null;
        foreach (var device in devices)
        {
            try
            {
                if (device.GetMaxFeatureReportLength() >= maxFeatureReportLength)
                {
                    target = device;
                    break;
                }
            }
            catch (Exception ex)
            {
                Logger.WriteLine($"LinuxUsbProvider({name}): skipping device - {ex.Message}");
            }
        }

        if (target is null)
            throw new IOException(
                $"LinuxUsbProvider({name}): no HID device found for " +
                $"VID=0x{vendorId:X4} PID=0x{productId:X4} " +
                $"with feature report >= {maxFeatureReportLength}");

        Logger.WriteLine(
            $"LinuxUsbProvider({name}): opening {target.DevicePath} " +
            $"(VID=0x{vendorId:X4} PID=0x{productId:X4}, " +
            $"maxFeature={target.GetMaxFeatureReportLength()})");

        var config = new OpenConfiguration();
        config.SetOption(OpenOption.Interruptible, true);
        config.SetOption(OpenOption.Exclusive, false);
        config.SetOption(OpenOption.Priority, 10);

        _stream = target.Open(config);
    }

    /// <summary>Opens a HID device matching vendor/product IDs and a Windows path hint (see PathMatches).</summary>
    public LinuxUsbProvider(ushort vendorId, ushort productId, string path, int timeout = 500)
        : base(vendorId, productId)
    {
        var devices = DeviceList.Local.GetHidDevices(vendorId, productId);

        HidDevice? target = null;
        foreach (var device in devices)
        {
            if (PathMatches(device, path))
            {
                target = device;
                break;
            }
        }

        if (target is null)
            throw new IOException(
                $"LinuxUsbProvider(Slash): no HID device found for " +
                $"VID=0x{vendorId:X4} PID=0x{productId:X4} path containing '{path}'");

        Logger.WriteLine(
            $"LinuxUsbProvider(Slash): opening {target.DevicePath} " +
            $"(VID=0x{vendorId:X4} PID=0x{productId:X4})");

        var config = new OpenConfiguration();
        config.SetOption(OpenOption.Interruptible, true);
        config.SetOption(OpenOption.Exclusive, false);
        config.SetOption(OpenOption.Priority, 10);

        _stream = target.Open(config);
        _stream.ReadTimeout = timeout;
        _stream.WriteTimeout = timeout;
    }

    /// <inheritdoc />
    public override void Set(byte[] data)
    {
        try
        {
            _stream?.SetFeature(data);
            _stream?.Flush();
        }
        catch (IOException ex)
        {
            WrapException(ex);
        }
    }

    /// <inheritdoc />
    public override byte[] Get(byte[] data)
    {
        try
        {
            var result = new byte[data.Length];
            Array.Copy(data, result, data.Length);
            _stream?.GetFeature(result);
            _stream?.Flush();
            return result;
        }
        catch (IOException ex)
        {
            WrapException(ex);
            return [];
        }
    }

    /// <inheritdoc />
    public override void Read(byte[] data)
    {
        try
        {
            _stream?.Read(data);
        }
        catch (IOException ex)
        {
            WrapException(ex);
        }
    }

    /// <inheritdoc />
    public override void Write(byte[] data)
    {
        try
        {
            _stream?.Write(data);
            _stream?.Flush();
        }
        catch (IOException ex)
        {
            WrapException(ex);
        }
    }

    /// <inheritdoc />
    public override void Drain(int packetSize)
    {
        if (_stream is null)
            return;
        int saved = _stream.ReadTimeout;
        _stream.ReadTimeout = 1;
        try
        {
            byte[] buf = new byte[packetSize];
            while (true)
            {
                try
                { _stream.Read(buf); }
                catch { break; }
            }
        }
        finally
        {
            _stream.ReadTimeout = saved;
        }
    }

    /// <summary>
    /// Matches a Windows HID path hint on Linux. "mi_XX" is the USB interface number of
    /// the hidraw node; all collections ("&amp;colYY") of an interface share one node.
    /// "colYY" alone is a device with one interface, so it matches its one node.
    /// Other hints match the device path as text.
    /// </summary>
    public static bool PathMatches(HidDevice device, string path) => PathMatches(device.DevicePath, path);

    internal static bool PathMatches(string devicePath, string path, string sysClass = "/sys/class/hidraw")
    {
        if (OneInterface(path))
            return true;
        if (!path.StartsWith("mi_", StringComparison.OrdinalIgnoreCase) || path.Length < 5)
            return devicePath.Contains(path, StringComparison.OrdinalIgnoreCase);
        if (!int.TryParse(path.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber, null, out int iface))
            return false;
        try
        {
            // .NET joins a relative link with the link path as text, so resolve the class
            // link first: a relative link below it then starts from the real directory.
            var node = Directory.ResolveLinkTarget(Path.Combine(sysClass, Path.GetFileName(devicePath)), false);
            if (node is null)
                return false;
            // hidrawN/device -> .../1-3:1.2/0003:0B05:1ACE.0007; the parent is the USB interface
            var hid = Directory.ResolveLinkTarget(Path.Combine(node.FullName, "device"), false);
            string? usbInterface = Path.GetDirectoryName(hid?.FullName);
            if (usbInterface is null)
                return false;
            string number = File.ReadAllText(Path.Combine(usbInterface, "bInterfaceNumber")).Trim();
            return int.TryParse(number, System.Globalization.NumberStyles.HexNumber, null, out int n) && n == iface;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Whether a path hint is for a device with one interface: Windows writes "colYY"
    /// with no "mi_XX" part for such a device.</summary>
    internal static bool OneInterface(string path) => path.StartsWith("col", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a path hint names one collection of an interface: "mi_02&amp;col03", "col02",
    /// or the receiver node an OMNI mouse takes as its path (the col03 path on Windows). "mi_02"
    /// names a whole interface.</summary>
    internal static bool NamesCollection(string path) =>
        !path.StartsWith("mi_", StringComparison.OrdinalIgnoreCase)
        || path.Contains("&col", StringComparison.OrdinalIgnoreCase);

    /// <summary>Suppresses benign IO exceptions (NativeErrorCode == 0), re-throws genuine errors.</summary>
    private static void WrapException(IOException ex)
    {
        if (ex.InnerException is Win32Exception w32 && w32.NativeErrorCode == 0)
            return;

        Logger.WriteLine($"LinuxUsbProvider IO error: {ex.Message}");
        throw ex;
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
