using System.Globalization;
using System.Text.RegularExpressions;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Speech;

/// <summary>
/// The keyboard layout of the desktop, read through its tools: busctl on KDE, gsettings
/// on GNOME, localectl for the system default. <paramref name="run"/> runs a tool and
/// returns its output, or null when it fails.
/// </summary>
internal sealed class KeyboardLayout(Func<string, string[], string?> run)
{
    /// <summary>The desktop of this session; each tool call waits at most 1 s.</summary>
    internal static readonly KeyboardLayout Desktop = new((command, args) => SysfsHelper.RunCommandWithTimeout(command, args, 1000));

    /// <summary>The active layout as "de+nodeadkeys" or "us": KDE, then GNOME, then the
    /// system default, then "us".</summary>
    internal string Active()
    {
        if (KdeReplies() is { } kde && KdeIndex(kde.Index) is { } i)
        {
            var layouts = KdeLayouts(kde.List);
            if (i < layouts.Count && layouts[i].Length > 0)
                return layouts[i];
        }
        return GnomeLayout(run("gsettings", ["get", "org.gnome.desktop.input-sources", "mru-sources"]))
            ?? GnomeLayout(run("gsettings", ["get", "org.gnome.desktop.input-sources", "sources"]))
            ?? LocaleLayout(run("localectl", ["status"]))
            ?? "us";
    }

    /// <summary>Runs <paramref name="type"/>. On KDE, when the active layout has no Latin
    /// letters, the first Latin layout of the list is active meanwhile and the old one
    /// comes back after.</summary>
    internal void WithLatinLayout(Func<string, bool> hasLatin, Action type)
    {
        var swap = LatinSwap(hasLatin);
        if (swap is { } s)
            SetKdeLayout(s.To);
        try
        {
            type();
        }
        finally
        {
            if (swap is { } back)
                SetKdeLayout(back.From);
        }
    }

    private (int From, int To)? LatinSwap(Func<string, bool> hasLatin)
    {
        if (KdeReplies() is not { } kde || KdeIndex(kde.Index) is not { } active)
            return null;
        var layouts = KdeLayouts(kde.List);
        if (active >= layouts.Count || hasLatin(layouts[active]))
            return null;
        for (int i = 0; i < layouts.Count; i++)
            if (hasLatin(layouts[i]))
                return (active, i);
        return null;
    }

    private void SetKdeLayout(int index) =>
        KdeKeyboard("setLayout", "u", index.ToString(CultureInfo.InvariantCulture));

    // The busctl replies of KDE for the active layout and the layout list; null outside KDE.
    private (string Index, string List)? KdeReplies() =>
        KdeKeyboard("getLayout") is { } index && KdeKeyboard("getLayoutsList") is { } list ? (index, list) : null;

    private string? KdeKeyboard(string method, params string[] args) =>
        run("busctl", ["--user", "call", "org.kde.keyboard", "/Layouts", "org.kde.KeyboardLayouts", method, .. args]);

    // busctl "u 1" to 1.
    private static int? KdeIndex(string reply) =>
        Regex.Match(reply, @"^u (\d+)") is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;

    // busctl getLayoutsList "a(sss) 2 "us" "" "English (US)" "de" "nodeadkeys" "German"" to us, de+nodeadkeys.
    private static List<string> KdeLayouts(string list)
    {
        var fields = Regex.Matches(list, "\"([^\"]*)\"").Select(m => m.Groups[1].Value).ToList();
        var layouts = new List<string>();
        for (int i = 0; i + 1 < fields.Count; i += 3)
            layouts.Add(fields[i + 1].Length > 0 ? $"{fields[i]}+{fields[i + 1]}" : fields[i]);
        return layouts;
    }

    // gsettings "[('xkb', 'de+nodeadkeys'), ('xkb', 'us')]": the first xkb source.
    private static string? GnomeLayout(string? sources)
    {
        if (sources == null)
            return null;
        var m = Regex.Match(sources, @"\('xkb', '([^']+)'\)");
        return m.Success ? m.Groups[1].Value : null;
    }

    // localectl "X11 Layout: de,us" and "X11 Variant: nodeadkeys,".
    private static string? LocaleLayout(string? status)
    {
        if (status == null)
            return null;
        var layout = Regex.Match(status, @"X11 Layout:\s*([^\s,]+)");
        if (!layout.Success)
            return null;
        var variant = Regex.Match(status, @"X11 Variant:\s*([^\s,]*)");
        return variant.Success && variant.Groups[1].Value.Length > 0
            ? $"{layout.Groups[1].Value}+{variant.Groups[1].Value}"
            : layout.Groups[1].Value;
    }
}
