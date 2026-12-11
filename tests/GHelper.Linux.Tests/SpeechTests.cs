// Speech to text: the session rules (hold, tap, test, typing after release), the
// worker lines, the active layout of each desktop, and the key for each character.

using GHelper.Linux.Speech;

namespace GHelper.Linux.Tests;

public static class SpeechTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Speech to text ---");

        Harness.Scenario("Speech_SplitLayout", _ =>
        {
            Harness.AssertEqual(("de", "nodeadkeys"), TextTyper.SplitLayout("de+nodeadkeys"), "GNOME form");
            Harness.AssertEqual(("de", "nodeadkeys"), TextTyper.SplitLayout("de(nodeadkeys)"), "XKB form");
            Harness.AssertEqual(("us", ""), TextTyper.SplitLayout("us"), "no variant");
            Harness.AssertEqual(("us", ""), TextTyper.SplitLayout("not a layout"), "unknown");
        });

        const string usDe = "a(sss) 2 \"us\" \"\" \"English (US)\" \"de\" \"nodeadkeys\" \"German\"\n";
        const string usMk = "a(sss) 2 \"us\" \"\" \"English (US)\" \"mk\" \"\" \"Macedonian\"\n";

        Harness.Scenario("Speech_KeyboardLayout_KdeFirst", _ =>
        {
            Harness.AssertEqual("us", Desktop([], ("getLayout", "u 0\n"), ("getLayoutsList", usDe)).Active(), "first layout");
            Harness.AssertEqual("de+nodeadkeys", Desktop([], ("getLayout", "u 1\n"), ("getLayoutsList", usDe),
                ("mru-sources", "[('xkb', 'fr')]")).Active(), "KDE wins over GNOME");
            Harness.AssertEqual("fr", Desktop([], ("getLayout", "u 2\n"), ("getLayoutsList", usDe),
                ("status", "   X11 Layout: fr\n")).Active(), "index past the list: the next source");
        });

        Harness.Scenario("Speech_KeyboardLayout_GnomeThenSystem", _ =>
        {
            Harness.AssertEqual("de+nodeadkeys", Desktop([], ("mru-sources", "[('xkb', 'de+nodeadkeys'), ('xkb', 'us')]")).Active(),
                "GNOME, last used source");
            Harness.AssertEqual("fr", Desktop([], ("mru-sources", "@a(ss) []"), ("sources", "[('xkb', 'fr')]")).Active(),
                "GNOME without a last used source");
            Harness.AssertEqual("de+nodeadkeys", Desktop([], ("status", "   X11 Layout: de,us\n  X11 Variant: nodeadkeys,\n")).Active(),
                "system default");
            Harness.AssertEqual("fr", Desktop([], ("status", "   X11 Layout: fr\n")).Active(), "system default without variant");
            Harness.AssertEqual("us", Desktop([]).Active(), "no source answers");
        });

        // A Macedonian user dictates English: the us layout is active while the text is typed.
        Harness.Scenario("Speech_KeyboardLayout_LatinWhileTyping", _ =>
        {
            static bool HasLatin(string l) => l != "mk" && l != "ru";
            string Typed(params (string Call, string Reply)[] replies)
            {
                var calls = new List<string>();
                Desktop(calls, replies).WithLatinLayout(HasLatin, () => calls.Add("type"));
                return string.Join(", ", calls.Where(c => !c.Contains("getLayout"))
                    .Select(c => c.Contains("setLayout") ? "set " + c.Split(' ')[^1] : c));
            }
            Harness.AssertEqual("set 0, type, set 1", Typed(("getLayout", "u 1\n"), ("getLayoutsList", usMk)), "mk active: us while typing");
            Harness.AssertEqual("type", Typed(("getLayout", "u 0\n"), ("getLayoutsList", usMk)), "us active: no change");
            Harness.AssertEqual("type", Typed(("getLayout", "u 1\n"),
                ("getLayoutsList", "a(sss) 2 \"ru\" \"\" \"Russian\" \"mk\" \"\" \"Macedonian\"\n")), "no Latin layout: no change");
            Harness.AssertEqual("type", Typed(("getLayout", "u 2\n"), ("getLayoutsList", usMk)), "index past the list");
            Harness.AssertEqual("type", Typed(), "not KDE");
        });

        Harness.Scenario("Speech_PlainMarks", _ =>
        {
            Harness.AssertEqual("It's \"done\" - ok...", TextTyper.Plain("It\u2019s \u201Cdone\u201D \u2014 ok\u2026"), "plain text");
            Harness.AssertEqual("cafe naive 5C", TextTyper.Plain("caf\u00E9 na\u00EFve 5\u00B0C"), "accents and symbols become ASCII");
        });

        Harness.Scenario("Speech_Session_HoldStopsOnRelease", _ =>
        {
            long now = 0;
            var s = new DictationSession(() => now, tapTicks: 50);
            Harness.AssertEqual(DictationSession.Change.Start, s.KeyDown(false), "press starts");
            now = 400;
            Harness.AssertEqual(DictationSession.Change.Stop, s.KeyUp(), "release after a hold stops");
            Harness.Assert(!s.Active, "stopped");
        });

        Harness.Scenario("Speech_Session_TapKeyToggles", _ =>
        {
            long now = 0;
            var s = new DictationSession(() => now, tapTicks: 50);
            s.KeyDown(false);
            now = 1;
            Harness.AssertEqual(DictationSession.Change.None, s.KeyUp(), "a release at once keeps it running");
            Harness.Assert(s.Active, "still running");
            now = 5000;
            Harness.AssertEqual(DictationSession.Change.Stop, s.KeyDown(false), "the next press stops");
        });

        Harness.Scenario("Speech_Session_PhraseRouting", _ =>
        {
            var s = new DictationSession(() => 0, tapTicks: 50);
            s.KeyDown(false);
            Harness.AssertEqual("Hello there. ", s.Phrase("Hello there.", appWindowActive: false), "typed with a space");
            Harness.AssertEqual(null, s.Phrase("Hello.", appWindowActive: true), "a G-Helper window has the focus");
            s.End();
            Harness.AssertEqual("", s.Done(), "the worker ends the first session");

            s.BeginTest();
            Harness.AssertEqual(DictationSession.Change.None, s.KeyUp(), "a key release does not end a test");
            Harness.AssertEqual(null, s.Phrase("Test.", appWindowActive: false), "a test types nothing");
            Harness.AssertEqual(DictationSession.Change.Stop, s.EndTest(), "the button release ends the test");
            Harness.AssertEqual("", s.Done(), "nothing waits");
        });

        Harness.Scenario("Speech_Session_ModifierKeyTypesAfterRelease", _ =>
        {
            long now = 0;
            var s = new DictationSession(() => now, tapTicks: 50);
            s.KeyDown(deferTyping: true);
            Harness.AssertEqual(null, s.Phrase("One.", false), "waits while the modifier is held");
            now = 500;
            s.KeyUp();
            Harness.AssertEqual(null, s.Phrase("Two.", false), "the last phrase after release also waits");
            Harness.AssertEqual("One. Two. ", s.Done(), "typed when the session is done");
        });

        // A press soon after a release: the worker still ends the first session.
        Harness.Scenario("Speech_Session_NextPressBeforeDone_KeepsWaitingText", _ =>
        {
            long now = 0;
            var s = new DictationSession(() => now, tapTicks: 50);
            s.KeyDown(deferTyping: true);
            s.Phrase("One.", false);
            now = 500;
            s.KeyUp();
            Harness.AssertEqual(DictationSession.Change.Start, s.KeyDown(deferTyping: true), "the next press starts");
            Harness.AssertEqual("One. ", s.Done(), "the first session's text is typed");
        });

        Harness.Scenario("Speech_Session_LastPhraseKeepsItsSessionRules", _ =>
        {
            long now = 0;
            var s = new DictationSession(() => now, tapTicks: 50);
            s.KeyDown(false);
            now = 500;
            s.KeyUp();
            s.BeginTest();
            Harness.AssertEqual("Last. ", s.Phrase("Last.", false), "the hotkey session's last phrase is typed");
            Harness.AssertEqual("", s.Done(), "the hotkey session ends");
            Harness.AssertEqual(null, s.Phrase("Test.", false), "the test types nothing");
            Harness.AssertEqual(DictationSession.Change.Stop, s.EndTest(), "the button release ends the test");
        });

        Harness.Scenario("Speech_Session_ResetDropsOpenSessions", _ =>
        {
            var s = new DictationSession(() => 0, tapTicks: 50);
            s.KeyDown(deferTyping: true);
            s.Phrase("Lost.", false);
            s.Reset();
            Harness.Assert(!s.Active, "stopped");
            Harness.AssertEqual("", s.Done(), "no session waits");
        });

        // A start from a terminal runs in the terminal's unit; the portal then names the terminal.
        Harness.Scenario("Speech_AppScope_UnitOf", _ =>
        {
            Harness.AssertEqual("app-ghelper@asr1796584906.service", AppScope.UnitOf(
                "0::/user.slice/user-1000.slice/user@1000.service/app.slice/app-app\\x2dghelper.slice/app-ghelper@asr1796584906.service\n"),
                "service in nested slices");
            Harness.AssertEqual("app-ghostty-surface-transient-3759576.scope", AppScope.UnitOf(
                "0::/user.slice/user-1000.slice/user@1000.service/app.slice/app-ghostty-surface-transient-3759576.scope/surfaces/x\n"),
                "cgroups below the unit");
            Harness.AssertEqual(null, AppScope.UnitOf("0::/user.slice/user-1000.slice/session-2.scope\n"), "no user manager");
            Harness.AssertEqual(null, AppScope.UnitOf("12:pids:/\n"), "no unified hierarchy");
        });

        Harness.Scenario("Speech_AppScope_AppIdOf", _ =>
        {
            Harness.AssertEqual("ghelper", AppScope.AppIdOf("app-ghelper@asr1796584906.service"), "systemd-run service");
            Harness.AssertEqual("ghelper", AppScope.AppIdOf("app-ghelper-4242.scope"), "own scope");
            Harness.AssertEqual("ghelper", AppScope.AppIdOf("app-gnome-ghelper-4242.scope"), "GNOME launcher");
            Harness.AssertEqual("ghelper", AppScope.AppIdOf("app-ghelper@autostart.service"), "KDE autostart");
            Harness.AssertEqual("surface-transient", AppScope.AppIdOf("app-ghostty-surface-transient-3759576.scope"), "terminal");
            Harness.AssertEqual("org.gnome.Evolution-alarm-notify",
                AppScope.AppIdOf("app-gnome-org.gnome.Evolution\\x2dalarm\\x2dnotify-2437.scope"), "escaped name");
            Harness.AssertEqual(null, AppScope.AppIdOf("session-2.scope"), "not an app unit");
        });

        // KDE ends a held shortcut when another key is typed and sends no real release.
        Harness.Scenario("Speech_Session_ShortcutReleaseAfterTypingIsIgnored", _ =>
        {
            long now = 0;
            var s = new DictationSession(() => now, tapTicks: 50);
            s.KeyDown(false);
            now = 500;
            s.Phrase("Hello.", appWindowActive: false);
            Harness.AssertEqual(DictationSession.Change.None, s.ShortcutKeyUp(), "release after typing is ignored");
            Harness.Assert(s.Active, "still listening");
            Harness.AssertEqual(DictationSession.Change.Stop, s.KeyDown(false), "the next press stops");

            s.KeyDown(false);
            now = 1000;
            Harness.AssertEqual(DictationSession.Change.Stop, s.ShortcutKeyUp(), "release before any typing stops");
        });

        Harness.Scenario("Speech_ShortcutTrigger_KeyCode", _ =>
        {
            Harness.AssertEqual((ushort?)65, ShortcutTrigger.KeyCode("F7"), "F7");
            Harness.AssertEqual((ushort?)88, ShortcutTrigger.KeyCode("F12"), "F12");
            Harness.AssertEqual((ushort?)183, ShortcutTrigger.KeyCode("F13"), "F13");
            Harness.AssertEqual((ushort?)194, ShortcutTrigger.KeyCode("F24"), "F24");
            Harness.AssertEqual((ushort?)119, ShortcutTrigger.KeyCode("Pause"), "Pause");
            Harness.AssertEqual(null, ShortcutTrigger.KeyCode("X"), "letters are not mapped");
            Harness.AssertEqual(null, ShortcutTrigger.KeyCode("F25"), "no F25");
            Harness.AssertEqual(null, ShortcutTrigger.KeyCode("Meta+F12"), "a key with a modifier is not watched");
            Harness.AssertEqual(null, ShortcutTrigger.KeyCode(null), "no shortcut");
        });

        // A modifier in the shortcut makes the text wait for the release.
        Harness.Scenario("Speech_ShortcutTrigger_HasModifier", _ =>
        {
            Harness.Assert(ShortcutTrigger.HasModifier("Meta+F12"), "Meta");
            Harness.Assert(ShortcutTrigger.HasModifier("Ctrl+Alt+D"), "Ctrl and Alt");
            Harness.Assert(ShortcutTrigger.HasModifier("Shift+F7"), "Shift");
            Harness.Assert(!ShortcutTrigger.HasModifier("F7"), "plain key");
            Harness.Assert(!ShortcutTrigger.HasModifier(null), "no shortcut");
        });

        // /proc/bus/input/devices of the LOQ: a keyboard with F7 (65) and a power button without it.
        Harness.Scenario("Speech_KeyState_DevicesWithKey", _ =>
        {
            const string proc =
                "I: Bus=0011 Vendor=0001 Product=0001 Version=ab83\n" +
                "N: Name=\"AT Translated Set 2 keyboard\"\n" +
                "H: Handlers=sysrq kbd event1 leds \n" +
                "B: KEY=402000007 ff803078f800d001 feffffdfffcfffff fffffffffffffffe\n\n" +
                "I: Bus=0019 Vendor=0000 Product=0001 Version=0000\n" +
                "N: Name=\"Power Button\"\n" +
                "H: Handlers=kbd event0 \n" +
                "B: KEY=10000000000000 0\n";
            Harness.AssertEqual("event1", string.Join(",", Input.KeyState.DevicesWithKey(proc, 65)), "only the keyboard has F7");
            Harness.Assert(Input.KeyState.DevicesWithKey(proc, 116).Contains("event0"), "KEY_POWER is on the power button");
        });

        Harness.Scenario("Speech_Protocol_RoundTrip", sandbox =>
        {
            string line = AsrProtocol.Encode(AsrProtocol.Kind.Final, "Two\nlines.");
            Harness.AssertEqual("final Two lines.", line, "one line");
            Harness.Assert(AsrProtocol.TryDecode(line, out var kind, out var text), "decodes");
            Harness.AssertEqual(AsrProtocol.Kind.Final, kind, "kind");
            Harness.AssertEqual("Two lines.", text, "text");
            Harness.Assert(AsrProtocol.TryDecode(AsrProtocol.Encode(AsrProtocol.Kind.Done), out kind, out text)
                && kind == AsrProtocol.Kind.Done && text == "", "kind without text");
            Harness.Assert(!AsrProtocol.TryDecode("ALSA lib pcm.c: noise", out _, out _), "other output is not a message");
        });

        // libxkbcommon and xkeyboard-config ship with every desktop; a bare build host may lack them.
        Harness.Scenario("Speech_KeyMap_UsAndGerman", _ =>
        {
            var us = TextTyper.KeyMap.Build("us", "");
            var de = TextTyper.KeyMap.Build("de", "");
            if (us == null || de == null)
            {
                Console.WriteLine("        (libxkbcommon or its layouts missing: skipped)");
                return;
            }
            Harness.Assert(us.TryGet('a', out var a) && a == new TextTyper.Stroke(30, false, false), "us 'a' is KEY_A");
            Harness.Assert(us.TryGet('A', out var capA) && capA == new TextTyper.Stroke(30, true, false), "us 'A' is Shift+KEY_A");
            Harness.Assert(us.TryGet('?', out var q) && q == new TextTyper.Stroke(53, true, false), "us '?' is Shift+KEY_SLASH");
            Harness.Assert(us.TryGet(' ', out var space) && space.Code == 57, "space is KEY_SPACE");
            Harness.Assert(us.TryGet('1', out var one) && one == new TextTyper.Stroke(2, false, false), "us '1' is KEY_1, not the keypad");
            Harness.Assert(de.TryGet('z', out var z) && z.Code == 21, "de 'z' is the KEY_Y position");
            Harness.Assert(de.TryGet('@', out var at) && at == new TextTyper.Stroke(16, false, true), "de '@' is AltGr+KEY_Q");
        });
    }

    // Desktop tools that answer from a list: a reply answers the call whose arguments end
    // with its key. Each call is added to calls.
    static KeyboardLayout Desktop(List<string> calls, params (string Call, string Reply)[] replies) =>
        new((command, args) =>
        {
            string line = command + " " + string.Join(" ", args);
            calls.Add(line);
            return replies.FirstOrDefault(r => line.EndsWith(" " + r.Call, StringComparison.Ordinal)).Reply;
        });
}
