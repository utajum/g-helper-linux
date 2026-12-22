// ASUS external keyboards: the packets the port sends, the layouts of every
// model, and how the key grid joins split keys.

using System.Reflection;
using Avalonia.Media;
using GHelper.Linux.Helpers;
using GHelper.Linux.Peripherals.Keyboard;
using GHelper.Linux.Peripherals.Keyboard.Models;
using GHelper.Linux.UI;
using GHelper.Linux.UI.Controls;
using GHelper.Linux.USB;
using DColor = System.Drawing.Color;

namespace GHelper.Linux.Tests;

public static class KeyboardTests
{
    // Records a packet and answers with its first 3 bytes, as the keyboard acks.
    private static byte[] Echo(List<byte[]> sent, byte[] packet, int size)
    {
        sent.Add(packet.ToArray());
        var response = new byte[size];
        Array.Copy(packet, response, Math.Min(packet.Length, 3));
        return response;
    }

    private sealed class RecordingKeyboard : StrixScopeII
    {
        public readonly List<byte[]> Sent = new();
        protected override byte[]? WriteForResponse(byte[] packet) => Echo(Sent, packet, USBPacketSize());
    }

    /// <summary>A Claymore II: 4 media keys.</summary>
    private sealed class RecordingClaymore : ClaymoreII
    {
        public readonly List<byte[]> Sent = new();
        protected override byte[]? WriteForResponse(byte[] packet) => Echo(Sent, packet, USBPacketSize());
    }

    /// <summary>An Azoth that reports OLED animation 3.</summary>
    private sealed class RecordingAzoth : Azoth
    {
        public readonly List<byte[]> Sent = new();

        protected override byte[]? WriteForResponse(byte[] packet)
        {
            var response = Echo(Sent, packet, USBPacketSize());
            if (packet[1] == 0x21)
                response[5] = 3;
            return response;
        }
    }

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- ASUS keyboards ---");

        Harness.Scenario("Keyboard_StaticLightingPacket", _ =>
        {
            var kb = new RecordingKeyboard();
            kb.ApplyLighting(KeyboardLightingMode.Static, DColor.FromArgb(255, 0, 0), DColor.Black, AuraSpeed.Normal, 80);
            Expect(kb.Sent.Single(), 0x00, 0x51, 0x2C, 0x00, 0x00, 30, 80, 0x00, 0x00, 0x02, 255, 0, 0, 0, 0, 0, 0, 0, 0);
        });

        Harness.Scenario("Keyboard_SecondColorTurnsOnDualColor", _ =>
        {
            var kb = new RecordingKeyboard();
            kb.ApplyLighting(KeyboardLightingMode.Breathing, DColor.FromArgb(255, 0, 0), DColor.FromArgb(0, 0, 255), AuraSpeed.Fast, 100);
            var packet = kb.Sent.Single();
            Harness.AssertEqual((byte)16, packet[7], "dual color mode");
            Harness.AssertEqual((byte)10, packet[5], "fast speed");
            Harness.AssertEqual((byte)255, packet[15], "second color blue");
        });

        // The Scope II sends wave as a short chunk sequence tagged 2, 1, 0.
        Harness.Scenario("Keyboard_WaveIsChunked", _ =>
        {
            var kb = new RecordingKeyboard();
            kb.ApplyLighting(KeyboardLightingMode.Wave, DColor.Black, DColor.Black, AuraSpeed.Slow, 50);
            Harness.AssertEqual(3, kb.Sent.Count, "chunks");
            Harness.Assert(kb.Sent.Select(p => p[4]).SequenceEqual(new byte[] { 2, 1, 0 }), "tags count down");
            Harness.AssertEqual((byte)255, kb.Sent[0][5], "slow speed in the first chunk");
        });

        Harness.Scenario("Keyboard_KeyBindingPacket", _ =>
        {
            var kb = new RecordingKeyboard();
            ushort a = AuraKeyboardLayouts.Keys["A"], b = AuraKeyboardLayouts.Keys["B"];
            Harness.Assert(kb.SetKeyBinding(a, b), "binding sent");
            Expect(kb.Sent.Single(), 0x00, 0x51, 0x20, (byte)a, 0x00, (byte)b, 0x00);
            Harness.AssertEqual(b, kb.GetKeyBinding(a), "binding kept in config");

            kb.SetKeyBinding(a, a);
            Harness.AssertEqual((ushort)0, kb.GetKeyBinding(a), "a key bound to itself has no binding");
        });

        // A shortcut is a macro: press each key, release them in reverse, then the FF end record.
        Harness.Scenario("Keyboard_ShortcutIsAMacro", _ =>
        {
            var kb = new RecordingKeyboard();
            var copy = KeyboardShortcuts.All[0];
            ushort source = AuraKeyboardLayouts.Keys["F1"];
            Harness.Assert(kb.SetKeyCombo(source, copy.Code, copy.Keys), "shortcut sent");

            byte ctrl = (byte)copy.Keys[0], c = (byte)copy.Keys[1];
            Expect(kb.Sent[0], 0x00, 0x51, 0x18, 0x02, 0x00, (byte)source);
            Expect(kb.Sent[1], 0x00, 0x53, (byte)source, 4, 0, ctrl, 2, 0, 0, c, 2, 0, 0, c, 1, 0, 0, ctrl, 1, 0, 0);
            Expect(kb.Sent[2], 0x00, 0x53, (byte)source, 1, 1, 0xFF, 0, 0, 0);
            Harness.AssertEqual(copy.Code, kb.GetKeyBinding(source), "shortcut kept in config");
        });

        // Per-key colors go 14 LEDs to a packet: id, R, G, B from byte 5.
        Harness.Scenario("Keyboard_PerKeyColorsUseTheLedMap", _ =>
        {
            var kb = new RecordingKeyboard();
            var colors = Enumerable.Range(0, kb.LedCount()).Select(i => DColor.FromArgb(i % 256, 0, 0)).ToArray();
            kb.SetLedColors(colors);

            var map = AuraKeyboardLayouts.Data["StrixScopeII"].LedIds;
            Harness.AssertEqual((kb.LedCount() + 13) / 14, kb.Sent.Count, "packets");
            Expect(kb.Sent[0].Take(9).ToArray(), 0x00, 0xC0, 0x81, 14, 0x00, map[0], 0, 0, 0);
            Harness.AssertEqual(map[15], kb.Sent[1][5 + 4], "second packet starts at LED 14");
        });

        Harness.Scenario("Keyboard_ProfileAndSavePackets", _ =>
        {
            var kb = new RecordingKeyboard();
            kb.SetProfile(2);
            kb.SaveLighting();
            Expect(kb.Sent[0], 0x00, 0x51, 0x00, 0x00, 0x00, 2);
            Expect(kb.Sent[1], 0x00, 0x50, 0x55);
            Harness.AssertEqual(2, kb.Profile, "profile");
        });

        // Key colors are stored as a hex list; missing or bad entries take the fill color.
        Harness.Scenario("AppConfig_ColorListRoundTrip", _ =>
        {
            AppConfig.Set("test_colors", new[] { DColor.FromArgb(255, 0, 0), DColor.FromArgb(0, 0, 255) });
            var colors = AppConfig.GetColors("test_colors", 3, DColor.FromArgb(0, 255, 0));
            Harness.Assert(colors.Select(c => c.ToArgb()).SequenceEqual(new[] { unchecked((int)0xFFFF0000), unchecked((int)0xFF0000FF), unchecked((int)0xFF00FF00) }),
                "stored colors, then the fill");

            AppConfig.Set("test_colors", "zz,ff00ff00");
            colors = AppConfig.GetColors("test_colors", 2, DColor.Black);
            Harness.AssertEqual(DColor.Black.ToArgb(), colors[0].ToArgb(), "bad entry takes the fill");
            Harness.AssertEqual(unchecked((int)0xFF00FF00), colors[1].ToArgb(), "good entry kept");
        });

        // Each profile keeps its own lighting.
        Harness.Scenario("Keyboard_StoredLightingPerProfile", _ =>
        {
            var kb = new RecordingKeyboard();
            var set = new KeyboardLighting(KeyboardLightingMode.Breathing, DColor.FromArgb(255, 0, 0), DColor.FromArgb(0, 0, 255),
                DColor.FromArgb(0, 255, 0), AuraSpeed.Fast, 40);
            kb.StoredLighting = set;
            Harness.Assert(kb.StoredLighting == set, "profile 1 keeps the lighting");

            kb.SetProfile(1);
            Harness.Assert(!kb.HasStoredLighting, "profile 2 has none yet");
            Harness.AssertEqual(100, kb.StoredLighting.Brightness, "default brightness");

            kb.SetProfile(0);
            Harness.Assert(kb.StoredLighting == set, "profile 1 again");
            kb.Sent.Clear();
            kb.ApplyStoredLighting();
            Harness.AssertEqual((byte)1, kb.Sent.Single()[3], "breathing sent");
        });

        Harness.Scenario("Keyboard_EveryLayoutHasOneLedPerKey", _ =>
        {
            var wrong = AuraKeyboardLayouts.Data
                .Where(d => d.Value.LedIds.Length != d.Value.Rows.Sum(r => r.Length))
                .Select(d => $"{d.Key} ({d.Value.LedIds.Length} LEDs, {d.Value.Rows.Sum(r => r.Length)} keys)")
                .ToList();
            Harness.Assert(wrong.Count == 0, "layouts: " + string.Join(", ", wrong));
        });

        Harness.Scenario("Keyboard_EveryModelHasItsLayout", _ =>
        {
            var layoutName = typeof(AsusKeyboard).GetMethod("LayoutName", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var missing = new List<string>();
            foreach (var type in typeof(AsusKeyboard).Assembly.GetTypes()
                         .Where(t => t.IsSubclassOf(typeof(AsusKeyboard)) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) is not null
                                     && t.Namespace == typeof(Azoth).Namespace))
            {
                var kb = (AsusKeyboard)Activator.CreateInstance(type)!;
                if (kb.HasPerKeyRGB() && layoutName.Invoke(kb, null) is string name && !AuraKeyboardLayouts.Data.ContainsKey(name))
                    missing.Add($"{type.Name}: {name}");
            }
            Harness.Assert(missing.Count == 0, "no layout: " + string.Join(", ", missing));
        });

        Harness.Scenario("Keyboard_AzothXOnOmniReceiver", _ =>
        {
            Harness.AssertEqual("ROG Azoth X (OMNI)", KeyboardList.FromOmniPid(0x1C25)?.GetDisplayName(), "pair list id 0x1C25");
        });

        // The Azoth has a right shift over 2 LEDs and a space over 4.
        Harness.Scenario("KeyGrid_JoinsSplitKeys", _ =>
        {
            var rows = AuraKeyboardLayouts.Data["Azoth"].Rows;
            var grid = new KeyGrid();
            grid.Build(rows, -1);

            var shift = grid.Keys.Single(k => k.Name == "Right Shift");
            var space = grid.Keys.Single(k => k.Name == "Space");
            Harness.AssertEqual(rows.Sum(r => r.Count(d => d.Name == "Right Shift")), shift.LedCount, "right shift LEDs");
            Harness.AssertEqual(rows.Sum(r => r.Count(d => d.Name == "Space")), space.LedCount, "space LEDs");
            Harness.AssertEqual(rows.Sum(r => r.Length), grid.Keys.Sum(k => k.LedCount), "every LED once");
        });

        Harness.Scenario("Keyboard_ResetClearsMediaKeys", _ =>
        {
            var kb = new RecordingClaymore();
            ushort m1 = AuraKeyboardLayouts.MediaKeys["M1"], a = AuraKeyboardLayouts.Keys["A"];
            kb.SetKeyBinding(m1, a);
            kb.Sent.Clear();

            kb.ResetAllBindings();

            Harness.AssertEqual((ushort)0, kb.GetKeyBinding(m1), "M1 binding cleared");
            Expect(kb.Sent[0], 0x00, 0x51, 0x20, (byte)m1, 0x00, (byte)m1, 0x00);
        });

        // OLED show value: 0 off, 1..6 an animation, 7 the clock.
        Harness.Scenario("Azoth_OledShowRoundTrip", _ =>
        {
            var kb = new RecordingAzoth();
            int clock = kb.OledAnimationCount() + 1;

            kb.SetOledShow(0);
            Harness.AssertEqual(0, kb.ReadOledShow(), "off");
            Harness.Assert(kb.Sent.Any(p => p[1] == 0x69 && p[5] == 0), "screen off sent");

            kb.SetOledShow(2);
            Harness.Assert(kb.Sent.Any(p => p[1] == 0x69 && p[5] == 1), "screen on sent");
            Harness.Assert(kb.Sent.Any(p => p[1] == 0x61 && p[5] == 1), "animation 2 sent");
            Harness.AssertEqual(4, kb.ReadOledShow(), "the keyboard reports animation 4");

            kb.SetOledShow(clock);
            Harness.AssertEqual(clock, kb.ReadOledShow(), "clock");
            Harness.Assert(kb.Sent.Any(p => p[1] == 0x63), "time sent");

            kb.SetOledShow(0);
        });

        Harness.Scenario("KeyboardPreview_WaveRunsAcrossTheKeys", _ =>
        {
            var grid = new KeyGrid();
            grid.Build(AuraKeyboardLayouts.Data["StrixScopeII"].Rows, -1);
            int leds = grid.Keys.Sum(k => k.LedCount);
            var preview = new KeyboardPreview();
            preview.Reset(leds);

            var first = preview.Step(KeyboardLightingMode.Wave, AuraSpeed.Normal, Colors.Red, Colors.Black, Colors.Black, grid);
            var next = preview.Step(KeyboardLightingMode.Wave, AuraSpeed.Normal, Colors.Red, Colors.Black, Colors.Black, grid);

            var esc = grid.Keys.First();
            var space = grid.Keys.Single(k => k.Name == "Space");
            Harness.AssertEqual(leds, first.Length, "one color per LED");
            Harness.Assert(first[esc.FirstLed] != first[space.FirstLed], "Esc and Space differ");
            Harness.Assert(first[esc.FirstLed] != next[esc.FirstLed], "the wave moves");
        });

        Harness.Scenario("KeyboardPreview_SparksLightOnTheBackground", _ =>
        {
            var grid = new KeyGrid();
            grid.Build(AuraKeyboardLayouts.Data["StrixScopeII"].Rows, -1);
            int leds = grid.Keys.Sum(k => k.LedCount);
            var preview = new KeyboardPreview();
            preview.Reset(leds);

            Color[] colors = [];
            for (int i = 0; i < 20; i++)
                colors = preview.Step(KeyboardLightingMode.StarryNight, AuraSpeed.Normal, Colors.Red, Colors.Black, Colors.Blue, grid);

            Harness.Assert(colors.Count(c => c == Colors.Blue) > leds / 2, "most keys show the background");
            Harness.Assert(colors.Any(c => c.R > 0), "some keys glow red");
        });

        Harness.Scenario("KeyGrid_PaintsEveryLedOfAJoinedKey", _ =>
        {
            var grid = new KeyGrid();
            grid.Build(AuraKeyboardLayouts.Data["Azoth"].Rows, -1);
            int leds = grid.Keys.Sum(k => k.LedCount);
            grid.Colors = Enumerable.Repeat(Colors.Black, leds).ToArray();
            grid.PaintColor = Colors.Lime;
            grid.Paintable = true;
            int painted = 0;
            grid.Painted += () => painted++;

            grid.Fill();

            Harness.AssertEqual(1, painted, "one paint event");
            Harness.Assert(grid.Colors.All(c => c == Colors.Lime), "every LED painted");
        });
    }

    private static void Expect(byte[] actual, params byte[] expected) =>
        Harness.Assert(actual.SequenceEqual(expected),
            $"sent {BitConverter.ToString(actual)}, expected {BitConverter.ToString(expected)}");
}
