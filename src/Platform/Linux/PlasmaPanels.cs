using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using GHelper.Linux.Helpers;

namespace GHelper.Linux.Platform.Linux;

/// <summary>
/// Work area of a screen on KDE Plasma, from plasmashell's own panel list.
/// Under XWayland the X11 work area (_NET_WORKAREA, behind Screen.WorkingArea)
/// is one rectangle for all monitors, so it can't describe panels on edges
/// shared between monitors.
///
/// plasmashell is asked on a background thread and the answer is kept, so
/// placing a window never waits for it.
/// </summary>
internal static class PlasmaPanels
{
    private const int QueryTimeoutMs = 2000;

    // Plasma desktop script: dumps each panel's raw settings as JSON.
    //
    // The filter has to run inside the script. Plasma keeps panels of screens
    // that are no longer connected, and reading height or hiding from
    // such a panel crashes plasmashell (it looks up the config of a screen that
    // does not exist). "screen" and "location" are safe to read on any panel.
    private const string Script =
        "print(JSON.stringify(panels()" +
        ".filter(function (p) { return p.screen >= 0 && p.screen < screenCount; })" +
        ".map(function (p) {" +
        " var g = screenGeometry(p.screen);" +
        " return { location: p.location, thickness: p.height, hiding: p.hiding," +
        " screenX: g.x, screenY: g.y, screenWidth: g.width, screenHeight: g.height };" +
        " })))";

    // Result of the last query that got an answer. Null until then and when
    // not on KDE.
    private static volatile List<PlasmaPanel>? _panels;

    private static readonly object RefreshLock = new();
    private static bool _refreshRunning;
    private static bool _refreshAgain;

    /// <summary>Raised on a background thread when the panel list has changed.</summary>
    private static event Action? Changed;

    private static bool IsKde()
    {
        var desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "";
        return desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Asks plasmashell for its panels in the background. Returns at once and
    /// does nothing on other desktops.
    /// </summary>
    internal static void Refresh()
    {
        if (!IsKde())
            return;

        lock (RefreshLock)
        {
            // Requests that come in while a query runs share one more query
            // after it, instead of starting one each.
            if (_refreshRunning)
            {
                _refreshAgain = true;
                return;
            }
            _refreshRunning = true;
        }
        Task.Run(RunRefresh);
    }

    private static void RunRefresh()
    {
        bool again = true;
        while (again)
        {
            // Whatever goes wrong here must not leave _refreshRunning set, or
            // every later refresh would be dropped.
            try
            {
                QueryAndStore();
            }
            catch (Exception ex)
            {
                Logger.WriteLine($"PlasmaPanels: refresh failed ({ex.Message})");
            }

            lock (RefreshLock)
            {
                again = _refreshAgain;
                _refreshAgain = false;
                if (!again)
                    _refreshRunning = false;
            }
        }
    }

    private static void QueryAndStore()
    {
        // A failed query (plasmashell restarting, timeout) keeps the last good
        // answer.
        var panels = Query();
        if (panels == null)
            return;

        var previous = _panels;
        _panels = panels;
        if (previous == null || !previous.SequenceEqual(panels))
        {
            Logger.WriteLine($"PlasmaPanels: {panels.Count} panel(s) on connected screens");
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Keeps the panel list current for a window that gets placed with
    /// <see cref="GetWorkArea"/>. Asks again when the screens change and when
    /// the window is shown or hidden. A show uses the answer it already has;
    /// when a different answer comes in while the window is visible,
    /// <paramref name="placeAgain"/> runs on the UI thread.
    /// </summary>
    internal static void Watch(Window window, Action placeAgain)
    {
        if (!IsKde())
            return;

        window.Screens.Changed += (_, _) => Refresh();
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty)
                Refresh();
        };

        // Loaded priority: after a show the window's size is only known once
        // it has been rendered.
        Action onChanged = () => Dispatcher.UIThread.Post(() =>
        {
            if (window.IsVisible)
                placeAgain();
        }, DispatcherPriority.Loaded);
        Changed += onChanged;
        window.Closed += (_, _) => Changed -= onChanged;
    }

    /// <summary>
    /// The screen's bounds minus the space its Plasma panels take, in physical
    /// pixels. Null when not on KDE, when plasmashell has not answered yet, or
    /// when no panel can be matched to this screen.
    /// </summary>
    internal static PixelRect? GetWorkArea(Screen screen)
    {
        var panels = _panels;
        if (panels == null)
            return null;

        var bounds = screen.Bounds;
        var area = PlasmaPanelLayout.WorkArea(panels, bounds.X, bounds.Y, bounds.Width, bounds.Height);
        if (area == null)
            return null;

        return new PixelRect(area.Value.X, area.Value.Y, area.Value.Width, area.Value.Height);
    }

    /// <summary>All Plasma panels on connected screens. Null when the query fails.</summary>
    private static List<PlasmaPanel>? Query()
    {
        string? output = SysfsHelper.RunCommandWithTimeout("busctl",
            ["--user", "--json=short", "call", "org.kde.plasmashell", "/PlasmaShell",
             "org.kde.PlasmaShell", "evaluateScript", "s", Script],
            QueryTimeoutMs);
        if (string.IsNullOrWhiteSpace(output))
            return null;

        var panels = PlasmaPanelLayout.Parse(output);
        if (panels == null)
            Logger.WriteLine("PlasmaPanels: could not read the answer from plasmashell");
        return panels;
    }
}
