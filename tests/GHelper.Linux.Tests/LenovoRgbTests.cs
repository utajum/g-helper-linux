// Lenovo RGB keyboard: detection by HID feature report length and the
// compatibility query, Spectrum effect report bytes, effect lists, and the
// reads of the current effect and the effect keys (rules from LenovoLegionToolkit).

using GHelper.Linux.USB;

namespace GHelper.Linux.Tests;

public static class LenovoRgbTests
{
    // LOQ 15AHP9 ITE keyboard (PID 0xC999): one 16-byte feature report 0x5A, no RGB.
    private const string Loq15Ahp9Descriptor =
        "0689ff0910a101855a0901150026ff0075089510b100c005010906a101850175019508050719e029e7150025018102" +
        "950175088103950575010508190129059102950175039103050719002aff00150026ff009506750881000507190029" +
        "df1500250195e075018102c0050c0901a101850219002a3c021500263c02751095018100c00501090ca10185031500" +
        "250109c695017501810675078103c0";

    // Spectrum: feature report 0x07 with 959 data bytes.
    private const string SpectrumDescriptor = "0689ff0907a10185070901150026ff00750896bf03b102c0";

    // 4-zone: feature report 0xCC with 32 data bytes.
    private const string FourZoneDescriptor = "0689ff0907a10185cc0901150026ff0075089520b102c0";

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Lenovo RGB ---");

        Harness.Scenario("LenovoRgb_KeyboardWithoutRgb_IsNotSpectrum", _ =>
        {
            var lengths = LenovoRgb.FeatureReportLengths(Convert.FromHexString(Loq15Ahp9Descriptor));
            Harness.AssertEqual("17", string.Join(",", lengths), "feature report lengths");
            Harness.AssertEqual(LenovoRgbKind.None, LenovoRgb.KindOf(0xC999, lengths[0]), "kind");
        });

        Harness.Scenario("LenovoRgb_KindByFeatureReportLength", _ =>
        {
            int spectrum = LenovoRgb.FeatureReportLengths(Convert.FromHexString(SpectrumDescriptor)).Single();
            int fourZone = LenovoRgb.FeatureReportLengths(Convert.FromHexString(FourZoneDescriptor)).Single();
            Harness.AssertEqual(960, spectrum, "Spectrum length");
            Harness.AssertEqual(33, fourZone, "4-zone length");
            Harness.AssertEqual(LenovoRgbKind.Spectrum, LenovoRgb.KindOf(0xC197, spectrum), "Spectrum on any PID");
            Harness.AssertEqual(LenovoRgbKind.FourZone, LenovoRgb.KindOf(0xC9A5, fourZone), "4-zone on PID 0xC9xx");
            Harness.AssertEqual(LenovoRgbKind.None, LenovoRgb.KindOf(0xC195, fourZone), "33 bytes off PID 0xC9xx");
            Harness.AssertEqual(0, LenovoRgb.FeatureReportLengths([]).Count, "empty descriptor");
        });

        Harness.Scenario("LenovoRgb_SpectrumCompatible_ByQueryReply", _ =>
        {
            byte[]? Reply(byte status)
            {
                var reply = new byte[960];
                reply[4] = status;
                return reply;
            }
            byte asked = 0;
            Harness.Assert(LenovoRgb.SpectrumCompatible((op, args) => { asked = op; return Reply(0); }), "status 0");
            Harness.AssertEqual((byte)0xD1, asked, "compatibility op");
            Harness.Assert(!LenovoRgb.SpectrumCompatible((_, _) => Reply(1)), "status 1");
            Harness.Assert(!LenovoRgb.SpectrumCompatible((_, _) => null), "no reply");
        });

        Harness.Scenario("LenovoRgb_FeatureReportLengths_PerCollection", _ =>
        {
            // Collection 1: report 0xCC, 32 bytes; collection 2: report 0xDD, 64 bytes.
            var collections = Convert.FromHexString("a10185cc75089520b102c0a10185dd9540b102c0");
            Harness.AssertEqual("33,65", string.Join(",", LenovoRgb.FeatureReportLengths(collections)), "one length per collection");

            // Report 1: 4 bytes; Push, report 2: 10 bytes, Pop; report 1 again: +2 bytes.
            var pushPop = Convert.FromHexString("850175089504b102a48502950ab102b49502b102");
            Harness.AssertEqual("11", string.Join(",", LenovoRgb.FeatureReportLengths(pushPop)), "10 bytes + report ID");
        });

        Harness.Scenario("LenovoRgb_SpectrumReport_LengthHeaderAndKeys", _ =>
        {
            var report = LenovoRgb.SpectrumEffectReport(2, LenovoSpectrumEffect.Always, 2,
                (0x10, 0x20, 0x30), [0x0001, 0x0102], LenovoSpectrumLayout.PerKey);
            byte[] expected =
            [
                0x07, 0xCB, 0x1A, 0x00,
                0x02, 0x01, 0x01,
                0x01, 0x06, 0x01, 0x0B, 0x02, 0x00, 0x03, 0x00, 0x04, 0x00, 0x05, 0x02, 0x06, 0x00,
                0x01, 0x10, 0x20, 0x30,
                0x02, 0x01, 0x00, 0x02, 0x01,
            ];
            Harness.AssertEqual(960, report.Length, "report length");
            Harness.AssertEqual(Convert.ToHexString(expected), Convert.ToHexString(report[..expected.Length]), "bytes");
            Harness.Assert(report[expected.Length..].All(b => b == 0), "zero padding");
        });

        Harness.Scenario("LenovoRgb_SpectrumReport_EffectFields", _ =>
        {
            var wave = LenovoRgb.SpectrumEffectReport(1, LenovoSpectrumEffect.RainbowWave, 9, (1, 2, 3), [0x0001], LenovoSpectrumLayout.PerKey);
            Harness.AssertEqual("0601020203030004010500060000010100",
                Convert.ToHexString(wave[8..25]), "rainbow wave: speed 3, bottom to top, no color");

            var spiral = LenovoRgb.SpectrumEffectReport(1, LenovoSpectrumEffect.SpiralRainbow, 1, null, [0x0001], LenovoSpectrumLayout.PerKey);
            Harness.AssertEqual((byte)0x01, spiral[14], "spiral rainbow clockwise");

            var random = LenovoRgb.SpectrumEffectReport(1, LenovoSpectrumEffect.Raining, 2, null, [0x0001], LenovoSpectrumLayout.PerKey);
            Harness.AssertEqual((byte)0x01, random[18], "no color = random color mode");
            Harness.AssertEqual((byte)0x00, random[21], "no color list");

            var ripples = LenovoRgb.SpectrumEffectReport(1, LenovoSpectrumEffect.Ripples, 2, null, [0x0001, 0x01F0], LenovoSpectrumLayout.PerKey);
            Harness.AssertEqual("010100", Convert.ToHexString(ripples[22..25]), "ripples: keyboard keys only");

            var oneZone = LenovoRgb.SpectrumEffectReport(1, LenovoSpectrumEffect.Always, 2, (1, 2, 3), [], LenovoSpectrumLayout.OneZone);
            Harness.AssertEqual((byte)0x04, oneZone[16], "1-zone direction left to right");
            Harness.AssertEqual("010100", Convert.ToHexString(oneZone[25..28]), "1-zone takes key 1");

            var zones24 = LenovoRgb.SpectrumEffectReport(1, LenovoSpectrumEffect.Always, 2, (1, 2, 3), [0x0001], LenovoSpectrumLayout.TwentyFourZone);
            Harness.AssertEqual((byte)24, zones24[25], "24-zone key count");
            Harness.AssertEqual("01000200", Convert.ToHexString(zones24[26..30]), "24-zone first keys");
            Harness.AssertEqual("1800", Convert.ToHexString(zones24[72..74]), "24-zone last key");
        });

        Harness.Scenario("LenovoRgb_FirstSpectrumEffect_FromProfileDescription", _ =>
        {
            var pulse = LenovoRgb.FirstSpectrumEffect(
                LenovoRgb.SpectrumEffectReport(3, LenovoSpectrumEffect.ColorPulse, 3, (1, 2, 3), [0x0001], LenovoSpectrumLayout.PerKey));
            Harness.AssertEqual("ColorPulse 3 (1, 2, 3)", $"{pulse?.Effect} {pulse?.Speed} {pulse?.Color}", "color list");

            var raining = LenovoRgb.FirstSpectrumEffect(
                LenovoRgb.SpectrumEffectReport(1, LenovoSpectrumEffect.Raining, 1, null, [0x0001], LenovoSpectrumLayout.PerKey));
            Harness.Assert(raining is { Effect: LenovoSpectrumEffect.Raining, Color: null }, "random color");

            Harness.Assert(LenovoRgb.FirstSpectrumEffect(new byte[960]) == null, "no effect");
        });

        Harness.Scenario("LenovoRgb_SpectrumEffects_ByLayout", _ =>
        {
            Harness.AssertEqual(13, LenovoRgb.SpectrumEffects(LenovoSpectrumLayout.PerKey).Count(), "per-key: all effects");
            Harness.AssertEqual("Always,ColorPulse",
                string.Join(",", LenovoRgb.SpectrumEffects(LenovoSpectrumLayout.OneZone)), "1-zone");
            var zones24 = LenovoRgb.SpectrumEffects(LenovoSpectrumLayout.TwentyFourZone).ToList();
            Harness.AssertEqual(10, zones24.Count, "24-zone count");
            Harness.Assert(!zones24.Contains(LenovoSpectrumEffect.Ripples), "24-zone hides Ripples");
        });

        Harness.Scenario("LenovoRgb_LayoutByMachineTypeAndGeneration", _ =>
        {
            Harness.AssertEqual(9, LenovoRgb.Generation("LOQ 15AHP9"), "LOQ 15AHP9");
            Harness.AssertEqual(10, LenovoRgb.Generation("Legion Pro 7 16IAX10H"), "Legion Pro 7 16IAX10H");
            Harness.AssertEqual(0, LenovoRgb.Generation(""), "no model");
            Harness.AssertEqual(LenovoSpectrumLayout.PerKey, LenovoRgb.SpectrumLayout("83DX", "LOQ 15AHP9"), "generation 9");
            Harness.AssertEqual(LenovoSpectrumLayout.OneZone, LenovoRgb.SpectrumLayout("83XX", "LOQ 15IRX10"), "generation 10");
            Harness.AssertEqual(LenovoSpectrumLayout.TwentyFourZone, LenovoRgb.SpectrumLayout("83Q8", "Legion 5 15AHP10"), "24-zone model");
            Harness.AssertEqual(LenovoSpectrumLayout.PerKey, LenovoRgb.SpectrumLayout("83KY", "Legion 9 18IAX10"), "per-key model");
        });

        Harness.Scenario("LenovoRgb_ReadEffectKeys_RowsThenSecondaryPage", _ =>
        {
            var requests = new List<string>();
            var replies = new Dictionary<string, ushort[]>
            {
                ["C5 07 00"] = [1, 2, 0],
                ["C5 07 01"] = [2, 3, 4],
                ["C5 08 00"] = [5, 0, 0],
            };
            var keys = LenovoRgb.ReadEffectKeys((op, args) =>
            {
                string request = $"{op:X2} {string.Join(" ", args.Select(a => a.ToString("X2")))}";
                requests.Add(request);
                var reply = new byte[960];
                if (op == 0xC4)
                {
                    reply[5] = 2; // rows
                    reply[6] = 3; // keys per row
                }
                else
                {
                    for (int x = 0; x < replies[request].Length; x++)
                        BitConverter.GetBytes(replies[request][x]).CopyTo(reply, 7 + 3 * x);
                }
                return reply;
            }, false);
            Harness.AssertEqual("C4 07|C5 07 00|C5 07 01|C5 08 00", string.Join("|", requests), "request order");
            Harness.AssertEqual("1,2,3,4,5", string.Join(",", keys.Select(k => (int)k)), "distinct non-zero codes");
        });

        Harness.Scenario("LenovoRgb_ReadEffectKeys_FullLayoutAddsRearLights", _ =>
        {
            byte[]? Query(byte op, byte[] args)
            {
                var reply = new byte[960];
                reply[5] = 9;  // rows
                reply[6] = 22; // keys per row
                if (op == 0xC5 && args[1] == 0)
                    BitConverter.GetBytes((ushort)1001).CopyTo(reply, 7);
                return reply;
            }
            var full = LenovoRgb.ReadEffectKeys(Query, false);
            Harness.AssertEqual(18, full.Length, "rear lights 1001-1018");
            Harness.AssertEqual("1001,1018", $"{full.Min()},{full.Max()}", "rear light codes");
            Harness.AssertEqual("1001", string.Join(",", LenovoRgb.ReadEffectKeys(Query, true).Select(k => (int)k)), "alternative layout");
        });

        Harness.Scenario("LenovoRgb_ReadEffectKeys_FailedPageGivesNoKeys", _ =>
        {
            var keys = LenovoRgb.ReadEffectKeys((op, args) =>
            {
                if (op == 0xC5 && args[0] == 8)
                    return null;
                var reply = new byte[960];
                reply[5] = 1;
                reply[6] = 1;
                reply[7] = 9;
                return reply;
            }, false);
            Harness.AssertEqual(0, keys.Length, "no keys");
        });
    }
}
