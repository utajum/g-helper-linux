namespace GHelper.Linux.USB;

/// <summary>
/// AURA keyboard RGB modes.
/// Values 0-12 match the AURA HID protocol byte values.
/// Values 20+ are software-driven "custom RGB" modes that don't use
/// the firmware mode bytes - they timer-paint via ApplyDirect.
/// </summary>
public enum AuraMode : int
{
    AuraStatic = 0,
    AuraBreathe = 1,
    AuraColorCycle = 2,
    AuraRainbow = 3,
    Star = 4,
    Rain = 5,
    Highlight = 6,
    Laser = 7,
    Ripple = 8,
    AuraStrobe = 10,
    Comet = 11,
    Flash = 12,
    // CPU temp -> keyboard color. Blue idle, red hot. Run a load (e.g. stress-ng --cpu 4) to warm it up.
    Heatmap = 20,
    // GPU mode -> keyboard color. Eco=green, Std=yellow, Ultimate=red. Refreshes when you switch via tray menu.
    GpuMode = 21,
    // Screen colors -> keyboard (+ lightbar on Strix). Captured via X11 or the Wayland portal.
    Ambient = 22,
    // Battery % -> keyboard color. Red low, yellow mid, lime full. Unplug AC to watch it drift.
    Battery = 23,
    // Two-color gradient across keyboard + lightbar zones (Strix only). Pick Color1 + Color2; blends left->right.
    Gradient = 24,
    // 8-zone diagnostic rainbow (R/O/Y/G/C/B/M/W) painted across keyboard + lightbar.
    // Used to verify zone wiring on per-key/multi-zone hardware after detection.
    ZoneTest = 25,
    // Colors painted per key in the laptop keyboard window (aura_keys).
    Custom = 26,
}

/// <summary>
/// AURA animation speed.
/// </summary>
public enum AuraSpeed : int
{
    Slow = 0,
    Normal = 1,
    Fast = 2,
}
