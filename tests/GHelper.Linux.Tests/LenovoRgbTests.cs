// Lenovo RGB keyboard: detection by HID feature report length, Spectrum
// effect report bytes and effect lists (rules from LenovoLegionToolkit).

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
            int length = LenovoRgb.FeatureReportLength(Convert.FromHexString(Loq15Ahp9Descriptor));
            Harness.AssertEqual(17, length, "feature report length");
            Harness.AssertEqual(LenovoRgbKind.None, LenovoRgb.KindOf(0xC999, length), "kind");
        });

        Harness.Scenario("LenovoRgb_KindByFeatureReportLength", _ =>
        {
            int spectrum = LenovoRgb.FeatureReportLength(Convert.FromHexString(SpectrumDescriptor));
            int fourZone = LenovoRgb.FeatureReportLength(Convert.FromHexString(FourZoneDescriptor));
            Harness.AssertEqual(960, spectrum, "Spectrum length");
            Harness.AssertEqual(33, fourZone, "4-zone length");
            Harness.AssertEqual(LenovoRgbKind.Spectrum, LenovoRgb.KindOf(0xC197, spectrum), "Spectrum on any PID");
            Harness.AssertEqual(LenovoRgbKind.FourZone, LenovoRgb.KindOf(0xC9A5, fourZone), "4-zone on PID 0xC9xx");
            Harness.AssertEqual(LenovoRgbKind.None, LenovoRgb.KindOf(0xC195, fourZone), "33 bytes off PID 0xC9xx");
            Harness.AssertEqual(0, LenovoRgb.FeatureReportLength([]), "empty descriptor");
        });

        Harness.Scenario("LenovoRgb_FeatureReportLength_LargestReportAndPop", _ =>
        {
            // Report 1: 4 bytes; Push, report 2: 10 bytes, Pop; report 1 again: +2 bytes.
            var descriptor = Convert.FromHexString("850175089504b102a48502950ab102b49502b102");
            Harness.AssertEqual(11, LenovoRgb.FeatureReportLength(descriptor), "10 bytes + report ID");
        });

        Harness.Scenario("LenovoRgb_SpectrumReport_LengthHeaderAndKeys", _ =>
        {
            var report = LenovoRgb.SpectrumEffectReport(2, LenovoSpectrumEffect.Always, 2,
                (0x10, 0x20, 0x30), [0x0001, 0x0102], oneZone: false);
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
            var wave = LenovoRgb.SpectrumEffectReport(1, LenovoSpectrumEffect.RainbowWave, 9, (1, 2, 3), [0x0001], oneZone: false);
            Harness.AssertEqual("0601020203030004040500060000010100",
                Convert.ToHexString(wave[8..25]), "rainbow wave: speed 3, left to right, no color");

            var spiral = LenovoRgb.SpectrumEffectReport(1, LenovoSpectrumEffect.SpiralRainbow, 1, null, [0x0001], oneZone: false);
            Harness.AssertEqual((byte)0x01, spiral[14], "spiral rainbow clockwise");

            var random = LenovoRgb.SpectrumEffectReport(1, LenovoSpectrumEffect.Raining, 2, null, [0x0001], oneZone: false);
            Harness.AssertEqual((byte)0x01, random[18], "no color = random color mode");
            Harness.AssertEqual((byte)0x00, random[21], "no color list");

            var oneZone = LenovoRgb.SpectrumEffectReport(1, LenovoSpectrumEffect.Always, 2, (1, 2, 3), [], oneZone: true);
            Harness.AssertEqual((byte)0x04, oneZone[16], "1-zone direction left to right");
            Harness.AssertEqual("010100", Convert.ToHexString(oneZone[25..28]), "1-zone takes key 1");
        });

        Harness.Scenario("LenovoRgb_SpectrumEffects_HiddenByKeyboard", _ =>
        {
            Harness.AssertEqual(13, LenovoRgb.SpectrumEffects(false, false).Count(), "per-key: all effects");
            Harness.AssertEqual("Always,RainbowWave,ColorPulse,HorseRaceLamp,Breath,Wave",
                string.Join(",", LenovoRgb.SpectrumEffects(true, false)), "1-zone");
            var zones24 = LenovoRgb.SpectrumEffects(false, true).ToList();
            Harness.AssertEqual(10, zones24.Count, "24-zone count");
            Harness.Assert(!zones24.Contains(LenovoSpectrumEffect.Ripples), "24-zone hides Ripples");
        });

        Harness.Scenario("LenovoRgb_OneZoneByMachineTypeAndGeneration", _ =>
        {
            Harness.AssertEqual(9, LenovoRgb.Generation("LOQ 15AHP9"), "LOQ 15AHP9");
            Harness.AssertEqual(10, LenovoRgb.Generation("Legion Pro 7 16IAX10H"), "Legion Pro 7 16IAX10H");
            Harness.AssertEqual(0, LenovoRgb.Generation(""), "no model");
            Harness.Assert(!LenovoRgb.IsOneZone("83DX", "LOQ 15AHP9"), "generation 9");
            Harness.Assert(LenovoRgb.IsOneZone("83XX", "LOQ 15IRX10"), "generation 10");
            Harness.Assert(!LenovoRgb.IsOneZone("83Q8", "Legion 5 15AHP10"), "24-zone model");
            Harness.Assert(!LenovoRgb.IsOneZone("83KY", "Legion 9 18IAX10"), "per-key model");
        });

        Harness.Scenario("LenovoRgb_KeyCodes_FromKeyPages", _ =>
        {
            var page = new byte[960];
            byte[] items = [0, 0x01, 0x00, 1, 0x00, 0x00, 2, 0x02, 0x01, 3, 0x01, 0x00];
            items.CopyTo(page, 6);
            var keys = LenovoRgb.KeyCodes([page, page], 4);
            Harness.AssertEqual("1,258", string.Join(",", keys.Select(k => (int)k)), "distinct non-zero codes");
        });
    }
}
