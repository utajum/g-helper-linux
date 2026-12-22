using Avalonia.Media;
using GHelper.Linux.AnimeMatrix.Communication.Platform;
using GHelper.Linux.Helpers;
using GHelper.Linux.Peripherals.Logitech;
using GHelper.Linux.Peripherals.Logitech.HidPP;
using GHelper.Linux.Peripherals.Logitech.Models;
using HidSharp;

namespace GHelper.Linux.Peripherals;

/// <summary>
/// Central registry for connected peripheral devices (ASUS + Logitech).
/// Detects, connects, and manages mice; ASUS keyboards are in KeyboardList.
/// </summary>
public static class PeripheralsProvider
{
    private static readonly object _lock = new();

    // Held only to change or copy ConnectedMice, never during device I/O: the UI thread takes it.
    private static readonly object _listLock = new();

    public static List<IMousePeripheral> ConnectedMice { get; } = new();

    /// <summary>Copy of ConnectedMice, safe while a scan changes the list.</summary>
    public static List<IMousePeripheral> SnapshotMice()
    {
        lock (_listLock)
            return new List<IMousePeripheral>(ConnectedMice);
    }

    /// <summary>Fires when a peripheral is added or removed.</summary>
    public static event Action? DeviceChanged;

    /// <summary>The devices the main window shows: mice, then headsets, then keyboards. With more
    /// than 3, ready devices come first.</summary>
    public static List<IPeripheral> SnapshotDevices()
    {
        List<IPeripheral> all;
        lock (_listLock)
            all = [.. ConnectedMice];
        all.AddRange(Headset.HeadsetList.Snapshot());
        all.AddRange(Keyboard.KeyboardList.Snapshot());
        return all.Count > 3 ? all.OrderByDescending(p => p.IsDeviceReady).ToList() : all;
    }

    public static bool IsAuraSync
    {
        get => AppConfig.Is("aura_sync_mouse");
        set => AppConfig.Set("aura_sync_mouse", value ? 1 : 0);
    }

    /// <summary>When true, all Logitech scans, USB enumeration, and HID++ traffic are skipped.</summary>
    public static bool LogitechDisabled
    {
        get => AppConfig.Is("peripherals_logitech_disabled");
        set => AppConfig.Set("peripherals_logitech_disabled", value ? 1 : 0);
    }

    /// <summary>When true, all ASUS mouse/keyboard scans and USB enumeration are skipped.</summary>
    public static bool AsusPeripheralsDisabled
    {
        get => AppConfig.Is("peripherals_asus_disabled");
        set => AppConfig.Set("peripherals_asus_disabled", value ? 1 : 0);
    }

    private const int OMNI_PID = 0x1ACE;
    private static List<HidDevice> asusHidDevices = new();

    /// <summary>Probes for all known ASUS mouse models (Windows DetectAllAsusMice). Skips already-connected models.</summary>
    public static void DetectAllAsusMice()
    {
        if (AsusPeripheralsDisabled)
            return;
        asusHidDevices = DeviceList.Local.GetHidDevices(0x0B05).ToList();

        DedectOmniMouse();
        DetectHarpeIIWireless();
        DetectMouse(new Mouse.Models.ChakramX());
        DetectMouse(new Mouse.Models.ChakramXWired());
        DetectMouse(new Mouse.Models.GladiusIIIAimpoint());
        DetectMouse(new Mouse.Models.GladiusIIIAimpointWired());
        DetectMouse(new Mouse.Models.GladiusIIOrigin());
        DetectMouse(new Mouse.Models.GladiusIIOriginPink());
        DetectMouse(new Mouse.Models.GladiusIIOriginCOD());
        DetectMouse(new Mouse.Models.GladiusII());
        DetectMouse(new Mouse.Models.GladiusIICore());
        DetectMouse(new Mouse.Models.GladiusIIWireless());
        DetectMouse(new Mouse.Models.KerisWireless());
        DetectMouse(new Mouse.Models.KerisWirelessWired());
        DetectMouse(new Mouse.Models.Keris());
        DetectMouse(new Mouse.Models.KerisWirelessEvaEdition());
        DetectMouse(new Mouse.Models.KerisWirelessEvaEditionWired());
        DetectMouse(new Mouse.Models.TUFM4Air());
        DetectMouse(new Mouse.Models.TUFM4Wirelss());
        DetectMouse(new Mouse.Models.TUFM4WirelssCN());
        DetectMouse(new Mouse.Models.StrixImpactIIWireless());
        DetectMouse(new Mouse.Models.StrixImpactIIWirelessWired());
        DetectMouse(new Mouse.Models.GladiusIIIWireless());
        DetectMouse(new Mouse.Models.GladiusIIIWired());
        DetectMouse(new Mouse.Models.GladiusIII());
        DetectMouse(new Mouse.Models.GladiusIIIAimpointEva2());
        DetectMouse(new Mouse.Models.GladiusIIIAimpointEva2Wired());
        DetectMouse(new Mouse.Models.HarpeAceAimLabEdition());
        DetectMouse(new Mouse.Models.HarpeAceAimLabEditionWired());
        DetectMouse(new Mouse.Models.HarpeAceExtremeWeird());
        DetectMouse(new Mouse.Models.HarpeAceMiniWired());
        DetectMouse(new Mouse.Models.HarpeMiniCore());
        DetectMouse(new Mouse.Models.HarpeIIAceWired());
        DetectMouse(new Mouse.Models.TUFM3());
        DetectMouse(new Mouse.Models.TUFM3GenII());
        DetectMouse(new Mouse.Models.TUFM5());
        DetectMouse(new Mouse.Models.KerisWirelssAimpoint());
        DetectMouse(new Mouse.Models.KerisWirelssAimpointWired());
        DetectMouse(new Mouse.Models.KerisIIAceWired());
        DetectMouse(new Mouse.Models.KerisIIOriginWired());
        DetectMouse(new Mouse.Models.KerisIIOriginKJPWired());
        DetectMouse(new Mouse.Models.PugioII());
        DetectMouse(new Mouse.Models.PugioIIWired());
        DetectMouse(new Mouse.Models.StrixImpactII());
        DetectMouse(new Mouse.Models.StrixImpactIIElectroPunk());
        DetectMouse(new Mouse.Models.StrixImpactIIMoonlightWhite());
        DetectMouse(new Mouse.Models.Chakram());
        DetectMouse(new Mouse.Models.ChakramWired());
        DetectMouse(new Mouse.Models.ChakramCore());
        DetectMouse(new Mouse.Models.SpathaX());
        DetectMouse(new Mouse.Models.SpathaXWired());
        DetectMouse(new Mouse.Models.StrixCarry());
        DetectMouse(new Mouse.Models.StrixImpactIII());
        DetectMouse(new Mouse.Models.StrixImpact());
        DetectMouse(new Mouse.Models.TXGamingMini());
        DetectMouse(new Mouse.Models.TXGamingMiniWired());
        DetectMouse(new Mouse.Models.TUFGamingMiniMiku());
        DetectMouse(new Mouse.Models.TUFGamingMiniMikuWired());
        DetectMouse(new Mouse.Models.TXGamingMiniMiku());
        DetectMouse(new Mouse.Models.Pugio());
        DetectMouse(new Mouse.Models.MD200());
        DetectMouse(new Mouse.Models.MD301());
        DetectMouse(new Mouse.Models.MD301Wired());
        DetectMouse(new Mouse.Models.BalteusQi());
        DetectMouse(new Mouse.Models.Balteus());
        DetectMouse(new Mouse.Models.BulwarkDock());
    }

    // Linux: the receiver's col01/col02/col03 collections share the mi_02 hidraw node.
    public static void DedectOmniMouse()
    {
        foreach (var omni in asusHidDevices.Where(x => x.ProductID == OMNI_PID && LinuxUsbProvider.PathMatches(x, "mi_02")))
            DedectOmniMouse(omni);
    }

    private static void DedectOmniMouse(HidDevice device)
    {
        try
        {
            var config = new OpenConfiguration();
            config.SetOption(OpenOption.Interruptible, true);
            config.SetOption(OpenOption.Exclusive, false);
            config.SetOption(OpenOption.Priority, 10);

            Mouse.AsusMouse? omniMouse;
            Keyboard.AsusKeyboard? omniKeyboard;

            using (var stream = device.Open(config))
            {
                stream.ReadTimeout = 2000;
                stream.WriteTimeout = 2000;

                var response = new byte[64];
                stream.Write([0x01, 0xA0, 0x00, 0x00]);
                ReadOmniReply(stream, response, 0x01, 0xA0);

                Logger.WriteLine($"Omni paired devices: {BitConverter.ToString(response.Skip(5).Take(12).ToArray())}");

                omniMouse = ResolveOmniMouse(response);
                omniKeyboard = ResolveOmniKeyboard(response);
                if (omniMouse is not null)
                {
                    omniMouse.SetPath(device.DevicePath);

                    stream.Write([0x03, 0x7D, 0x20, 0x02]);
                    ReadOmniReply(stream, response, 0x03, 0x7D);
                    Logger.WriteLine("Booster: " + BitConverter.ToString(response.Skip(5).Take(12).ToArray()));
                    omniMouse.Booster = response[5] == 0x01;
                }
            }

            if (omniMouse is not null)
                DetectMouse(omniMouse);

            // The keyboard answers on the col02 collection of the same node.
            if (omniKeyboard is not null)
                Keyboard.KeyboardList.DetectOmni(omniKeyboard, device.DevicePath);
        }
        catch
        {
            return;
        }
    }

    private static Keyboard.AsusKeyboard? ResolveOmniKeyboard(byte[] response)
    {
        for (int offset = 5; offset + 3 < response.Length; offset += 4)
        {
            int pid = response[offset] | (response[offset + 1] << 8);
            if (pid == 0)
                break;

            var keyboard = Keyboard.KeyboardList.FromOmniPid(pid);
            if (keyboard is not null)
            {
                Logger.WriteLine($"Omni slot @{offset}: {pid:X4} -> {keyboard.GetDisplayName()}");
                return keyboard;
            }
        }

        return null;
    }

    // On Linux one read can return a report of another collection of the same node.
    private static void ReadOmniReply(HidStream stream, byte[] response, byte reportId, byte command)
    {
        for (int i = 0; i < 8; i++)
        {
            stream.Read(response);
            if (response[0] == reportId && response[1] == command)
                return;
        }
    }

    private static Mouse.AsusMouse? ResolveOmniMouse(byte[] response)
    {
        for (int offset = 5; offset + 3 < response.Length; offset += 4)
        {
            int pid = response[offset] | (response[offset + 1] << 8);
            if (pid == 0)
                break;

            var mouse = MouseFromOmniPid(pid);
            if (mouse is not null)
            {
                Logger.WriteLine($"Omni slot @{offset}: {pid:X4} -> {mouse.GetDisplayName()}");
                return mouse;
            }

            Logger.WriteLine($"Omni slot @{offset}: {pid:X4} (unknown, skipped)");
        }

        return null;
    }

    public static void DetectHarpeIIWireless()
    {
        var device = asusHidDevices.FirstOrDefault(x => x.ProductID == 0x1AD0);
        if (device is null)
            return;

        string product = "";
        try
        { product = device.GetProductName() ?? ""; }
        catch { }
        Logger.WriteLine("0x1AD0 mouse: " + product);

        if (product.Contains("EXTREME", StringComparison.OrdinalIgnoreCase))
            DetectMouse(new Mouse.Models.HarpeIIExtremeEdition20());
        else
            DetectMouse(new Mouse.Models.HarpeIIAceWireless());
    }

    private static Mouse.AsusMouse? MouseFromOmniPid(int pid) => pid switch
    {
        0x1B65 => new Mouse.Models.HarpeAceMiniOmni(),
        0x1C0E => new Mouse.Models.KerisIIOriginOmni(),
        0x1D4E => new Mouse.Models.KerisIIOriginKJPOmni(),
        0x1A94 => new Mouse.Models.HarpeAceAimLabEditionOmni(),
        0x1AD7 => new Mouse.Models.StrixImpactIIIWirelessOmni(),
        0x1A72 => new Mouse.Models.GladiusIIIAimpointOmni(),
        0x1A68 or 0x1A6A => new Mouse.Models.KerisWirelssAimpointOmni(),
        0x1B1A or 0x1B18 => new Mouse.Models.KerisAceIIOmni(),
        0x1B68 or 0x1B69 => new Mouse.Models.HarpeAceExtremeOmni(),
        _ => null,
    };

    /// <summary>Windows DetectMouse and Connect(AsusMouse): connect, sync up to 3 times, drop on disconnect.</summary>
    private static void DetectMouse(Mouse.AsusMouse am)
    {
        lock (_lock)
        {
            if (!am.IsDeviceConnected(asusHidDevices) || ConnectedMice.Contains(am))
                return;
        }

        Logger.WriteLine("Detected a new " + am.GetDisplayName() + " . Connecting...");
        try
        {
            am.Connect();
        }
        catch (IOException e)
        {
            Logger.WriteLine(am.GetDisplayName() + " failed to connect to device: " + e.Message);
            return;
        }

        int tries = 0;
        while (!am.IsDeviceReady && tries < 3)
        {
            Thread.Sleep(250);
            Logger.WriteLine(am.GetDisplayName() + " synchronising. Try " + (tries + 1));
            am.SynchronizeDevice();
            ++tries;
        }

        lock (_lock)
        {
            if (AsusPeripheralsDisabled || ConnectedMice.Contains(am))
            {
                am.Dispose();
                return;
            }
            lock (_listLock)
                ConnectedMice.Add(am);
        }
        am.Disconnect += Mouse_Disconnect;
        am.ButtonBindingsChanged += ButtonBindingsChanged;
        Logger.WriteLine($"Peripherals: connected {am.GetDisplayName()}");
        DeviceChanged?.Invoke();
        Input.MouseCombos.RegisterKeys();
    }

    private static void ButtonBindingsChanged(object? sender, EventArgs e) => Input.MouseCombos.RegisterKeys();

    private static void Mouse_Disconnect(object? sender, EventArgs e)
    {
        if (sender is not Mouse.AsusMouse am)
            return;
        am.Disconnect -= Mouse_Disconnect;
        am.ButtonBindingsChanged -= ButtonBindingsChanged;
        lock (_lock)
        {
            lock (_listLock)
                ConnectedMice.Remove(am);
        }
        Logger.WriteLine(am.GetDisplayName() + " reported disconnect.");
        am.Dispose();
        DeviceChanged?.Invoke();
        Input.MouseCombos.RegisterKeys();
    }

    internal static void DetectMouse(IMousePeripheral mouse)
    {
        if (mouse.IsDeviceConnected())
        {
            lock (_lock)
            {
                // Checked again here: the box can be ticked while a scan runs.
                if (mouse is LogitechMouse && LogitechDisabled)
                    return;
                if (ConnectedMice.Any(m => m.GetDisplayName() == mouse.GetDisplayName()))
                    return;

                try
                {
                    mouse.Connect();
                    mouse.SynchronizeDevice();
                    if (mouse is Logitech.LogitechMouse logi)
                        logi.ApplySavedSettings();
                    lock (_listLock)
                        ConnectedMice.Add(mouse);
                    DeviceChanged?.Invoke();
                    Logger.WriteLine($"Peripherals: connected {mouse.GetDisplayName()}");
                }
                catch (Exception ex)
                {
                    Logger.WriteLine($"Peripherals: failed to connect {mouse.GetDisplayName()}: {ex.Message}");
                    try
                    { mouse.Disconnect(); }
                    catch { }
                }
            }
        }
    }

    /// <summary>Re-reads battery for all mice, headsets and keyboards. Prunes devices with dead
    /// HID handles and triggers re-detection for reconnect.</summary>
    public static void RefreshBatteryForAllDevices(bool force = false)
    {
        bool pruned = false;
        lock (_lock)
        {
            foreach (var m in ConnectedMice)
            {
                try
                {
                    m.ReadBattery();
                }
                catch (Exception ex)
                {
                    Logger.WriteLine($"Peripherals: battery read failed: {ex.Message}");
                }
            }

            // Prune devices with dead HID handles.
            for (int i = ConnectedMice.Count - 1; i >= 0; i--)
            {
                if (ConnectedMice[i] is LogitechMouse logi && logi.IsDeviceStale)
                {
                    Logger.WriteLine($"Peripherals: {logi.GetDisplayName()} stale, removing for re-detect");
                    try
                    { logi.Disconnect(); }
                    catch { }
                    lock (_listLock)
                        ConnectedMice.RemoveAt(i);
                    pruned = true;
                }
            }
        }

        Headset.HeadsetList.RefreshBattery();
        Keyboard.KeyboardList.RefreshBattery();

        if (pruned)
        {
            DeviceChanged?.Invoke();
            // Device may reappear at a different hidraw path.
            Task.Run(() =>
            {
                try
                { DetectAllMice(); }
                catch (Exception ex)
                { Logger.WriteLine($"Peripherals: re-detect after stale prune failed: {ex.Message}"); }
            });
        }
    }

    /// <summary>Streams a single colour to all connected mice (Aura Sync).</summary>
    public static void StreamMouseColor(Color color)
    {
        lock (_lock)
        {
            foreach (var mouse in ConnectedMice)
            {
                try
                {
                    mouse.WriteColorDirect(color);
                }
                catch
                {
                    // Swallow, streaming is best-effort
                }
            }
        }
    }

    /// <summary>Detects Logitech mice connected directly via USB or Bluetooth.</summary>
    public static void DetectLogitechMice()
    {
        if (LogitechDisabled)
            return;
        // G PRO family
        DetectMouse(new GProWired());
        DetectMouse(new GProWireless());
        DetectMouse(new GProXSuperlight());
        DetectMouse(new GProXSuperlight2());

        // G series gaming (current)
        DetectMouse(new G402());
        DetectMouse(new G403());
        DetectMouse(new G502());
        DetectMouse(new G502ProteusSpectrum());
        DetectMouse(new G502Hero());
        DetectMouse(new G502Lightspeed());
        DetectMouse(new G502X());
        DetectMouse(new G502XPlus());
        DetectMouse(new G502XLightspeed());
        DetectMouse(new G604());
        DetectMouse(new G703Lightspeed());
        DetectMouse(new G703());
        DetectMouse(new G900());
        DetectMouse(new G903Lightspeed());
        DetectMouse(new G903Hero());

        // G series legacy (HID++ 1.0, wired USB only)
        DetectMouse(new G9());
        DetectMouse(new G9x());
        DetectMouse(new G500());
        DetectMouse(new G500s());
        DetectMouse(new G700());
        DetectMouse(new G700s());

        // MX series productivity
        DetectMouse(new MXMasterBT());
        DetectMouse(new MXMasterBTv2());
        DetectMouse(new MXMaster2SBT());
        DetectMouse(new MXMaster3BT());
        DetectMouse(new MXMaster3S());
        DetectMouse(new MXMaster3SBT());
        DetectMouse(new MXMaster3SBTv2());
        DetectMouse(new MXMaster3SBusinessBT(0xB035));
        DetectMouse(new MXMaster3SBusinessBT(0xB044));
        DetectMouse(new MXMaster4BT());
        DetectMouse(new MXAnywhere3BT());
        DetectMouse(new MXAnywhere3S());
        DetectMouse(new MXAnywhere3SBT());
        DetectMouse(new MXAnywhere2SBT());
        DetectMouse(new MXVertical());
        DetectMouse(new MXVerticalBT());
        DetectMouse(new MXErgoBT());
        DetectMouse(new LiftBT(0xB031, "LIFT (BT)"));
        DetectMouse(new LiftBT(0xB033, "LIFT for Business (BT)"));
        DetectMouse(new MXRevolution());
        DetectMouse(new MX518());
        DetectMouse(new M500S());

        // Keyboards (HID++ devices, mouse-specific UI auto-hides)
        DetectMouse(new CraftKeyboard());
        DetectMouse(new MXKeysKeyboard());
        DetectMouse(new G915TKL());
        DetectMouse(new G213());
        DetectMouse(new G512());
        DetectMouse(new G815());
        DetectMouse(new K845());
        DetectMouse(new ProGamingKeyboard());
        DetectMouse(new IlluminatedKeyboard());

        // Headsets (battery + connection features)
        DetectMouse(new G533Headset());
        DetectMouse(new G535Headset());
        DetectMouse(new G733Headset());
        DetectMouse(new G733HeadsetNew());
        DetectMouse(new G935Headset());
        DetectMouse(new ProXHeadset());
    }

    /// <summary>True when the last receiver scan found a plugged-in Logitech receiver.</summary>
    public static bool ReceiverPlugged { get; private set; }

    /// <summary>
    /// Scans for known Logitech wireless receivers and enumerates paired devices.
    /// Devices discovered through receivers are added to ConnectedMice.
    /// </summary>
    public static void DetectLogitechReceivers()
    {
        if (LogitechDisabled || LogitechReceiver.PairingActive)
            return;
        bool plugged = false;
        foreach (var entry in ReceiverInfo.KnownReceivers)
        {
            try
            {
                using var receiver = new LogitechReceiver(entry);
                if (!receiver.IsConnected())
                    continue;
                plugged = true;

                Logger.WriteLine($"Peripherals: found {entry.Name} (0x{entry.ProductId:X4})");

                var mice = receiver.DiscoverDevices();
                foreach (var mouse in mice)
                {
                    lock (_lock)
                    {
                        if (LogitechDisabled)
                            return;
                        var connected = ConnectedMice.Select(m => (m.GetDisplayName(), (m as LogitechReceiverMouse)?.Slot));
                        if (HidPPDecode.IsPairedDeviceConnected(connected, mouse.GetDisplayName(), mouse.Slot))
                            continue;

                        try
                        {
                            mouse.Connect();
                            mouse.SynchronizeDevice();
                            if (mouse is Logitech.LogitechMouse logi)
                                logi.ApplySavedSettings();
                            lock (_listLock)
                                ConnectedMice.Add(mouse);
                            DeviceChanged?.Invoke();
                            Logger.WriteLine($"Peripherals: connected {mouse.GetDisplayName()} via receiver");
                        }
                        catch (Exception ex)
                        {
                            Logger.WriteLine($"Peripherals: failed to connect {mouse.GetDisplayName()} via receiver: {ex.Message}");
                            try
                            { mouse.Disconnect(); }
                            catch { }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.WriteLine($"Peripherals: receiver scan failed for 0x{entry.ProductId:X4}: {ex.Message}");
            }
        }
        if (plugged != ReceiverPlugged)
        {
            ReceiverPlugged = plugged;
            DeviceChanged?.Invoke();
        }
    }

    /// <summary>Drops the devices connected through receivers and scans the receivers again (after a pair or unpair).</summary>
    public static void RescanReceivers()
    {
        lock (_lock)
        {
            for (int i = ConnectedMice.Count - 1; i >= 0; i--)
            {
                if (ConnectedMice[i] is not LogitechReceiverMouse m)
                    continue;
                try
                { m.Disconnect(); }
                catch { }
                lock (_listLock)
                    ConnectedMice.RemoveAt(i);
            }
        }
        DeviceChanged?.Invoke();
        DetectLogitechReceivers();
    }

    /// <summary>Detects all supported mice (ASUS + Logitech) and ASUS keyboards.</summary>
    public static void DetectAllMice()
    {
        DetectAllAsusMice();
        Headset.HeadsetList.DetectAll();
        Keyboard.KeyboardList.DetectAll();
        DetectLogitechMice();
        DetectLogitechReceivers();
    }

    /// <summary>Drops disabled-vendor devices and re-detects enabled ones.
    /// Called when the user toggles the disable checkboxes.</summary>
    public static void NotifyConfigChanged()
    {
        lock (_lock)
        {
            for (int i = ConnectedMice.Count - 1; i >= 0; i--)
            {
                var m = ConnectedMice[i];
                bool drop = (LogitechDisabled && m is LogitechMouse)
                         || (AsusPeripheralsDisabled && m is Mouse.AsusMouse);
                if (!drop)
                    continue;

                try
                { m.Disconnect(); }
                catch { }
                lock (_listLock)
                    ConnectedMice.RemoveAt(i);
            }
        }
        Headset.HeadsetList.DropIfDisabled();
        Keyboard.KeyboardList.DropIfDisabled();

        // Fire the UI update first so a vendor switching from on -> off
        // empties the panel without waiting for any rediscovery work.
        DeviceChanged?.Invoke();
        Input.MouseCombos.RegisterKeys();

        // Re-detect enabled vendors on a background thread.
        if (!LogitechDisabled || !AsusPeripheralsDisabled || !Headset.HeadsetList.Disabled)
        {
            Task.Run(() =>
            {
                try
                { DetectAllMice(); }
                catch (Exception ex)
                { Logger.WriteLine($"Peripherals: re-detect after config change failed: {ex.Message}"); }
            });
        }
    }

    private static bool _hidEventsRegistered;

    /// <summary>Subscribes to HidSharp device-change events to re-scan on plug/unplug.</summary>
    public static void RegisterForDeviceEvents()
    {
        // Always subscribe once. Handler short-circuits when all three are off.
        if (_hidEventsRegistered)
            return;

        try
        {
            DeviceList.Local.Changed += (_, _) =>
            {
                if (LogitechDisabled && AsusPeripheralsDisabled && Headset.HeadsetList.Disabled)
                    return;
                Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(_ => DetectAllMice());
            };
            _hidEventsRegistered = true;
        }
        catch (Exception ex)
        {
            Logger.WriteLine($"Peripherals: HID event registration failed: {ex.Message}");
        }
    }
}
