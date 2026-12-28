using System.Runtime.CompilerServices;
using GHelper.Linux.Helpers;
using GHelper.Linux.Peripherals.Keyboard.Models;
using HidSharp;

namespace GHelper.Linux.Peripherals.Keyboard;

/// <summary>
/// The connected ASUS external keyboards. Detects and connects the models,
/// restores their lighting, and drops a keyboard on disconnect or when ASUS
/// peripheral support is turned off.
/// </summary>
public static class KeyboardList
{
    private const int OMNI_PID = 0x1ACE;

    private static readonly object _lock = new();
    private static readonly List<AsusKeyboard> Connected = new();

    /// <summary>Fires when a keyboard is added or removed.</summary>
    public static event Action? Changed;

    /// <summary>Fires when a keyboard gets ready, stops being ready or reads its battery.</summary>
    public static event Action? Updated;

    /// <summary>"Sync with laptop": keyboards take the lighting of the laptop keyboard.</summary>
    public static bool AuraSync
    {
        get => AppConfig.Is("keyboard_aura_sync");
        set => AppConfig.Set("keyboard_aura_sync", value ? 1 : 0);
    }

    /// <summary>Copy of the list, safe while a scan changes it.</summary>
    public static List<AsusKeyboard> Snapshot()
    {
        lock (_lock)
            return new List<AsusKeyboard>(Connected);
    }

    /// <summary>Probes for all known ASUS keyboard models.</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public static void DetectAll()
    {
        if (PeripheralsProvider.AsusPeripheralsDisabled)
            return;

        var devices = DeviceList.Local.GetHidDevices(0x0B05).ToList();
        foreach (var kb in Models())
            Detect(kb, devices);
    }

    /// <summary>Every wired or dongle model, in the order they are probed.</summary>
    internal static IEnumerable<AsusKeyboard> Models() =>
    [
        new Azoth(), new AzothExtreme(), new AzothExtremeSE(), new AzothWireless(), new AzothX(), new AzothXWireless(),
        new StrixFlare(), new StrixFlareCOD(), new StrixFlarePNK(), new StrixFlareII(), new StrixFlareIIAnimate(),
        new StrixScopeII(), new StrixScopeIIRX(), new StrixScopeII96Wireless(), new StrixScopeII96RXWireless(),
        new StrixScopeRXTKLWireless(), new StrixScopeRXTKLWired(), new StrixScopeRX(), new StrixScopeRXEVA(), new StrixScopeRXEVA02(),
        new Falchion(), new FalchionWireless(), new FalchionRX(), new FalchionAceHFX(), new FalchionAce75HE(), new FalchionAce(),
        new TUFK1(), new TUFK3(), new TUFK3GenII(), new TUFK3GenIIMiku(), new TUFK3GenIIMikuTG(), new TX98(),
        new ClaymoreII(),
    ];

    /// <summary>The keyboard model for a product id in the pair list of an Omni receiver.</summary>
    public static AsusKeyboard? FromOmniPid(int pid) => pid switch
    {
        0x1A85 => new AzothOmni(),
        0x1C25 => new AzothXOmni(),
        0x1B42 => new AzothExtremeOmni(),
        0x1CF1 => new AzothExtremeSEOmni(),
        0x1AB0 => new StrixScopeII96WirelessOmni(),
        0x1B7A => new StrixScopeII96RXWirelessOmni(),
        0x1B06 => new FalchionRXLowProfileOmni(),
        _ => null,
    };

    /// <summary>Connects a keyboard paired to an Omni receiver on the receiver node.</summary>
    public static void DetectOmni(AsusKeyboard kb, string devicePath)
    {
        kb.SetPath(devicePath);
        Detect(kb, DeviceList.Local.GetHidDevices(0x0B05).ToList());
    }

    /// <summary>Connects a found keyboard, syncs it up to 3 times and drops it on disconnect.</summary>
    private static void Detect(AsusKeyboard kb, List<HidDevice> devices)
    {
        if (!kb.IsDeviceConnected(devices))
            return;
        lock (_lock)
        {
            if (Connected.Contains(kb))
                return;
        }

        Logger.WriteLine("Detected a new " + kb.GetDisplayName() + " . Connecting...");
        try
        {
            kb.Connect();
        }
        catch (Exception e)
        {
            Logger.WriteLine(kb.GetDisplayName() + " failed to connect to device: " + e.Message);
            kb.Dispose();
            return;
        }

        int tries = 0;
        while (!kb.IsDeviceReady && tries < 3)
        {
            Thread.Sleep(250);
            Logger.WriteLine(kb.GetDisplayName() + " synchronising. Try " + (tries + 1));
            kb.SynchronizeDevice();
            ++tries;
        }

        if (kb.ProductID() == OMNI_PID && !kb.IsDeviceReady)
        {
            Logger.WriteLine(kb.GetDisplayName() + " not responding over the receiver, skipping");
            kb.Dispose();
            return;
        }

        lock (_lock)
        {
            if (PeripheralsProvider.AsusPeripheralsDisabled || Connected.Contains(kb))
            {
                kb.Dispose();
                return;
            }
            Connected.Add(kb);
        }
        Logger.WriteLine(kb.GetDisplayName() + " added to the list: " + Connected.Count + " keyboards are connected.");
        kb.Disconnect += Keyboard_Disconnect;
        kb.KeyboardReadyChanged += Keyboard_ReadyChanged;
        kb.BatteryUpdated += Keyboard_Updated;
        Changed?.Invoke();

        Task.Run(() =>
        {
            try
            {
                kb.ReadMultiLayout();
                kb.ReadProfile();
                if (AuraSync)
                    kb.SyncFromLaptopAura();
                else if (kb.HasTransientLighting)
                    kb.ApplyStoredLighting();
            }
            catch (Exception e)
            {
                Logger.WriteLine(kb.GetDisplayName() + ": restore failed: " + e.Message);
            }
        });
    }

    /// <summary>Keyboards with "Sync with laptop" take the laptop keyboard lighting.</summary>
    public static void SyncWithAura()
    {
        if (!AuraSync)
            return;
        foreach (var kb in Snapshot())
            Task.Run(() =>
            {
                try
                { kb.SyncFromLaptopAura(); }
                catch (Exception e) { Logger.WriteLine(kb.GetDisplayName() + ": Failed to sync with laptop aura: " + e.Message); }
            });
    }

    /// <summary>
    /// Sends per-key colors again after sleep: the keyboard keeps saved effects
    /// itself, but colors sent from the app are gone after a power loss.
    /// </summary>
    public static void RestoreLighting()
    {
        if (AuraSync)
            return;
        foreach (var kb in Snapshot())
            Task.Run(() =>
            {
                try
                {
                    if (kb.IsDeviceReady && kb.HasTransientLighting)
                        kb.ApplyStoredLighting();
                }
                catch (Exception e) { Logger.WriteLine(kb.GetDisplayName() + ": Failed to restore lighting: " + e.Message); }
            });
    }

    /// <summary>Syncs a keyboard that is not ready and reads the battery of the
    /// others. A failed read removes the keyboard (its disconnect event).</summary>
    public static void RefreshBattery()
    {
        foreach (var kb in Snapshot())
        {
            try
            {
                if (!kb.IsDeviceReady)
                    kb.SynchronizeDevice();
                else
                    kb.ReadBattery();
            }
            catch (Exception ex)
            {
                Logger.WriteLine($"Peripherals: battery read failed: {ex.Message}");
            }
        }
    }

    /// <summary>Drops every keyboard when ASUS peripheral support is turned off.</summary>
    public static void DropIfDisabled()
    {
        List<AsusKeyboard> dropped;
        lock (_lock)
        {
            if (!PeripheralsProvider.AsusPeripheralsDisabled || Connected.Count == 0)
                return;
            dropped = new List<AsusKeyboard>(Connected);
            Connected.Clear();
        }
        foreach (var kb in dropped)
        {
            Unhook(kb);
            kb.Dispose();
        }
        Changed?.Invoke();
    }

    private static void Unhook(AsusKeyboard kb)
    {
        kb.Disconnect -= Keyboard_Disconnect;
        kb.KeyboardReadyChanged -= Keyboard_ReadyChanged;
        kb.BatteryUpdated -= Keyboard_Updated;
    }

    private static void Keyboard_Updated(object? sender, EventArgs e) => Updated?.Invoke();

    // A keyboard that wakes up lost the per-key colors that the app sent.
    private static void Keyboard_ReadyChanged(object? sender, EventArgs e)
    {
        Updated?.Invoke();
        if (sender is AsusKeyboard kb && kb.IsDeviceReady && kb.HasTransientLighting && !AuraSync)
            Task.Run(() =>
            {
                try
                { kb.ApplyStoredLighting(); }
                catch (Exception ex) { Logger.WriteLine(kb.GetDisplayName() + ": Failed to restore lighting: " + ex.Message); }
            });
    }

    private static void Keyboard_Disconnect(object? sender, EventArgs e)
    {
        if (sender is not AsusKeyboard kb)
            return;
        Unhook(kb);
        lock (_lock)
        {
            Connected.Remove(kb);
        }
        Logger.WriteLine(kb.GetDisplayName() + " reported disconnect. " + Connected.Count + " keyboards are connected.");
        kb.Dispose();
        Changed?.Invoke();
    }
}
