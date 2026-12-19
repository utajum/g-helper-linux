using System.Runtime.CompilerServices;
using GHelper.Linux.Helpers;

namespace GHelper.Linux.Peripherals.Headset;

/// <summary>
/// The connected ASUS headsets. Detects and connects the models, and drops a
/// headset on disconnect or when headset support is turned off.
/// </summary>
public static class HeadsetList
{
    private static readonly object _lock = new();
    private static readonly List<AsusHeadset> Connected = new();

    /// <summary>Fires when a headset is added or removed.</summary>
    public static event Action? Changed;

    /// <summary>Fires when a headset gets ready, stops being ready or reads its battery.</summary>
    public static event Action? Updated;

    /// <summary>When true, all ASUS headset scans and HID traffic are skipped.</summary>
    public static bool Disabled
    {
        get => AppConfig.Is("peripherals_asus_headset_disabled");
        set => AppConfig.Set("peripherals_asus_headset_disabled", value ? 1 : 0);
    }

    /// <summary>"Sync with laptop": headsets take the keyboard lighting.</summary>
    public static bool AuraSync
    {
        get => AppConfig.Is("headset_aura_sync");
        set => AppConfig.Set("headset_aura_sync", value ? 1 : 0);
    }

    /// <summary>Copy of the list, safe while a scan changes it.</summary>
    public static List<AsusHeadset> Snapshot()
    {
        lock (_lock)
            return new List<AsusHeadset>(Connected);
    }

    /// <summary>Headsets take the keyboard's lighting mode and color.</summary>
    public static void SyncWithAura()
    {
        if (!AuraSync)
            return;
        foreach (var hs in Snapshot())
            Task.Run(() =>
            {
                try
                { hs.SyncFromLaptopAura(); }
                catch (Exception e) { Logger.WriteLine(hs.GetDisplayName() + ": Failed to sync with laptop aura: " + e.Message); }
            });
    }

    /// <summary>Every ASUS headset model, in probe order.</summary>
    internal static readonly Func<AsusHeadset>[] KnownModels =
    [
        () => new Models.DeltaII(),
        () => new Models.DeltaIIKjp(),
        () => new Models.Pelta(),
        () => new Models.CetraSpeedNova(),
        () => new Models.Clavis(),
        () => new Models.DeltaS(),
        () => new Models.CetraRgb(),
        () => new Models.StrixGo24(),
    ];

    /// <summary>Probes for all known ASUS headset models.</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public static void DetectAll()
    {
        if (Disabled)
            return;
        foreach (var model in KnownModels)
            Detect(model());
    }

    /// <summary>Connects a found headset and adds it.</summary>
    private static void Detect(AsusHeadset hs)
    {
        if (!hs.IsDeviceConnected())
            return;
        lock (_lock)
        {
            if (Connected.Contains(hs))
                return;
        }

        Logger.WriteLine("Detected a new " + hs.GetDisplayName() + " . Connecting...");
        try
        {
            hs.Connect();
        }
        catch (Exception e)
        {
            Logger.WriteLine(hs.GetDisplayName() + " failed to connect to device: " + e.Message);
            return;
        }
        Add(hs);
    }

    /// <summary>Syncs a connected headset up to 3 times, adds it and drops it on disconnect.</summary>
    internal static void Add(AsusHeadset hs)
    {
        int tries = 0;
        while (!hs.IsDeviceReady && tries < 3)
        {
            Thread.Sleep(250);
            Logger.WriteLine(hs.GetDisplayName() + " synchronising. Try " + (tries + 1));
            hs.SynchronizeDevice();
            ++tries;
        }

        lock (_lock)
        {
            if (Disabled || Connected.Contains(hs))
            {
                hs.Dispose();
                return;
            }
            Connected.Add(hs);
        }
        Logger.WriteLine(hs.GetDisplayName() + " added to the list: " + Connected.Count + " headsets are connected.");
        hs.Disconnect += Headset_Disconnect;
        hs.HeadsetReadyChanged += Headset_Updated;
        hs.BatteryUpdated += Headset_Updated;
        Changed?.Invoke();
    }

    /// <summary>Syncs a headset that is not ready and reads the battery of the
    /// others. A failed read removes the headset (its disconnect event).</summary>
    public static void RefreshBattery()
    {
        foreach (var hs in Snapshot())
        {
            try
            {
                if (!hs.IsDeviceReady)
                    hs.SynchronizeDevice();
                else
                    hs.ReadBattery();
            }
            catch (Exception ex)
            {
                Logger.WriteLine($"Peripherals: battery read failed: {ex.Message}");
            }
        }
    }

    /// <summary>Drops every headset when headset support is turned off.</summary>
    public static void DropIfDisabled()
    {
        List<AsusHeadset> dropped;
        lock (_lock)
        {
            if (!Disabled || Connected.Count == 0)
                return;
            dropped = new List<AsusHeadset>(Connected);
            Connected.Clear();
        }
        foreach (var hs in dropped)
        {
            Unhook(hs);
            hs.Dispose();
        }
        Changed?.Invoke();
    }

    private static void Unhook(AsusHeadset hs)
    {
        hs.Disconnect -= Headset_Disconnect;
        hs.HeadsetReadyChanged -= Headset_Updated;
        hs.BatteryUpdated -= Headset_Updated;
    }

    private static void Headset_Updated(object? sender, EventArgs e) => Updated?.Invoke();

    private static void Headset_Disconnect(object? sender, EventArgs e)
    {
        if (sender is not AsusHeadset hs)
            return;
        Unhook(hs);
        lock (_lock)
        {
            Connected.Remove(hs);
        }
        Logger.WriteLine(hs.GetDisplayName() + " reported disconnect. " + Connected.Count + " headsets are connected.");
        hs.Dispose();
        Changed?.Invoke();
    }
}
