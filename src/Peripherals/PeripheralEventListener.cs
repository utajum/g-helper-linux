using GHelper.Linux.AnimeMatrix.Communication.Platform;
using GHelper.Linux.Helpers;
using HidSharp;

namespace GHelper.Linux.Peripherals;

// button actions arrive on an input-only collection that varies per model, so all are watched
internal sealed class PeripheralEventListener
{
    private readonly ushort vendorId;
    private readonly ushort productId;
    private readonly string name;
    private readonly Action<byte[], int> onReport;

    private readonly List<HidStream> streams = new();

    public PeripheralEventListener(ushort vendorId, ushort productId, string name, Action<byte[], int> onReport)
    {
        this.vendorId = vendorId;
        this.productId = productId;
        this.name = name;
        this.onReport = onReport;
    }

    /// <summary>Whether the listener reads a hidraw node. Linux has one node per USB interface
    /// with all its collections, so a command path that names one collection keeps the node and
    /// sets <paramref name="dropCommand"/>: Windows skips only the command collection.</summary>
    internal static bool Watches(string devicePath, string? commandPath, out bool dropCommand, string sysClass = "/sys/class/hidraw")
    {
        dropCommand = false;
        // mi_00 is the pointer collection and would report every mouse movement. A device with
        // one interface has no mi_00 on Windows, so its one node stays.
        bool oneInterface = commandPath is not null && LinuxUsbProvider.OneInterface(commandPath);
        if (!oneInterface && LinuxUsbProvider.PathMatches(devicePath, "mi_00", sysClass))
            return false;
        if (commandPath is null || !LinuxUsbProvider.PathMatches(devicePath, commandPath, sysClass))
            return true;
        dropCommand = LinuxUsbProvider.NamesCollection(commandPath);
        return dropCommand;
    }

    /// <summary>Reads the button events of the device. The reports of the command collection,
    /// <paramref name="commandReportId"/>, are answers to commands and are dropped.</summary>
    public void Start(string? commandPath, byte commandReportId)
    {
        lock (streams)
        {
            if (streams.Count > 0)
                return;

            foreach (var device in DeviceList.Local.GetHidDevices(vendorId, productId))
            {
                try
                {
                    if (!Watches(device.DevicePath, commandPath, out bool dropCommand))
                        continue;
                    int size = device.GetMaxInputReportLength();
                    if (size < 2)
                        continue;

                    var config = new OpenConfiguration();
                    config.SetOption(OpenOption.Interruptible, true);
                    config.SetOption(OpenOption.Exclusive, false);
                    var opened = device.Open(config);
                    opened.ReadTimeout = Timeout.Infinite;
                    streams.Add(opened);
                    byte? drop = dropCommand ? commandReportId : null;
                    Task.Run(() => Loop(opened, size, drop));
                }
                catch { }
            }

            Logger.WriteLine(name + ": listening for events on " + streams.Count + " interfaces");
        }
    }

    public void Stop()
    {
        lock (streams)
        {
            foreach (var opened in streams)
            {
                try
                { opened.Dispose(); }
                catch { }
            }
            streams.Clear();
        }
    }

    private void Loop(HidStream opened, int size, byte? dropReportId)
    {
        byte[] buffer = new byte[size];
        while (true)
        {
            int count;
            try
            { count = opened.Read(buffer); }
            catch { break; }
            if (count > 0 && buffer[0] != dropReportId)
                try
                { onReport(buffer, count); }
                catch { }
        }
    }
}
