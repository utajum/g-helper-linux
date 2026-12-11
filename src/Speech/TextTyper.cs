using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using GHelper.Linux.Helpers;
using GHelper.Linux.Input;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Speech;

/// <summary>
/// Types text into the focused app. On KWin it sends the characters themselves, so the
/// layout does not matter. Elsewhere a uinput virtual keyboard sends, for each character,
/// the key and modifiers that make it on the active keyboard layout (libxkbcommon),
/// because the compositor applies that layout to the key codes.
/// </summary>
internal static partial class TextTyper
{
    private const ushort KeyLeftShift = 42;
    private const ushort KeyRightAlt = 100;

    private static readonly OskUinput Keyboard = new("G-Helper Dictation");
    // Null asks the typing thread to read the active layout again.
    private static readonly BlockingCollection<string?> Queue = new();
    private static readonly Dictionary<string, bool> Latin = new();
    private static Thread? _thread;
    private static KeyMap? _map;
    private static string _layout = "";
    private static bool _kwinLogged;

    /// <summary>Creates the virtual keyboard. Call early: the compositor needs a moment
    /// to add a new keyboard before it reads its keys.</summary>
    internal static bool Start()
    {
        if (!Keyboard.Start())
            return false;
        if (_thread == null)
        {
            _thread = new Thread(TypeLoop) { IsBackground = true, Name = "TextTyper" };
            _thread.Start();
        }
        return true;
    }

    internal static void Stop() => Keyboard.Dispose();

    /// <summary>Queues text to type, in order, on the typing thread.</summary>
    internal static void Type(string text)
    {
        if (text.Length > 0)
            Queue.Add(text);
    }

    /// <summary>Reads the active layout before the next text. Call when dictation starts.</summary>
    internal static void RefreshLayout() => Queue.Add(null);

    private static void TypeLoop()
    {
        foreach (var text in Queue.GetConsumingEnumerable())
        {
            try
            {
                if (text == null || _map == null)
                    LoadMap();
                var map = _map;
                if (text == null || TypeKwin(Plain(text)) || map == null)
                    continue;
                int missing = 0;
                foreach (char c in Plain(text))
                {
                    if (!map.TryGet(c, out var stroke))
                    {
                        missing++;
                        continue;
                    }
                    var mods = new List<ushort>(2);
                    if (stroke.Shift)
                        mods.Add(KeyLeftShift);
                    if (stroke.AltGr)
                        mods.Add(KeyRightAlt);
                    Keyboard.Tap(stroke.Code, mods);
                    // Some apps drop keys that come faster than this.
                    Thread.Sleep(3);
                }
                if (missing > 0)
                    Logger.WriteLine($"TextTyper: {missing} characters are not on layout '{_layout}'");
            }
            catch (Exception ex)
            {
                Logger.WriteLine("TextTyper failed", ex);
            }
        }
    }

    // KWin takes characters, so the layout does not matter in Wayland apps. XWayland apps
    // miss the keys KWin maps on the fly, so on a layout without Latin letters a Latin
    // layout from the user's list is active while the text is typed.
    private static bool TypeKwin(string text)
    {
        using var kwin = KwinFakeInput.Open();
        if (kwin == null)
            return false;
        if (!_kwinLogged)
            Logger.WriteLine("TextTyper: typing through KWin");
        _kwinLogged = true;
        var swap = KdeLatinSwap();
        if (swap is { } s)
            SetKdeLayout(s.To);
        kwin.Type(text);
        kwin.Sync();
        if (swap is { } back)
            SetKdeLayout(back.From);
        return true;
    }

    private static (int From, int To)? KdeLatinSwap()
    {
        string? index = SysfsHelper.RunCommandWithTimeout("busctl",
            ["--user", "call", "org.kde.keyboard", "/Layouts", "org.kde.KeyboardLayouts", "getLayout"], 1000);
        string? list = SysfsHelper.RunCommandWithTimeout("busctl",
            ["--user", "call", "org.kde.keyboard", "/Layouts", "org.kde.KeyboardLayouts", "getLayoutsList"], 1000);
        var idx = Regex.Match(index ?? "", @"^u (\d+)");
        return idx.Success && list != null
            ? LatinSwap(int.Parse(idx.Groups[1].Value), KdeLayouts(list), HasLatin)
            : null;
    }

    private static void SetKdeLayout(int index) =>
        SysfsHelper.RunCommandWithTimeout("busctl",
            ["--user", "call", "org.kde.keyboard", "/Layouts", "org.kde.KeyboardLayouts", "setLayout", "u", index.ToString(CultureInfo.InvariantCulture)], 1000);

    /// <summary>The active layout and the first Latin one in the list, when the active one
    /// has no Latin letters; null when no swap is needed or none is possible.</summary>
    internal static (int From, int To)? LatinSwap(int active, IReadOnlyList<string> layouts, Func<string, bool> hasLatin)
    {
        if (active >= layouts.Count || hasLatin(layouts[active]))
            return null;
        for (int i = 0; i < layouts.Count; i++)
            if (hasLatin(layouts[i]))
                return (active, i);
        return null;
    }

    // A layout that cannot be read counts as Latin, so it is never swapped out.
    private static bool HasLatin(string layout)
    {
        if (!Latin.TryGetValue(layout, out bool latin))
        {
            var (name, variant) = SplitLayout(layout);
            var map = KeyMap.Build(name, variant);
            Latin[layout] = latin = map == null || "abcdefghijklmnopqrstuvwxyz".All(c => map.TryGet(c, out _));
        }
        return latin;
    }

    private static void LoadMap()
    {
        string layout = DetectLayout();
        if (_map != null && layout == _layout)
            return;
        var (name, variant) = SplitLayout(layout);
        _map = KeyMap.Build(name, variant);
        _layout = layout;
        Logger.WriteLine($"TextTyper: layout '{layout}', {_map?.Count ?? 0} characters");
    }

    /// <summary>The text in ASCII: typographic marks become the plain ones on keyboards,
    /// accented letters lose the accent, and other characters are dropped.</summary>
    internal static string Plain(string text) => new(text
        .Replace('\u2019', '\'').Replace('\u2018', '\'')
        .Replace('\u201C', '"').Replace('\u201D', '"')
        .Replace('\u2013', '-').Replace('\u2014', '-')
        .Replace("\u2026", "...")
        .Normalize(NormalizationForm.FormD)
        .Where(char.IsAscii).ToArray());

    /// <summary>"de+nodeadkeys" or "de(nodeadkeys)" to ("de", "nodeadkeys").</summary>
    internal static (string Layout, string Variant) SplitLayout(string layout)
    {
        var m = LayoutPattern().Match(layout.Trim());
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : ("us", "");
    }

    [GeneratedRegex(@"^([a-z]{2,3})(?:[+(]([\w-]+)\)?)?$")]
    private static partial Regex LayoutPattern();

    // The active layout: KDE, then GNOME, then the system default, then "us".
    private static string DetectLayout()
    {
        string? kde = SysfsHelper.RunCommandWithTimeout("busctl",
            ["--user", "call", "org.kde.keyboard", "/Layouts", "org.kde.KeyboardLayouts", "getLayout"], 1000);
        if (kde != null)
        {
            string? list = SysfsHelper.RunCommandWithTimeout("busctl",
                ["--user", "call", "org.kde.keyboard", "/Layouts", "org.kde.KeyboardLayouts", "getLayoutsList"], 1000);
            if (list != null && KdeLayout(kde, list) is { } k)
                return k;
        }
        string? gnome = SysfsHelper.RunCommandWithTimeout("gsettings",
            ["get", "org.gnome.desktop.input-sources", "mru-sources"], 1000);
        if (GnomeLayout(gnome) is { } g)
            return g;
        gnome = SysfsHelper.RunCommandWithTimeout("gsettings",
            ["get", "org.gnome.desktop.input-sources", "sources"], 1000);
        if (GnomeLayout(gnome) is { } g2)
            return g2;
        string? locale = SysfsHelper.RunCommandWithTimeout("localectl", ["status"], 1000);
        return LocaleLayout(locale) ?? "us";
    }

    /// <summary>From busctl "u 1" and "a(sss) 2 "us" "" "English (US)" "de" "nodeadkeys" "German"".</summary>
    internal static string? KdeLayout(string index, string list)
    {
        var idx = Regex.Match(index, @"^u (\d+)");
        if (!idx.Success)
            return null;
        var layouts = KdeLayouts(list);
        int i = int.Parse(idx.Groups[1].Value);
        return i < layouts.Count && layouts[i].Length > 0 ? layouts[i] : null;
    }

    /// <summary>The layouts of busctl getLayoutsList, as "de+nodeadkeys" or "us".</summary>
    internal static List<string> KdeLayouts(string list)
    {
        var fields = Regex.Matches(list, "\"([^\"]*)\"").Select(m => m.Groups[1].Value).ToList();
        var layouts = new List<string>();
        for (int i = 0; i + 1 < fields.Count; i += 3)
            layouts.Add(fields[i + 1].Length > 0 ? $"{fields[i]}+{fields[i + 1]}" : fields[i]);
        return layouts;
    }

    /// <summary>From gsettings "[('xkb', 'de+nodeadkeys'), ('xkb', 'us')]": the first xkb source.</summary>
    internal static string? GnomeLayout(string? sources)
    {
        if (sources == null)
            return null;
        var m = Regex.Match(sources, @"\('xkb', '([^']+)'\)");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>From localectl "X11 Layout: de,us" and "X11 Variant: nodeadkeys,".</summary>
    internal static string? LocaleLayout(string? status)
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

    internal readonly record struct Stroke(ushort Code, bool Shift, bool AltGr);

    /// <summary>Character to key stroke for one XKB layout.</summary>
    internal sealed class KeyMap
    {
        private readonly Dictionary<char, Stroke> _strokes = new();

        internal int Count => _strokes.Count;

        internal bool TryGet(char c, out Stroke stroke) => _strokes.TryGetValue(c, out stroke);

        /// <summary>Null when libxkbcommon or the layout is missing.</summary>
        internal static KeyMap? Build(string layout, string variant)
        {
            IntPtr ctx = IntPtr.Zero, keymap = IntPtr.Zero;
            IntPtr pLayout = Marshal.StringToCoTaskMemUTF8(layout);
            IntPtr pVariant = Marshal.StringToCoTaskMemUTF8(variant);
            try
            {
                ctx = Xkb.xkb_context_new(0);
                if (ctx == IntPtr.Zero)
                    return null;
                var names = new Xkb.RuleNames { Layout = pLayout, Variant = pVariant };
                keymap = Xkb.xkb_keymap_new_from_names(ctx, ref names, 0);
                if (keymap == IntPtr.Zero)
                    return null;

                uint shift = 1u << (int)Xkb.xkb_keymap_mod_get_index(keymap, "Shift");
                uint altGr = 1u << (int)Xkb.xkb_keymap_mod_get_index(keymap, "Mod5");
                var map = new KeyMap();
                uint max = Math.Min(Xkb.xkb_keymap_max_keycode(keymap), 255 + 8);
                var masks = new uint[4];
                for (uint key = Math.Max(Xkb.xkb_keymap_min_keycode(keymap), 9); key <= max; key++)
                {
                    uint levels = Xkb.xkb_keymap_num_levels_for_key(keymap, key, 0);
                    for (uint level = 0; level < levels; level++)
                    {
                        if (Xkb.xkb_keymap_key_get_syms_by_level(keymap, key, 0, level, out IntPtr syms) != 1)
                            continue;
                        uint cp = Xkb.xkb_keysym_to_utf32((uint)Marshal.ReadInt32(syms));
                        if (cp < 0x20 || cp > 0xFFFF)
                            continue;
                        int n = (int)Xkb.xkb_keymap_key_get_mods_for_level(keymap, key, 0, level, masks, 4);
                        for (int i = 0; i < n; i++)
                        {
                            if ((masks[i] & ~(shift | altGr)) != 0)
                                continue;
                            var stroke = new Stroke((ushort)(key - 8), (masks[i] & shift) != 0, (masks[i] & altGr) != 0);
                            char c = (char)cp;
                            if (!map._strokes.TryGetValue(c, out var old) || Weight(stroke) < Weight(old))
                                map._strokes[c] = stroke;
                        }
                    }
                }
                return map;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                Logger.WriteLine("TextTyper: libxkbcommon not usable: " + ex.Message);
                return null;
            }
            finally
            {
                if (keymap != IntPtr.Zero)
                    Xkb.xkb_keymap_unref(keymap);
                if (ctx != IntPtr.Zero)
                    Xkb.xkb_context_unref(ctx);
                Marshal.FreeCoTaskMem(pLayout);
                Marshal.FreeCoTaskMem(pVariant);
            }
        }

        // When two keys make the same character, the one with fewer modifiers wins.
        private static int Weight(Stroke s) => (s.Shift ? 1 : 0) + (s.AltGr ? 2 : 0);
    }

    private static class Xkb
    {
        private const string Lib = "libxkbcommon.so.0";

        [StructLayout(LayoutKind.Sequential)]
        internal struct RuleNames
        {
            public IntPtr Rules, Model, Layout, Variant, Options;
        }

        [DllImport(Lib)] internal static extern IntPtr xkb_context_new(int flags);
        [DllImport(Lib)] internal static extern void xkb_context_unref(IntPtr ctx);
        [DllImport(Lib)] internal static extern IntPtr xkb_keymap_new_from_names(IntPtr ctx, ref RuleNames names, int flags);
        [DllImport(Lib)] internal static extern void xkb_keymap_unref(IntPtr keymap);
        [DllImport(Lib)] internal static extern uint xkb_keymap_min_keycode(IntPtr keymap);
        [DllImport(Lib)] internal static extern uint xkb_keymap_max_keycode(IntPtr keymap);
        [DllImport(Lib)] internal static extern uint xkb_keymap_num_levels_for_key(IntPtr keymap, uint key, uint layout);
        [DllImport(Lib)] internal static extern int xkb_keymap_key_get_syms_by_level(IntPtr keymap, uint key, uint layout, uint level, out IntPtr syms);
        [DllImport(Lib)] internal static extern nuint xkb_keymap_key_get_mods_for_level(IntPtr keymap, uint key, uint layout, uint level, [Out] uint[] masks, nuint size);
        [DllImport(Lib)] internal static extern uint xkb_keymap_mod_get_index(IntPtr keymap, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(Lib)] internal static extern uint xkb_keysym_to_utf32(uint keysym);
    }
}
