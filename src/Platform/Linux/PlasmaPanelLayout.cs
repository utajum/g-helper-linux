using System.Text.Json;

namespace GHelper.Linux.Platform.Linux;

/// <summary>
/// One Plasma panel with the geometry of the screen it is on, in Plasma's
/// logical pixels.
/// </summary>
internal record PlasmaPanel(string Location, double Thickness, bool Floating, string Hiding,
    double ScreenX, double ScreenY, double ScreenWidth, double ScreenHeight);

/// <summary>
/// Reads the panel list printed by plasmashell and works out how much of a
/// screen the panels leave free. Needs no running desktop, so it can be tested.
/// </summary>
internal static class PlasmaPanelLayout
{
    // Gap Plasma leaves between a floating panel and the screen edge.
    private const int FloatingGap = 8;

    /// <summary>
    /// Parses what "busctl --json=short ... evaluateScript" printed.
    /// Null when the text is not the expected panel list.
    /// </summary>
    internal static List<PlasmaPanel>? Parse(string busctlOutput)
    {
        try
        {
            // busctl wraps the reply like this: {"type":"s","data":["<printed text>"]}
            using var reply = JsonDocument.Parse(busctlOutput);
            string printed = reply.RootElement.GetProperty("data")[0].GetString() ?? "";

            using var json = JsonDocument.Parse(printed);
            var panels = new List<PlasmaPanel>();
            foreach (var p in json.RootElement.EnumerateArray())
            {
                panels.Add(new PlasmaPanel(
                    Location: p.GetProperty("location").GetString() ?? "",
                    Thickness: p.GetProperty("thickness").GetDouble(),
                    Floating: p.TryGetProperty("floating", out var floating) && floating.ValueKind == JsonValueKind.True,
                    Hiding: p.GetProperty("hiding").GetString() ?? "",
                    ScreenX: p.GetProperty("screenX").GetDouble(),
                    ScreenY: p.GetProperty("screenY").GetDouble(),
                    ScreenWidth: p.GetProperty("screenWidth").GetDouble(),
                    ScreenHeight: p.GetProperty("screenHeight").GetDouble()));
            }
            return panels;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The screen's bounds minus the space its panels take, in physical pixels.
    /// The bounds are given in physical pixels. Null when no panel is on this
    /// screen.
    /// </summary>
    internal static (int X, int Y, int Width, int Height)? WorkArea(
        IReadOnlyList<PlasmaPanel> panels, int screenX, int screenY, int screenWidth, int screenHeight)
    {
        bool screenHasPanels = false;
        int left = 0, top = 0, right = 0, bottom = 0;

        foreach (var panel in panels)
        {
            if (panel.ScreenWidth <= 0)
                continue;

            // Plasma reports logical pixels, Avalonia physical ones. Take the
            // ratio from the screen widths instead of screen.Scaling, which under
            // XWayland comes from Xft.dpi and need not match Plasma's scale.
            double scale = screenWidth / panel.ScreenWidth;
            bool onThisScreen = Math.Abs(panel.ScreenX * scale - screenX) < 2
                             && Math.Abs(panel.ScreenY * scale - screenY) < 2
                             && Math.Abs(panel.ScreenHeight * scale - screenHeight) < 2;
            if (!onThisScreen)
                continue;
            screenHasPanels = true;

            // Auto-hide and dodge panels are out of the way when a window needs
            // the space. Every other mode keeps the panel on screen, also
            // "windows go below", so the window must stay clear of it.
            if (panel.Hiding == "autohide" || panel.Hiding == "dodgewindows")
                continue;

            double logicalSize = panel.Thickness + (panel.Floating ? FloatingGap : 0);
            int size = (int)Math.Ceiling(logicalSize * scale);

            switch (panel.Location)
            {
                case "left":
                    left = Math.Max(left, size);
                    break;
                case "top":
                    top = Math.Max(top, size);
                    break;
                case "right":
                    right = Math.Max(right, size);
                    break;
                case "bottom":
                    bottom = Math.Max(bottom, size);
                    break;
            }
        }

        if (!screenHasPanels)
            return null;

        return (screenX + left, screenY + top,
            screenWidth - left - right, screenHeight - top - bottom);
    }
}
