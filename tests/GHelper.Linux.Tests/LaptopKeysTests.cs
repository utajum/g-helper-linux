// Laptop keyboard per-key colors: the layout of each model, the zones of
// 4-zone keyboards, the lamp map of LampArray keyboards, and painting by target.

using System.Reflection;
using Avalonia.Media;
using GHelper.Linux.Helpers;
using GHelper.Linux.Peripherals.Keyboard;
using GHelper.Linux.UI.Controls;

namespace GHelper.Linux.Tests;

public static class LaptopKeysTests
{
    private static readonly FieldInfo Model = typeof(AppConfig).GetField("_model", BindingFlags.NonPublic | BindingFlags.Static)!;

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Laptop keyboard keys ---");

        Harness.Scenario("LaptopKeys_ModelPicksItsLayout", _ =>
        {
            try
            {
                foreach (var (name, layout) in new[]
                {
                    ("ROG Strix G16 G614JV_G614JV", "Strix16"), ("ROG Strix SCAR 18 G834JY_G834JY", "Strix18"),
                    ("ROG Strix G15 G513QY_G513QY", "Strix15"), ("ROG Strix SCAR 15 G533QS_G533QS", "Scar15Q"),
                    ("ROG Strix SCAR 15 G533ZW_G533ZW", "Scar15"), ("ROG Strix G731GV_G731GV", "Strix2019"),
                })
                {
                    Model.SetValue(null, name);
                    Harness.Assert(ReferenceEquals(AuraKeyboardLayouts.Laptop(), AuraKeyboardLayouts.Data[layout]), name + " -> " + layout);
                }
            }
            finally
            {
                Model.SetValue(null, null);
            }
        });

        // Regional legends follow the desktop keyboard layout.
        Harness.Scenario("LaptopKeys_LegendsFollowTheDesktopLayout", _ =>
        {
            Harness.AssertEqual(3, AuraKeyboardLayouts.DesktopLayout("de+nodeadkeys"), "German");
            Harness.AssertEqual(4, AuraKeyboardLayouts.DesktopLayout("gb"), "British");
            Harness.AssertEqual(11, AuraKeyboardLayouts.DesktopLayout("se"), "Swedish");
            Harness.AssertEqual(-1, AuraKeyboardLayouts.DesktopLayout("us"), "US");
            Harness.AssertEqual("Z", AuraKeyboardLayouts.Legend("Y", AuraKeyboardLayouts.DesktopLayout("de")), "German Y key shows Z");
        });

        Harness.Scenario("LaptopKeys_LayoutSetByHandWins", _ =>
        {
            Harness.Assert(ReferenceEquals(AuraKeyboardLayouts.Laptop("Zephyrus"), AuraKeyboardLayouts.Data["Zephyrus"]), "Zephyrus by name");
        });

        // Scar 18 2026 sends the painted lightbar in its own packet; Scar 18 2024 does not.
        Harness.Scenario("LaptopKeys_KeysLightbarPacketModels", _ =>
        {
            try
            {
                Model.SetValue(null, "ROG Strix SCAR 18 G835LXG_G835LXG");
                Harness.Assert(AppConfig.IsKeysLightbarPacket(), "G835");
                Model.SetValue(null, "ROG Strix SCAR 18 G834JYR_G834JYR");
                Harness.Assert(!AppConfig.IsKeysLightbarPacket(), "G834");
            }
            finally
            {
                Model.SetValue(null, null);
            }
        });

        // 2021 Zephyrus G15 keyboards take any color, not only white.
        Harness.Scenario("LaptopKeys_ZephyrusG15KeepsColors", _ =>
        {
            try
            {
                foreach (var code in new[] { "GA503QC", "GA503QE", "GA503QM", "GA503QR", "GA503QS" })
                {
                    Model.SetValue(null, $"ROG Zephyrus G15 {code}_{code}");
                    Harness.Assert(!AppConfig.IsWhite(), code);
                }
            }
            finally
            {
                Model.SetValue(null, null);
            }
        });

        // An external keyboard layout set by hand has no laptop LEDs: the model layout stays.
        Harness.Scenario("LaptopKeys_OnlyLaptopLayoutsByName", _ =>
        {
            try
            {
                Model.SetValue(null, "ROG Strix G16 G614JV_G614JV");
                Harness.Assert(ReferenceEquals(AuraKeyboardLayouts.Laptop("Azoth"), AuraKeyboardLayouts.Data["Strix16"]), "Azoth ignored");
            }
            finally
            {
                Model.SetValue(null, null);
            }
        });

        // ISO Strix 16: "#" left of Enter, "<" right of the left Shift, one LED each.
        Harness.Scenario("LaptopKeys_IsoAddsTwoKeys", _ =>
        {
            try
            {
                Model.SetValue(null, "ROG Strix G16 G614JV_G614JV");
                var ansi = AuraKeyboardLayouts.Laptop();
                var iso = AuraKeyboardLayouts.Laptop(iso: true);
                var names = iso.Rows.SelectMany(r => r).Select(d => d.Name).ToList();
                Harness.Assert(names.Contains("#") && names.Contains("<") && !names.Contains("\\"), "ISO keys");
                Harness.AssertEqual(ansi.LedIds.Length + 1, iso.LedIds.Length, "one more LED");
                Harness.AssertEqual(names.Count, iso.LedIds.Length, "one LED per key");
            }
            finally
            {
                Model.SetValue(null, null);
            }
        });

        // 4-zone keyboards: keys take zones 0-3 from left to right, lightbar parts 4-7.
        Harness.Scenario("LaptopKeys_ZonesFollowThePosition", _ =>
        {
            var rows = AuraKeyboardLayouts.Data["Strix16"].Rows;
            var zones = AuraKeyboardLayouts.Zones(rows);
            var keys = rows.SelectMany(r => r).ToList();
            Harness.AssertEqual(keys.Count, zones.Length, "one zone per key");
            Harness.AssertEqual(0, zones[keys.FindIndex(d => d.Name == "Esc")], "Esc zone");
            Harness.AssertEqual(3, zones[keys.FindIndex(d => d.Name == "Play")], "Play zone");
            var bar = keys.Select((d, i) => (d, i)).Where(k => k.d.Name == "Lightbar").Select(k => zones[k.i]).ToList();
            Harness.Assert(bar.SequenceEqual(new[] { 4, 5, 6, 7 }), "lightbar zones " + string.Join(",", bar));
        });

        // LampArray: a key takes the lamp with its HID usage; the front bar takes the bar lamps.
        Harness.Scenario("LaptopKeys_LampsMapByUsage", _ =>
        {
            var layout = AuraKeyboardLayouts.Data["Strix16"];
            (int X, int Y, int Usage, int Purpose)[] lamps =
            [
                (10000, 20000, 0x29, 1),  // Esc
                (30000, 60000, 0x04, 1),  // A
                (50000, 80000, 0x05, 1),  // B
                (20000, 200000, 0, 2),    // bar left
                (90000, 200000, 0, 2),    // bar right
            ];
            var map = AuraKeyboardLayouts.MapLamps(layout, lamps);
            Harness.Assert(map is not null, "mapped");
            var keys = map!.Value.Rows.SelectMany(r => r).ToList();
            var targets = map.Value.Targets;
            Harness.AssertEqual(keys.Count, targets.Length, "one target per key");
            Harness.AssertEqual(0, targets[keys.FindIndex(d => d.Name == "Esc")], "Esc lamp");
            Harness.AssertEqual(1, targets[keys.FindIndex(d => d.Name == "A")], "A lamp");
            Harness.AssertEqual(2, targets[keys.FindIndex(d => d.Name == "B")], "B lamp");
            var bar = keys.Select((d, i) => (d, i)).Where(k => k.d.Name == "Lightbar").Select(k => targets[k.i]).Distinct().Order().ToList();
            Harness.Assert(bar.SequenceEqual(new[] { 3, 4 }), "bar lamps " + string.Join(",", bar));
        });

        // The target of each key: LED id, zone, or lamp; no lightbar row without a lightbar.
        Harness.Scenario("LaptopKeys_TargetsByKeyboardKind", _ =>
        {
            var layout = AuraKeyboardLayouts.Data["Strix16"];
            int keys = layout.Rows.Sum(r => r.Length), bar = layout.Rows[^1].Length;

            var (rows, leds) = AuraKeyboardLayouts.LaptopKeys(layout, lightbar: true, logo: true, fourZone: false, lamps: null);
            Harness.Assert(leds.SequenceEqual(layout.LedIds.Select(id => (int)id)), "per-key: LED ids");
            Harness.AssertEqual(keys, rows.Sum(r => r.Length), "per-key: every key");

            var (_, zones) = AuraKeyboardLayouts.LaptopKeys(layout, lightbar: true, logo: true, fourZone: true, lamps: null);
            Harness.Assert(zones.All(z => z is >= 0 and < 8), "4-zone: zones 0-7");

            var (noBar, _) = AuraKeyboardLayouts.LaptopKeys(layout, lightbar: false, logo: true, fourZone: false, lamps: null);
            Harness.AssertEqual(keys - bar, noBar.Sum(r => r.Length), "no lightbar row");

            (int X, int Y, int Usage, int Purpose)[] lamps = [(0, 20000, 0x29, 1), (90000, 0, 0, 4)];
            var (withLogo, _) = AuraKeyboardLayouts.LaptopKeys(layout, lightbar: true, logo: true, fourZone: false, lamps);
            var (noLogo, _) = AuraKeyboardLayouts.LaptopKeys(layout, lightbar: true, logo: false, fourZone: false, lamps);
            Harness.Assert(withLogo.Any(r => r.Any(d => d.Name == "Logo")), "logo lamp shown");
            Harness.Assert(!noLogo.Any(r => r.Any(d => d.Name == "Logo")), "no logo key without a logo");
        });

        // Without a layout, lamps form rows by their Y position, named by usage.
        Harness.Scenario("LaptopKeys_LampsWithoutLayout", _ =>
        {
            (int X, int Y, int Usage, int Purpose)[] lamps =
            [
                (38000, 0, 0x05, 1), (0, 0, 0x29, 1), (19000, 0, 0x04, 1), (0, 19000, 0x2C, 1),
            ];
            var (rows, targets) = AuraKeyboardLayouts.FromLamps(lamps);
            Harness.AssertEqual(2, rows.Count, "two rows");
            Harness.Assert(rows[0].Select(d => d.Name).SequenceEqual(new[] { "Esc", "A", "B" }), "first row by X");
            Harness.Assert(targets.SequenceEqual(new[] { 1, 2, 0, 3 }), "targets " + string.Join(",", targets));
        });

        // A key paints its target color, not its grid position.
        Harness.Scenario("KeyGrid_PaintsTheTarget", _ =>
        {
            var grid = new KeyGrid();
            grid.Build([[new KeyDef("A"), new KeyDef("B")]], -1);
            grid.Targets = [5, 2];
            grid.Colors = Enumerable.Repeat(Colors.Black, 8).ToArray();
            grid.PaintColor = Colors.Red;
            grid.Paintable = true;
            grid.Fill();
            Harness.Assert(grid.Colors.All(c => c == Colors.Red), "fill paints every target");

            grid.Colors = Enumerable.Repeat(Colors.Black, 8).ToArray();
            var b = grid.Keys.Single(k => k.Name == "B");
            grid.Click(b);
            Harness.Assert(grid.Colors[2] == Colors.Red && grid.Colors.Count(c => c == Colors.Red) == 1, "B paints target 2");
        });

        // Paints reach the keyboard in order, and a failed one does not stop the next.
        Harness.Scenario("OrderedQueue_RunsInOrder", _ =>
        {
            var queue = new OrderedQueue("test");
            var done = new List<int>();
            using var finished = new ManualResetEventSlim();
            queue.Run(() => { Thread.Sleep(50); lock (done) done.Add(1); });
            queue.Run(() => throw new InvalidOperationException("HID gone"));
            queue.Run(() => { lock (done) done.Add(2); });
            queue.Run(finished.Set);
            Harness.Assert(finished.Wait(2000), "queue finished");
            Harness.Assert(done.SequenceEqual(new[] { 1, 2 }), "order " + string.Join(",", done));
        });

        // The lightbar is one key per part: each part paints its own color.
        Harness.Scenario("KeyGrid_KeepsLightbarPartsApart", _ =>
        {
            var rows = AuraKeyboardLayouts.Data["Strix16"].Rows;
            var grid = new KeyGrid();
            grid.Build(rows, -1);
            Harness.AssertEqual(4, grid.Keys.Count(k => k.Name == "Lightbar"), "lightbar parts");
            Harness.AssertEqual(rows.Sum(r => r.Length), grid.Keys.Sum(k => k.LedCount), "every LED once");
        });
    }
}
