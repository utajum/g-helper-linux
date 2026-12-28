using System.Globalization;
using System.Text.Json;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Display;

/// <summary>
/// GNOME Wayland backend. Uses the org.gnome.Mutter.DisplayConfig D-Bus API, as GNOME
/// Settings does, through busctl.
///
/// GetCurrentState returns [serial, monitors, logical monitors, properties]:
///   monitor          [[connector, vendor, product, serial], [mode, ...], {properties}]
///   mode             [id, width, height, refresh, preferred scale, [scales], {properties}]
///   logical monitor  [x, y, scale, transform, primary, [[connector, ...], ...], {properties}]
///
/// ApplyMonitorsConfig turns off each monitor that is not in the call.
/// </summary>
public class MutterBackend : IDisplayBackend
{
    public string Name => "mutter";
    public bool SupportsGamma => false;

    private const string Service = "org.gnome.Mutter.DisplayConfig";

    // Monitor settings that ApplyMonitorsConfig resets when the call leaves them out.
    private static readonly (string Current, string Apply)[] KeptProperties =
    [
        ("color-mode", "color-mode"),
        ("rgb-range", "rgb-range"),
        ("is-underscanning", "underscanning"),
    ];

    public int GetRefreshRate()
    {
        try
        {
            using var reply = FetchState();
            if (reply == null || FindPanel(State(reply)) is not { } panel || CurrentMode(panel) is not { } mode)
                return -1;
            return Hz(mode);
        }
        catch (Exception ex)
        {
            Helpers.Logger.WriteLine($"Mutter.GetRefreshRate failed: {ex.Message}");
            return -1;
        }
    }

    public List<int> GetAvailableRefreshRates()
    {
        try
        {
            using var reply = FetchState();
            if (reply == null || FindPanel(State(reply)) is not { } panel)
                return new List<int>();
            return ModesAtCurrentSize(panel).Select(Hz).Distinct().OrderDescending().ToList();
        }
        catch (Exception ex)
        {
            Helpers.Logger.WriteLine($"Mutter.GetAvailableRefreshRates failed: {ex.Message}");
            return new List<int>();
        }
    }

    public void SetRefreshRate(int hz)
    {
        try
        {
            using var reply = FetchState();
            if (reply == null || ApplyArgs(State(reply), hz) is not { } args)
            {
                Helpers.Logger.WriteLine("Mutter.SetRefreshRate: the laptop panel is off or not found");
                return;
            }

            var result = Call(["ApplyMonitorsConfig", "uua(iiduba(ssa{sv}))a{sv}", .. args]);
            Helpers.Logger.WriteLine($"Mutter.SetRefreshRate: {string.Join(' ', args)} {(result != null ? "OK" : "FAILED")}");
        }
        catch (Exception ex)
        {
            Helpers.Logger.WriteLine($"Mutter.SetRefreshRate failed: {ex.Message}");
        }
    }

    public void SetGamma(float r, float g, float b) { }

    public string? GetDisplayName()
    {
        using var reply = FetchState();
        return reply != null && FindPanel(State(reply)) is { } panel ? Connector(panel[0]) : null;
    }

    /// <summary>Test if Mutter answers on the session bus.</summary>
    public static bool Probe()
    {
        using var reply = FetchState();
        return reply != null;
    }

    // Internal helpers

    private static string? Call(string[] methodAndArgs) => SysfsHelper.RunCommandWithTimeout("busctl",
        ["--user", "--json=short", "call", Service, "/org/gnome/Mutter/DisplayConfig", Service, .. methodAndArgs], 5000);

    private static JsonDocument? FetchState()
    {
        string? output = Call(["GetCurrentState"]);
        return string.IsNullOrEmpty(output) ? null : JsonDocument.Parse(output);
    }

    internal static JsonElement State(JsonDocument reply) => reply.RootElement.GetProperty("data");

    private static string Connector(JsonElement spec) => spec[0].GetString()!;

    private static int Hz(JsonElement mode) => (int)Math.Round(mode[3].GetDouble());

    // busctl prints a variant as {"type":"b","data":true}.
    private static bool IsTrue(JsonElement properties, string name) =>
        properties.TryGetProperty(name, out var value) && value.GetProperty("data").GetBoolean();

    private static JsonElement? FindPanel(JsonElement state)
    {
        var monitors = state[1].EnumerateArray().ToList();
        int panel = Math.Max(0, monitors.FindIndex(m => IsTrue(m[2], "is-builtin")));
        return panel < monitors.Count ? monitors[panel] : null;
    }

    private static JsonElement? CurrentMode(JsonElement monitor)
    {
        foreach (var mode in monitor[1].EnumerateArray())
            if (IsTrue(mode[6], "is-current"))
                return mode;
        return null;
    }

    private static IEnumerable<JsonElement> ModesAtCurrentSize(JsonElement monitor) =>
        CurrentMode(monitor) is { } current
            ? monitor[1].EnumerateArray().Where(m => m[1].GetInt32() == current[1].GetInt32()
                && m[2].GetInt32() == current[2].GetInt32())
            : [];

    private static bool IsVariable(JsonElement mode) => mode[6].TryGetProperty("refresh-rate-mode", out var value)
        && value.GetProperty("data").GetString() == "variable";

    /// <summary>
    /// ApplyMonitorsConfig arguments, as busctl takes them: the current layout with the panel
    /// at the mode nearest to <paramref name="hz"/>. Null when the panel is off or not found.
    /// </summary>
    internal static List<string>? ApplyArgs(JsonElement state, int hz)
    {
        if (FindPanel(state) is not { } panel || CurrentMode(panel) is not { } current)
            return null;

        var target = ModesAtCurrentSize(panel)
            .OrderBy(m => Math.Abs(m[3].GetDouble() - hz))
            .ThenBy(m => IsVariable(m) != IsVariable(current))
            .First();

        // Method 1 is temporary: 2 asks the user to confirm.
        var args = new List<string> { state[0].GetRawText(), "1", Count(state[2]) };
        foreach (var logical in state[2].EnumerateArray())
        {
            // x, y, scale, transform, primary
            for (int i = 0; i < 5; i++)
                args.Add(logical[i].GetRawText());

            args.Add(Count(logical[5]));
            foreach (var spec in logical[5].EnumerateArray())
            {
                var monitor = state[1].EnumerateArray().First(m => Connector(m[0]) == Connector(spec));
                var mode = Connector(spec) == Connector(panel[0]) ? target : CurrentMode(monitor)!.Value;
                args.Add(Connector(spec));
                args.Add(mode[0].GetString()!);
                AddProperties(args, monitor[2], KeptProperties);
            }
        }
        AddProperties(args, state[3], IsTrue(state[3], "supports-changing-layout-mode") ? [("layout-mode", "layout-mode")] : []);
        return args;
    }

    private static string Count(JsonElement array) => array.GetArrayLength().ToString(CultureInfo.InvariantCulture);

    private static void AddProperties(List<string> args, JsonElement properties, (string Current, string Apply)[] names)
    {
        var kept = names.Where(n => properties.TryGetProperty(n.Current, out _)).ToList();
        args.Add(kept.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var (name, apply) in kept)
        {
            var value = properties.GetProperty(name);
            args.AddRange([apply, value.GetProperty("type").GetString()!, value.GetProperty("data").GetRawText()]);
        }
    }
}
