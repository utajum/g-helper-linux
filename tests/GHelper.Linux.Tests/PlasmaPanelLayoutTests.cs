// KDE panel list from plasmashell: parsing and the work area left on a screen.

using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Tests;

public static class PlasmaPanelLayoutTests
{
    // Two 2560x1440 screens, one above the other.
    private static PlasmaPanel OnUpperScreen(string location, double thickness, bool floating = false, string hiding = "none")
        => new(location, thickness, floating, hiding, ScreenX: 0, ScreenY: 0, ScreenWidth: 2560, ScreenHeight: 1440);

    private static PlasmaPanel OnLowerScreen(string location, double thickness, bool floating = false, string hiding = "none")
        => new(location, thickness, floating, hiding, ScreenX: 0, ScreenY: 1440, ScreenWidth: 2560, ScreenHeight: 1440);

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Plasma panel layout ---");

        Harness.Scenario("PlasmaPanels_StackedScreens_EachKeepsItsOwnPanel", _ =>
        {
            var panels = new List<PlasmaPanel>
            {
                OnUpperScreen("bottom", 44),
                OnLowerScreen("bottom", 60),
            };

            Harness.AssertEqual<(int, int, int, int)?>((0, 0, 2560, 1396),
                PlasmaPanelLayout.WorkArea(panels, 0, 0, 2560, 1440), "upper screen");
            Harness.AssertEqual<(int, int, int, int)?>((0, 1440, 2560, 1380),
                PlasmaPanelLayout.WorkArea(panels, 0, 1440, 2560, 1440), "lower screen");
        });

        Harness.Scenario("PlasmaPanels_FloatingPanel_AddsGap", _ =>
        {
            var panels = new List<PlasmaPanel> { OnUpperScreen("bottom", 42, floating: true) };

            Harness.AssertEqual<(int, int, int, int)?>((0, 0, 2560, 1390),
                PlasmaPanelLayout.WorkArea(panels, 0, 0, 2560, 1440), "42 px panel plus 8 px gap");
        });

        Harness.Scenario("PlasmaPanels_HidingPanels_ReserveNothing", _ =>
        {
            var panels = new List<PlasmaPanel>
            {
                OnUpperScreen("bottom", 44, hiding: "autohide"),
                OnUpperScreen("top", 30, hiding: "dodgewindows"),
            };

            Harness.AssertEqual<(int, int, int, int)?>((0, 0, 2560, 1440),
                PlasmaPanelLayout.WorkArea(panels, 0, 0, 2560, 1440), "full screen");
        });

        Harness.Scenario("PlasmaPanels_WindowsGoBelow_ReservesLikeAlwaysVisible", _ =>
        {
            var panels = new List<PlasmaPanel> { OnUpperScreen("bottom", 44, hiding: "windowsgobelow") };

            Harness.AssertEqual<(int, int, int, int)?>((0, 0, 2560, 1396),
                PlasmaPanelLayout.WorkArea(panels, 0, 0, 2560, 1440), "panel stays on screen");
        });

        Harness.Scenario("PlasmaPanels_PanelsOnAllEdges", _ =>
        {
            var panels = new List<PlasmaPanel>
            {
                OnUpperScreen("left", 50),
                OnUpperScreen("top", 30),
                OnUpperScreen("right", 60),
                OnUpperScreen("bottom", 44),
                OnUpperScreen("bottom", 20),
            };

            Harness.AssertEqual<(int, int, int, int)?>((50, 30, 2450, 1366),
                PlasmaPanelLayout.WorkArea(panels, 0, 0, 2560, 1440), "largest panel per edge");
        });

        Harness.Scenario("PlasmaPanels_OnlyOnOtherScreen_NoAnswer", _ =>
        {
            var panels = new List<PlasmaPanel> { OnLowerScreen("bottom", 44) };

            Harness.Assert(PlasmaPanelLayout.WorkArea(panels, 0, 0, 2560, 1440) == null,
                "screen without panels falls back to the caller's work area");
            Harness.Assert(PlasmaPanelLayout.WorkArea(new List<PlasmaPanel>(), 0, 0, 2560, 1440) == null,
                "no panels at all");
        });

        Harness.Scenario("PlasmaPanels_ScaledScreen_ConvertsToPhysicalPixels", _ =>
        {
            // Plasma at 150 %: it reports 1707x960 at y=960 for a 2560x1440 screen at y=1440.
            var panels = new List<PlasmaPanel>
            {
                new("bottom", 44, true, "none", ScreenX: 0, ScreenY: 960, ScreenWidth: 1706.6667, ScreenHeight: 960),
            };

            // (44 + 8) * 1.5 = 78
            Harness.AssertEqual<(int, int, int, int)?>((0, 1440, 2560, 1362),
                PlasmaPanelLayout.WorkArea(panels, 0, 1440, 2560, 1440), "scaled lower screen");
        });

        Harness.Scenario("PlasmaPanels_Parse_ReadsBusctlReply", _ =>
        {
            string output = """
                {"type":"s","data":["[{\"location\":\"bottom\",\"thickness\":42,\"floating\":true,\"hiding\":\"none\",\"screenX\":0,\"screenY\":1440,\"screenWidth\":2560,\"screenHeight\":1440}]"]}
                """;

            var panels = PlasmaPanelLayout.Parse(output);

            Harness.AssertEqual(1, panels?.Count ?? -1, "panel count");
            Harness.AssertEqual(
                new PlasmaPanel("bottom", 42, true, "none", 0, 1440, 2560, 1440), panels![0], "panel");
        });

        Harness.Scenario("PlasmaPanels_Parse_RejectsOtherText", _ =>
        {
            Harness.Assert(PlasmaPanelLayout.Parse("not json") == null, "plain text");
            Harness.Assert(PlasmaPanelLayout.Parse("""{"type":"s","data":[""]}""") == null, "empty script output");
            Harness.Assert(PlasmaPanelLayout.Parse("""{"type":"s","data":["[{\"location\":\"bottom\"}]"]}""") == null,
                "panel with missing fields");
        });
    }
}
