using GHelper.Linux.AnimeMatrix.Communication.Platform;
using HidSharp;

namespace GHelper.Linux.Peripherals.Headset;

/// <summary>
/// AsusHeadset on Linux: the hidraw transport and the Wireless flag.
/// </summary>
public abstract partial class AsusHeadset
{
    /// <summary>The headset has a battery when it is wireless.</summary>
    public bool Wireless => HasBattery();

    /// <summary>
    /// The transport for the control interface. Every packet starts with the
    /// report id 0xCC. An interface without report ids takes the packet without
    /// that byte, as a full report; hidraw sends the first byte as data unless
    /// it is 0, so it goes out as 0. Answers come back with a 0 in front either
    /// way (HidSharp adds it), so the byte positions stay the same.
    /// </summary>
    private UsbProvider OpenProvider(HidDevice device)
    {
        var provider = new LinuxUsbProvider(_vendorId, _productId, device.DevicePath, USBTimeout());
        bool numbered;
        try
        {
            numbered = device.GetReportDescriptor().ReportsUseID;
        }
        catch
        {
            numbered = true;
        }
        if (numbered)
            return provider;
        Helpers.Logger.WriteLine(GetDisplayName() + ": control interface has no report ids");
        return new NoReportIdProvider(_vendorId, _productId, provider);
    }

    /// <summary>Writes 0 in the report-id slot and pads the data to the report size,
    /// so hidraw sends the packet without 0xCC as a full report.</summary>
    internal sealed class NoReportIdProvider(ushort vendorId, ushort productId, UsbProvider inner)
        : UsbProvider(vendorId, productId)
    {
        public override void Write(byte[] data)
        {
            if (data.Length == 0)
                return;
            var report = new byte[data.Length + 1];
            Array.Copy(data, 1, report, 1, data.Length - 1);
            inner.Write(report);
        }

        public override void Read(byte[] data) => inner.Read(data);
        public override void Set(byte[] data) => inner.Set(data);
        public override byte[] Get(byte[] data) => inner.Get(data);
        public override void Drain(int packetSize) => inner.Drain(packetSize);
        public override void Dispose() => inner.Dispose();
    }
}
