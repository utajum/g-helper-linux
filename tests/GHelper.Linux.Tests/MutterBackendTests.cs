// GNOME refresh rate: the ApplyMonitorsConfig call built from a GetCurrentState reply.

using System.Text.Json;
using GHelper.Linux.Display;

namespace GHelper.Linux.Tests;

public static class MutterBackendTests
{
    // busctl format of mutter 51.2. HDMI-1 is on the left, turned by 90 degrees, in HDR.
    private const string TwoMonitors = """
        {"type":"ua((ssss)a(siiddada{sv})a{sv})a(iiduba(ssss)a{sv})a{sv}","data":[7,[
        [["HDMI-1","AUS","VG27A","0x01"],[
        ["2560x1440@59.951",2560,1440,5.995100000000000000000e+01,1.000000000000000000000e+00,[1.000000000000000000000e+00],{"is-current":{"type":"b","data":true}}]],
        {"is-builtin":{"type":"b","data":false},"color-mode":{"type":"u","data":1},"rgb-range":{"type":"u","data":1}}],
        [["eDP-1","BOE","NE160QDM","0x00"],[
        ["2560x1600@165.000",2560,1600,1.650000000000000000000e+02,1.333333373069763183594e+00,[1.333333373069763183594e+00],{"is-current":{"type":"b","data":true}}],
        ["2560x1600@60.001+vrr",2560,1600,6.000100000000000000000e+01,1.333333373069763183594e+00,[1.333333373069763183594e+00],{"refresh-rate-mode":{"type":"s","data":"variable"}}],
        ["2560x1600@60.001",2560,1600,6.000100000000000000000e+01,1.333333373069763183594e+00,[1.333333373069763183594e+00],{}],
        ["1920x1200@60.000",1920,1200,6.000000000000000000000e+01,1.000000000000000000000e+00,[1.000000000000000000000e+00],{}]],
        {"is-builtin":{"type":"b","data":true}}]],
        [[1440,300,1.333333373069763183594e+00,0,true,[["eDP-1","BOE","NE160QDM","0x00"]],{}],
        [0,0,1.000000000000000000000e+00,1,false,[["HDMI-1","AUS","VG27A","0x01"]],{}]],
        {"layout-mode":{"type":"u","data":1},"supports-changing-layout-mode":{"type":"b","data":true}}]}
        """;

    private static List<string>? Apply(string reply, int hz)
    {
        using var json = JsonDocument.Parse(reply);
        return MutterBackend.ApplyArgs(MutterBackend.State(json), hz);
    }

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Mutter refresh rate ---");

        Harness.Scenario("Mutter_SetRefreshRate_KeepsTheOtherMonitor", _ =>
            Harness.AssertEqual(
                "7 1 2 "
                + "1440 300 1.333333373069763183594e+00 0 true 1 eDP-1 2560x1600@60.001 0 "
                + "0 0 1.000000000000000000000e+00 1 false 1 HDMI-1 2560x1440@59.951 2 color-mode u 1 rgb-range u 1 "
                + "1 layout-mode u 1",
                string.Join(' ', Apply(TwoMonitors, 60) ?? []), "arguments"));

        Harness.Scenario("Mutter_PanelOff_LayoutNotTouched", _ =>
            Harness.Assert(Apply(TwoMonitors.Replace("e+00],{\"is-current\":{\"type\":\"b\",\"data\":true}}],\n[\"2560x1600@60.001+vrr\"",
                "e+00],{}],\n[\"2560x1600@60.001+vrr\""), 60) == null, "no call"));
    }
}
