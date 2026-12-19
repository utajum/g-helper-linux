using Avalonia.Threading;
using GHelper.Linux.Gpu;
using GHelper.Linux.Gpu.NVidia;
using GHelper.Linux.Helpers;
using GHelper.Linux.Input;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Cli;

/// <summary>
/// The running app behind the command line, called on the command socket
/// thread. Each member makes the same calls as its button, on the same
/// thread: the UI thread, except where the button starts a task. Those stay
/// on the socket thread: the GPU switch (up to a minute) and the lighting apply.
/// </summary>
internal sealed class AppCliTarget : ICliTarget
{
    private static T Ui<T>(Func<T> f) => Dispatcher.UIThread.Invoke(f);
    private static void Ui(Action a) => Dispatcher.UIThread.Invoke(a);

    // Actions that need a key held down or do nothing.
    private static readonly string[] NoCliActions = ["none", "dictate"];

    public IReadOnlyList<(int Id, string Name)> Modes => Ui(() =>
        GHelper.Linux.Mode.Modes.GetList().Select(id => (id, GHelper.Linux.Mode.Modes.GetName(id))).ToList());

    public int Mode => Ui(GHelper.Linux.Mode.Modes.GetCurrent);

    public void SetMode(int id) => Ui(() =>
    {
        App.Mode?.SetPerformanceMode(id, notify: true);
        App.UpdateTrayIcon();
        App.MainWindowInstance?.RefreshPerformanceMode();
    });

    public GpuMode? Gpu => Ui(() =>
        App.Wmi?.IsGpuEcoAvailable() == true && App.GpuModeCtrl is { } gpu ? gpu.GetCurrentMode() : (GpuMode?)null);

    public GpuSwitchResult SwitchGpu(GpuMode mode) => Refreshed(App.GpuModeCtrl?.RequestModeSwitch(mode) ?? GpuSwitchResult.Failed);

    public IReadOnlyList<string> GpuApps() => Names(GpuSwitchNow.Holders());

    public bool CanCloseGpuApps => GpuSwitchNow.Possible(App.Wmi?.GetGpuMuxMode() ?? -1,
        AppConfig.IsBpfGpuBackend(), Display.DisplayBackendFactory.IsWaylandSession());

    public (GpuSwitchResult Result, IReadOnlyList<string> Survivors) CloseGpuAppsAndSwitch(GpuMode mode)
    {
        if (App.GpuModeCtrl is not { } gpu)
            return (GpuSwitchResult.Failed, []);
        var (result, survivors) = GpuSwitchNow.Run(gpu, mode);
        return (Refreshed(result), Names(survivors));
    }

    private static GpuSwitchResult Refreshed(GpuSwitchResult result)
    {
        Ui(() => App.MainWindowInstance?.RefreshGpuModePublic());
        return result;
    }

    private static List<string> Names(IReadOnlyList<NvidiaHolder> holders) =>
        holders.Select(h => $"{h.Comm} ({h.Pid})").ToList();

    // During a one-time full charge the firmware limit is 100%: the saved one is the limit.
    public int? ChargeLimit => Ui(() =>
    {
        if (Battery.BatteryControl.ChargeFull)
            return Battery.BatteryControl.GetSavedChargeLimit();
        int limit = App.Wmi?.GetBatteryChargeLimit() ?? -1;
        return limit > 0 ? limit : (int?)null;
    });

    public int SetChargeLimit(int percent) => Ui(() =>
    {
        int actual = Battery.BatteryControl.SetBatteryChargeLimit(percent);
        App.MainWindowInstance?.RefreshBatteryPublic();
        return actual;
    });

    public bool ChargeFull => Ui(() => Battery.BatteryControl.ChargeFull);

    public void SetChargeFull(bool on) => Ui(() =>
    {
        if (on)
            Battery.BatteryControl.SetBatteryLimitFull();
        else
            Battery.BatteryControl.UnSetBatteryLimitFull();
        App.MainWindowInstance?.RefreshBatteryPublic();
    });

    public IReadOnlyList<int> RefreshRates => Ui(() => App.Display?.GetAvailableRefreshRates() ?? []);
    public int RefreshRate => Ui(() => App.Display?.GetRefreshRate() ?? 0);
    public bool RefreshAuto => Ui(() => AppConfig.Is("screen_auto"));

    public void SetRefreshAuto() => Ui(() =>
    {
        AppConfig.Set("screen_auto", 1);
        (Avalonia.Application.Current as App)?.AutoScreen();
        App.MainWindowInstance?.RefreshScreenPublic();
    });

    public void SetRefreshRate(int hz) => Ui(() =>
    {
        AppConfig.Set("screen_auto", 0);
        App.Display?.SetRefreshRate(hz);
        App.MainWindowInstance?.RefreshScreenPublic();
    });

    public bool? Overdrive => Ui(() =>
        App.Wmi is { } wmi && wmi.IsFeatureSupported(AsusAttributes.PanelOd) ? wmi.GetPanelOverdrive() : (bool?)null);

    public void SetOverdrive(bool on) => Ui(() =>
    {
        App.Wmi?.SetPanelOverdrive(on);
        AppConfig.Set("panel_od", on ? 1 : 0);
        App.MainWindowInstance?.RefreshScreenPublic();
    });

    public bool HasMiniLed => Ui(() => App.Wmi?.IsFeatureSupported(AsusAttributes.MiniLedMode) == true);

    public int CycleMiniLed() => Ui(GHelper.Linux.Display.MiniLed.CycleMode);

    // As the keyboard button: a driver max of 0 is an on/off light.
    public int? Keyboard => Ui(() => App.Wmi is { } wmi ? Math.Max(wmi.GetKeyboardBrightness(), 0) : (int?)null);
    public int KeyboardMax => Ui(() => Math.Max(1, App.Wmi?.KbdMaxBrightness ?? 0));

    public void SetKeyboard(int level) => Ui(() =>
    {
        // HID command and sysfs write, as the keyboard button.
        USB.Aura.ApplyBrightness(level, "Command line");
        AppConfig.Set(USB.Aura.GetBrightnessConfigKey(), level);
        App.MainWindowInstance?.RefreshKeyboard();
        App.MainWindowInstance?.RefreshExtraKeyboardBrightness();
    });

    public IReadOnlyList<string> AuraModes => Ui(() =>
        USB.LenovoRgb.IsAvailable() ? USB.LenovoRgb.GetModes().Values.Select(CliDispatcher.Slug).ToList()
        : USB.Aura.IsAvailable() ? USB.Aura.GetModes().Keys.Select(m => CliDispatcher.Slug(m.ToString())).ToList()
        : []);

    public string? Aura => Ui(() =>
        USB.LenovoRgb.IsAvailable() ? CliDispatcher.Slug(USB.LenovoRgb.GetModes().GetValueOrDefault(USB.LenovoRgb.ModeId, ""))
        : USB.Aura.IsAvailable() ? CliDispatcher.Slug(((USB.AuraMode)AppConfig.Get("aura_mode")).ToString())
        : null);

    public void SetAura(string mode)
    {
        bool lenovo = Ui(() =>
        {
            if (USB.LenovoRgb.IsAvailable())
            {
                USB.LenovoRgb.SetMode(USB.LenovoRgb.GetModes().First(m => CliDispatcher.Slug(m.Value) == mode).Key);
                return true;
            }
            var aura = USB.Aura.GetModes().Keys.First(m => CliDispatcher.Slug(m.ToString()) == mode);
            AppConfig.Set("aura_mode", (int)aura);
            USB.Aura.Mode = aura;
            return false;
        });
        // The lighting combo applies off the UI thread too.
        if (lenovo)
            USB.LenovoRgb.Apply();
        else
            USB.Aura.ApplyAura();
        Ui(() => App.MainWindowInstance?.RefreshKeyboard());
    }

    public IReadOnlyList<string> Actions => Ui(() =>
        InputDispatcher.AvailableKeyActions.Keys.Where(a => !NoCliActions.Contains(a)).ToList());

    public void RunAction(string action) => Ui(() => InputDispatcher.ExecuteKeyAction(action));

    public IReadOnlyList<string> Windows => Ui(() =>
        App.MainWindowInstance?.CliWindows() ?? (IReadOnlyList<string>)["main"]);

    public void Open(string window) => Ui(() =>
    {
        if (window == "main")
            App.ShowMainWindow();
        else
            App.MainWindowInstance?.OpenCliWindow(window);
    });

    public void ToggleOsk() => Ui(App.ToggleOskWindow);

    public void Show() => Ui(App.ShowMainWindow);

    public void Hide() => Ui(() => App.HideWindows());

    public void Quit() => Dispatcher.UIThread.Post(App.Quit);
}
