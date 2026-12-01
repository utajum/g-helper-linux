using System.Runtime.InteropServices;

namespace GHelper.Linux.Platform.Linux;

// Immutable OS detection (Fedora Atomic, Silverblue, Kinoite, Bazzite,
// Universal Blue, openSUSE MicroOS, KDE Linux, SteamOS). /usr/share is read-only on
// these systems so desktop entries and icons go to ~/.local/share/ instead.
public static class ImmutableOs
{
    private static bool? _detected;
    private static bool? _steamOs;

    // True on systems where /usr is read-only: OSTree-based distros,
    // SteamOS (A/B image with steamos-readonly) and any other read-only /usr.
    public static bool IsImmutable => _detected ??=
        !NixOS.IsNixOS && (File.Exists("/run/ostree-booted") || IsSteamOs || IsReadOnly("/usr"));

    // SteamOS 3.x (Steam Deck, Legion Go S factory image and installs).
    public static bool IsSteamOs => _steamOs ??= DetectSteamOs();

    private static bool DetectSteamOs()
    {
        try
        {
            if (File.Exists("/etc/os-release"))
                foreach (var line in File.ReadLines("/etc/os-release"))
                    if (line.StartsWith("ID=") && line[3..].Trim('"') == "steamos")
                        return true;
        }
        catch { }
        return false;
    }

    // True when path, or its nearest existing parent, is on a read-only mount
    // right now (symlinks followed). Examples: /usr/local on stock SteamOS with
    // steamos-readonly enabled, and on KDE Linux, which has no /usr/local.
    public static bool IsReadOnly(string path)
    {
        while (!Directory.Exists(path) && Path.GetDirectoryName(path) is { } parent)
            path = parent;
        var buf = new ulong[32]; // struct statvfs; f_flag is the 10th field
        return statvfs(path, buf) == 0 && (buf[9] & StRdOnly) != 0;
    }

    private const ulong StRdOnly = 1;

    [DllImport("libc")]
    private static extern int statvfs(string path, [Out] ulong[] buf);

    // ~/.local/share/applications/ghelper.desktop
    public static string UserDesktopPath()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".local", "share", "applications", "ghelper.desktop");
    }

    // ~/.local/share/icons/hicolor/256x256/apps/ghelper.png
    public static string UserIconPath()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".local", "share", "icons", "hicolor", "256x256", "apps", "ghelper.png");
    }
}
