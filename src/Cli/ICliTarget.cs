using GHelper.Linux.Gpu;

namespace GHelper.Linux.Cli;

/// <summary>
/// The app as the command line sees it. <see cref="CliDispatcher"/> reads
/// values and calls these members; the running app implements them.
/// Null or empty values mean the laptop does not have the feature.
/// </summary>
public interface ICliTarget
{
    /// <summary>Performance modes in cycle order: id and display name.</summary>
    IReadOnlyList<(int Id, string Name)> Modes { get; }
    int Mode { get; }
    void SetMode(int id);

    GpuMode? Gpu { get; }
    /// <summary>The switch as the GPU buttons start it. Blocks up to a minute.
    /// DriverBlocking: apps use the dGPU.</summary>
    GpuSwitchResult SwitchGpu(GpuMode mode);
    /// <summary>The apps that use the dGPU, as "name (pid)". Never the desktop session.</summary>
    IReadOnlyList<string> GpuApps();
    /// <summary>This session can release the driver after the apps close.</summary>
    bool CanCloseGpuApps { get; }
    /// <summary>Close the apps (SIGTERM, then SIGKILL) and switch. DriverBlocking
    /// with the apps that are still running, else the result of the switch.</summary>
    (GpuSwitchResult Result, IReadOnlyList<string> Survivors) CloseGpuAppsAndSwitch(GpuMode mode);

    int? ChargeLimit { get; }
    /// <summary>Returns the limit the battery took.</summary>
    int SetChargeLimit(int percent);
    bool ChargeFull { get; }
    void SetChargeFull(bool on);

    /// <summary>Refresh rates of the laptop screen, empty when it has one.</summary>
    IReadOnlyList<int> RefreshRates { get; }
    int RefreshRate { get; }
    bool RefreshAuto { get; }
    void SetRefreshAuto();
    void SetRefreshRate(int hz);

    bool? Overdrive { get; }
    void SetOverdrive(bool on);

    bool HasMiniLed { get; }
    /// <summary>Returns the new mode number, or -1 when it did not change.</summary>
    int CycleMiniLed();

    int? Keyboard { get; }
    int KeyboardMax { get; }
    void SetKeyboard(int level);

    /// <summary>Lighting modes as ids, for example "static" or "color-cycle".</summary>
    IReadOnlyList<string> AuraModes { get; }
    string? Aura { get; }
    void SetAura(string mode);

    IReadOnlyList<string> Actions { get; }
    void RunAction(string action);

    IReadOnlyList<string> Windows { get; }
    void Open(string window);

    void ToggleOsk();
    void Show();
    void Hide();
    void Quit();
}
