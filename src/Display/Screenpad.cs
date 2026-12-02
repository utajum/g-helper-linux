using GHelper.Linux.Helpers;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Display;

// ScreenPad, the second screen of Zenbook Duo and Zephyrus Duo models.
// asus-wmi exposes it as the "asus_screenpad" backlight: brightness 0-255,
// bl_power 0 (on) or 4 (off).
public static class Screenpad
{
    private const string Dir = "/sys/class/backlight/asus_screenpad";
    private const int PowerOn = 0;
    private const int PowerOff = 4;
    private const int SyncMs = 1000;

    private static Timer? _sync;
    private static int _lastMain = -1;

    private static string Attr(string name) => Path.Combine(Dir, name);

    public static bool IsAvailable() => Directory.Exists(Dir);

    public static bool IsOn() => SysfsHelper.ReadInt(Attr("bl_power"), PowerOn) == PowerOn;

    public static void SetOn(bool on)
    {
        SysfsHelper.WriteInt(Attr("bl_power"), on ? PowerOn : PowerOff);
        AppConfig.Set("screenpad_off", on ? 0 : 1);
    }

    /// <summary>Brightness in percent, or -1 when it cannot be read.</summary>
    public static int GetBrightness()
    {
        int max = SysfsHelper.ReadInt(Attr("max_brightness"));
        int cur = SysfsHelper.ReadInt(Attr("brightness"));
        return max > 0 && cur >= 0 ? (int)Math.Round(cur * 100.0 / max) : -1;
    }

    public static void SetBrightness(int percent)
    {
        int max = SysfsHelper.ReadInt(Attr("max_brightness"));
        if (max <= 0)
            return;

        percent = Math.Clamp(percent, 0, 100);
        SysfsHelper.WriteInt(Attr("brightness"), (int)Math.Round(percent * max / 100.0));
        AppConfig.Set("screenpad", percent);
    }

    /// <summary>Key action: turn the ScreenPad on and change its brightness. Returns the new percent.</summary>
    public static int ChangeBrightness(int delta)
    {
        if (!IsOn())
            SetOn(true);
        int percent = Math.Clamp(GetBrightness() + delta, 0, 100);
        SetBrightness(percent);
        return percent;
    }

    /// <summary>The ScreenPad brightness follows the main screen.</summary>
    public static bool Sync
    {
        get => AppConfig.Is("screenpad_sync");
        set
        {
            AppConfig.Set("screenpad_sync", value ? 1 : 0);
            UpdateSync();
        }
    }

    /// <summary>Startup: restore the saved state, then follow the main screen when set.</summary>
    public static void Init()
    {
        if (!IsAvailable())
            return;

        int saved = AppConfig.Get("screenpad", -1);
        if (saved >= 0)
            SetBrightness(saved);
        if (AppConfig.Is("screenpad_off"))
            SetOn(false);
        UpdateSync();
    }

    private static void UpdateSync()
    {
        if (Sync)
        {
            _lastMain = -1;
            _sync ??= new Timer(_ => FollowMain(), null, 0, SyncMs);
        }
        else
        {
            _sync?.Dispose();
            _sync = null;
        }
    }

    // Brightness keys change the main screen through the desktop, so poll it.
    private static void FollowMain()
    {
        int main = App.Display?.GetBrightness() ?? -1;
        if (main < 0 || main == _lastMain)
            return;
        _lastMain = main;
        SetBrightness(main);
    }
}
