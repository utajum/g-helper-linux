using System.Globalization;
using System.Text.RegularExpressions;
using GHelper.Linux.Helpers;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Speech;

/// <summary>
/// Desktop portals name an app that is not sandboxed after its systemd unit
/// ("app-ghelper@x.service", "app-ghelper-x.scope"). Started from a terminal, the app
/// runs in the terminal's unit, and the portal takes it for the terminal: KDE then keeps
/// the shortcut under the terminal's name and does not answer. <see cref="EnsureAsync"/>
/// moves the app into a scope of its own first.
/// </summary>
internal static partial class AppScope
{
    internal const string AppId = "ghelper";

    /// <summary>Moves this process into "app-ghelper-PID.scope" when its unit names
    /// another app. Does nothing outside a systemd user session.</summary>
    internal static async Task EnsureAsync()
    {
        string? unit = CurrentUnit();
        if (unit == null || AppIdOf(unit) == AppId)
            return;
        string pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        string scope = $"app-{AppId}-{pid}.scope";
        await Task.Run(() => SysfsHelper.RunCommandWithTimeout("busctl",
            ["--user", "call", "org.freedesktop.systemd1", "/org/freedesktop/systemd1",
             "org.freedesktop.systemd1.Manager", "StartTransientUnit", "ssa(sv)a(sa(sv))",
             scope, "fail", "1", "PIDs", "au", "1", pid, "0"], 2000));
        // systemd moves the process in a job: wait until the cgroup shows the scope.
        for (int i = 0; i < 20 && CurrentUnit() != scope; i++)
            await Task.Delay(50);
        Logger.WriteLine(CurrentUnit() == scope
            ? $"AppScope: moved from {unit} to {scope}"
            : $"AppScope: still in {unit}, the desktop may not know the app");
    }

    private static string? CurrentUnit()
    {
        try
        {
            return UnitOf(File.ReadAllText("/proc/self/cgroup"));
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>The unit of the user manager in a /proc/PID/cgroup text: the first part
    /// after "user@UID.service" that is not a slice. Null outside a user session.</summary>
    internal static string? UnitOf(string cgroup)
    {
        foreach (var line in cgroup.Split('\n'))
        {
            // The unified hierarchy, the one systemd uses.
            if (!line.StartsWith("0::", StringComparison.Ordinal))
                continue;
            var parts = line[3..].Split('/', StringSplitOptions.RemoveEmptyEntries);
            int user = Array.FindIndex(parts, p => UserManager().IsMatch(p));
            return user < 0 ? null : parts.Skip(user + 1).FirstOrDefault(p => !p.EndsWith(".slice", StringComparison.Ordinal));
        }
        return null;
    }

    /// <summary>The app id the portal reads from a unit name (xdg-desktop-portal 1.18):
    /// app[-launcher]-ID-RANDOM.scope or app[-launcher]-ID[@RANDOM].service. Null when
    /// the unit names no app.</summary>
    internal static string? AppIdOf(string unit)
    {
        var m = ScopeUnit().Match(unit);
        if (!m.Success)
            m = ServiceUnit().Match(unit);
        return m.Success
            ? HexEscape().Replace(m.Groups[1].Value, h => ((char)int.Parse(h.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString())
            : null;
    }

    [GeneratedRegex(@"^user@\d+\.service$")]
    private static partial Regex UserManager();

    [GeneratedRegex(@"^app-(?:[A-Za-z0-9]+-)?(.+?)(?:-[A-Za-z0-9]*)(?:\.scope|\.slice)$")]
    private static partial Regex ScopeUnit();

    [GeneratedRegex(@"^app-(?:[A-Za-z0-9]+-)?(.+?)(?:@[A-Za-z0-9]*|-autostart)?\.service$")]
    private static partial Regex ServiceUnit();

    [GeneratedRegex(@"\\x([0-9a-fA-F]{2})")]
    private static partial Regex HexEscape();
}
