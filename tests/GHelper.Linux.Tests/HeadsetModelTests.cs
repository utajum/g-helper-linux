// Every ASUS headset model against headset-golden.txt: the packets each model
// sends and the state it reads in HeadsetScenario.

using GHelper.Linux.AnimeMatrix.Communication.Platform;
using GHelper.Linux.Helpers;
using GHelper.Linux.Peripherals.Headset;

namespace GHelper.Linux.Tests;

public static class HeadsetModelTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- ASUS headset models ---");

        var golden = Golden();
        var models = HeadsetScenario.Models(typeof(AsusHeadset).Assembly);

        Harness.Scenario("Headset_EveryModelHasGoldenText", _ =>
        {
            var names = models.Select(m => m.Name).ToHashSet();
            var missing = golden.Keys.Where(k => !names.Contains(k)).ToList();
            var extra = names.Where(n => !golden.ContainsKey(n)).ToList();
            Harness.Assert(missing.Count == 0 && extra.Count == 0,
                $"golden text without a model: {string.Join(", ", missing)}; model without golden text: {string.Join(", ", extra)}");
        });

        // A model class that DetectAll does not probe is never found.
        Harness.Scenario("Headset_EveryModelIsDetected", _ =>
        {
            var probed = HeadsetList.KnownModels.Select(m => m().GetType().Name).Order(StringComparer.Ordinal);
            Harness.Assert(probed.SequenceEqual(models.Select(m => m.Name)),
                "probed: " + string.Join(", ", probed) + "; models: " + string.Join(", ", models.Select(m => m.Name)));
        });

        foreach (var model in models)
        {
            Harness.Scenario($"Headset_{model.Name}_Packets", _ =>
            {
                string actual = HeadsetScenario.Run(model);
                string expected = golden.GetValueOrDefault(model.Name, "");
                Harness.Assert(actual == expected, FirstDifference(expected, actual));
            });
        }

        // Without report ids, the 0xCC in the report-id slot goes out as 0, which hidraw
        // drops, so the packet takes one more byte at the end to stay a full report.
        Harness.Scenario("Headset_NoReportId_SendsZeroInTheIdSlot", _ =>
        {
            var inner = new RecordingUsb();
            var usb = new AsusHeadset.NoReportIdProvider(0x0B05, 0x1943, inner);
            byte[] packet = [0xCC, 0x12, 0x07, 0x00];
            usb.Write(packet);
            Harness.Assert(inner.Written.SequenceEqual(new byte[] { 0x00, 0x12, 0x07, 0x00, 0x00 }), Convert.ToHexString(inner.Written));
            Harness.AssertEqual((byte)0xCC, packet[0], "the caller's packet is not changed");
            var answer = new byte[4];
            usb.Read(answer);
            Harness.Assert(answer.SequenceEqual(new byte[] { 0, 0x12, 0x07, 0 }), "answers pass through");
        });

        Harness.Scenario("Headset_MusicSpectrum", _ =>
        {
            // A 3 kHz tone: bin 4 of a 64-point FFT at 48 kHz (750 Hz per bin).
            var samples = Enumerable.Range(0, 48).Select(i => Math.Sin(2 * Math.PI * 3000 * i / 48000.0)).ToArray();
            var mag = AudioVisualizer.Magnitude(samples);
            Harness.AssertEqual(33, mag.Length, "one-sided spectrum of 64 points");
            int peak = Array.IndexOf(mag, mag.Max());
            Harness.AssertEqual(4, peak, "3 kHz lands in bin 4");

            var levels = new AudioLevels();
            Harness.Assert(levels.Update(mag, 1000), "first frame updates");
            Harness.Assert(!levels.Update(mag, 1020), "frames closer than 50 ms are skipped");
            Harness.Assert(levels.Brightness > 0.9, "a loud tone is bright: " + levels.Brightness);
            var color = levels.DominantColor(System.Drawing.Color.FromArgb(255, 0, 0));
            Harness.Assert(color.R + color.G + color.B > 0, "the music color is not black");
        });

        // A Delta II on the fake HID transport goes through the list.
        Harness.Scenario("Headset_List", _ =>
        {
            int changed = 0, updated = 0;
            Action onChanged = () => changed++, onUpdated = () => updated++;
            HeadsetList.Changed += onChanged;
            HeadsetList.Updated += onUpdated;
            try
            {
                HeadsetList.Add(Connected());
                var hs = HeadsetList.Snapshot().Single();
                Harness.Assert(hs.IsDeviceReady, "synced at connect");
                Harness.AssertEqual(1, changed, "added");
                HeadsetList.Add(Connected());
                Harness.AssertEqual(1, HeadsetList.Snapshot().Count, "the same headset again is not added again");

                updated = 0;
                HeadsetList.RefreshBattery();
                Harness.Assert(updated > 0, "a battery read updates the device button");

                HeadsetList.Disabled = true;
                HeadsetList.DropIfDisabled();
                Harness.AssertEqual(0, HeadsetList.Snapshot().Count, "turning support off drops the headset");
                Harness.AssertEqual(2, changed, "removed");
                HeadsetList.DetectAll();
                Harness.AssertEqual(0, HeadsetList.Snapshot().Count, "no scan while support is off");
            }
            finally
            {
                HeadsetList.Changed -= onChanged;
                HeadsetList.Updated -= onUpdated;
                HeadsetList.Disabled = true;
                HeadsetList.DropIfDisabled();
            }
        });
    }

    private static AsusHeadset Connected()
    {
        var hs = new GHelper.Linux.Peripherals.Headset.Models.DeltaII();
        HeadsetScenario.UseFakeUsb(hs, new System.Text.StringBuilder());
        return hs;
    }

    private sealed class RecordingUsb : UsbProvider
    {
        public byte[] Written = [];
        public RecordingUsb() : base(0x0B05, 0) { }
        public override void Write(byte[] data) => Written = (byte[])data.Clone();
        public override void Read(byte[] data)
        {
            data[1] = 0x12;
            data[2] = 0x07;
        }
        public override void Set(byte[] data) { }
        public override byte[] Get(byte[] data) => data;
        public override void Dispose() { }
    }

    // Class name -> golden section (starts with "[Name]").
    private static Dictionary<string, string> Golden()
    {
        var sections = new Dictionary<string, string>();
        var lines = File.ReadAllLines(Path.Combine(HoverHelpTests.RepoRoot(), "tests", "GHelper.Linux.Tests", "headset-golden.txt"));
        string? name = null;
        var text = new System.Text.StringBuilder();
        foreach (var line in lines.Append("[]"))
        {
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                if (name is not null)
                    sections[name] = text.ToString();
                name = line[1..^1];
                text.Clear();
            }
            text.Append(line).Append('\n');
        }
        return sections;
    }

    private static string FirstDifference(string expected, string actual)
    {
        var e = expected.Split('\n');
        var a = actual.Split('\n');
        for (int i = 0; i < Math.Max(e.Length, a.Length); i++)
        {
            string el = i < e.Length ? e[i] : "(end)";
            string al = i < a.Length ? a[i] : "(end)";
            if (el != al)
                return $"line {i + 1}: expected '{el}', got '{al}'";
        }
        return "same";
    }
}
