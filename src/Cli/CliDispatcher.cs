using System.Globalization;
using System.Text;
using GHelper.Linux.Gpu;

namespace GHelper.Linux.Cli;

/// <summary>
/// Runs a parsed call against the app: each command goes to the handler in
/// its <see cref="CommandLine.Options"/> row. The handlers read the value,
/// call the <see cref="ICliTarget"/>, and write the text for the terminal.
/// A call stops at the first command that does not succeed.
/// </summary>
public static class CliDispatcher
{
    private static readonly (string Name, int Id)[] BuiltInModes = [("silent", 2), ("balanced", 0), ("turbo", 1)];

    /// <summary>The arguments of a call from the command socket: parse and run.</summary>
    public static CliReply Handle(IReadOnlyList<string> args, ICliTarget t)
    {
        var parsed = CommandLine.Parse(args);
        return parsed.Error != null ? Usage(parsed.Error + "\n")
            : parsed.Call == null ? Ok("")
            : Run(parsed.Call, t);
    }

    public static CliReply Run(CliCall call, ICliTarget t)
    {
        var text = new StringBuilder();
        foreach (var r in call.Requests)
        {
            CliReply reply;
            try
            {
                reply = CommandLine.Find(r.Option)?.Run is { } run
                    ? run(new CliValue(r.Value ?? "", call.Force), t)
                    : Usage($"unknown option: {r.Option}");
            }
            catch (Exception ex)
            {
                reply = new CliReply(CliExit.Failed, $"{r.Option}: {ex.Message}");
            }
            if (reply.Text.Length > 0)
                text.AppendLine(reply.Text);
            if (reply.Exit != CliExit.Ok)
                return new CliReply(reply.Exit, text.ToString());
        }
        return new CliReply(CliExit.Ok, text.ToString());
    }

    private static CliReply Ok(string text) => new(CliExit.Ok, text);
    private static CliReply Usage(string text) => new(CliExit.Usage, text);
    /// <summary>The choices for a "list" value, one per line; "*" marks the current one.</summary>
    private static CliReply List(IEnumerable<(string Text, bool Current)> items) =>
        Ok(string.Join("\n", items.Select(i => (i.Current ? "* " : "  ") + i.Text)));

    private static CliReply Unsupported(string what) => new(CliExit.Unsupported, $"This laptop has no {what} control.");

    internal static CliReply Do(Action action)
    {
        action();
        return Ok("");
    }

    private static string ModeName(int id, ICliTarget t) =>
        t.Modes.FirstOrDefault(m => m.Id == id).Name ?? id.ToString(CultureInfo.InvariantCulture);

    internal static CliReply Mode(CliValue a, ICliTarget t)
    {
        string v = a.Text, raw = a.Raw;
        var modes = t.Modes;
        if (v == "list")
        {
            int mode = t.Mode;
            return List(modes.Select(m => ($"{ModeId(m.Id),-9} {m.Name}", m.Id == mode)));
        }

        int target;
        if (v is "next" or "prev")
            target = GHelper.Linux.Mode.Modes.Step(modes.Select(m => m.Id).ToList(), t.Mode, v == "prev");
        else if (Array.FindIndex(BuiltInModes, m => m.Name == v) is int builtIn && builtIn >= 0)
            target = BuiltInModes[builtIn].Id;
        else if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && modes.Any(m => m.Id == id))
            target = id;
        else if (modes.Where(m => string.Equals(m.Name, raw.Trim(), StringComparison.OrdinalIgnoreCase)).ToList() is { Count: 1 } named)
            target = named[0].Id;
        else
            return Usage($"unknown mode: {raw}. Run --mode list.");

        t.SetMode(target);
        return Ok($"Mode: {ModeName(target, t)}");
    }

    // Built-in modes go by their English name; custom modes by number.
    private static string ModeId(int id) =>
        Array.Find(BuiltInModes, b => b.Id == id).Name ?? id.ToString(CultureInfo.InvariantCulture);

    private static readonly GpuMode[] GpuModes = [GpuMode.Eco, GpuMode.Standard, GpuMode.Optimized, GpuMode.Ultimate];

    internal static CliReply Gpu(CliValue a, ICliTarget t)
    {
        string v = a.Text;
        bool force = a.Force;
        if (t.Gpu is not GpuMode current)
            return Unsupported("GPU mode");
        if (v == "list")
            return List(GpuModes.Select(m => (m.ToString().ToLowerInvariant(), m == current)));
        var mode = Array.Find(GpuModes, m => m.ToString().ToLowerInvariant() == v);
        if (mode.ToString().ToLowerInvariant() != v)
            return Usage($"unknown GPU mode: {v}. Run --gpu list.");

        string name = mode.ToString();
        var result = t.SwitchGpu(mode);
        if (result == GpuSwitchResult.DriverBlocking)
        {
            // Apps keep the dGPU busy. Close them only when asked, and only
            // when this session can release the driver.
            string apps = string.Join(", ", t.GpuApps());
            if (!force)
                return new(CliExit.Blocked,
                    $"Apps use the dGPU: {apps}. Close them, or run again with {CommandLine.Force} to close them.");
            if (!t.CanCloseGpuApps)
                return new(CliExit.Blocked,
                    $"Apps use the dGPU: {apps}. G-Helper cannot close them in this session; close them yourself or reboot.");
            (result, var survivors) = t.CloseGpuAppsAndSwitch(mode);
            if (result == GpuSwitchResult.DriverBlocking)
                return new(CliExit.Blocked, $"These apps did not close: {string.Join(", ", survivors)}.");
        }
        return result switch
        {
            GpuSwitchResult.Applied => Ok($"GPU mode: {name}"),
            GpuSwitchResult.AlreadySet => Ok($"GPU mode is already {name}"),
            GpuSwitchResult.RebootRequired or GpuSwitchResult.Deferred => Ok($"GPU mode {name} applies after a reboot"),
            GpuSwitchResult.EcoBlocked => new(CliExit.Blocked,
                "Eco is blocked until a reboot: the dGPU drives the screen (Ultimate)."),
            GpuSwitchResult.DgpuReenableFailed => new(CliExit.Failed,
                "The dGPU did not come back. Reboot to finish the switch."),
            _ => new(CliExit.Failed, $"GPU mode {name} failed."),
        };
    }

    internal static CliReply Charge(CliValue a, ICliTarget t)
    {
        string v = a.Text;
        if (t.ChargeLimit is not int limit)
            return Unsupported("charge limit");
        if (v == "list")
            return Ok($"{limit}%");
        // The range of BatteryControl.SetBatteryChargeLimit and the battery slider.
        if (!int.TryParse(v.TrimEnd('%'), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) || p < 40 || p > 100)
            return Usage($"charge limit must be 40-100: {v}");
        return Ok($"Charge limit: {t.SetChargeLimit(p)}%");
    }

    internal static CliReply ChargeFull(CliValue a, ICliTarget t)
    {
        string v = a.Text;
        if (t.ChargeLimit == null)
            return Unsupported("charge limit");
        if (OnOff(v, t.ChargeFull) is not bool on)
            return Usage($"{CommandLine.ChargeFull} takes on or off: {v}");
        t.SetChargeFull(on);
        return Ok($"Charge to 100% once: {(on ? "on" : "off")}");
    }

    internal static CliReply Refresh(CliValue a, ICliTarget t)
    {
        string v = a.Text;
        var rates = t.RefreshRates.OrderBy(r => r).ToList();
        if (rates.Count < 2)
            return Unsupported("refresh rate");
        if (v == "list")
        {
            bool auto = t.RefreshAuto;
            int rate = t.RefreshRate;
            return List(rates.Select(r => (r.ToString(CultureInfo.InvariantCulture), !auto && r == rate)).Prepend(("auto", auto)));
        }
        if (v == "auto")
        {
            t.SetRefreshAuto();
            return Ok("Refresh rate: auto");
        }
        // Low is 60 Hz when the panel has it, as the 60Hz button and auto on battery.
        int low = rates.Contains(60) ? 60 : rates[0];
        int hz;
        if (v == "low")
            hz = low;
        else if (v == "high")
            hz = rates[^1];
        else if (v == "toggle")
            hz = t.RefreshRate == rates[^1] ? low : rates[^1];
        else if (int.TryParse(v.Replace("hz", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && rates.Contains(n))
            hz = n;
        else
            return Usage($"unknown refresh rate: {v}. Run --refresh list.");
        t.SetRefreshRate(hz);
        return Ok($"Refresh rate: {hz} Hz");
    }

    internal static CliReply Overdrive(CliValue a, ICliTarget t)
    {
        string v = a.Text;
        if (t.Overdrive is not bool current)
            return Unsupported("panel overdrive");
        if (OnOff(v, current) is not bool on)
            return Usage($"{CommandLine.Overdrive} takes on, off or toggle: {v}");
        t.SetOverdrive(on);
        return Ok($"Overdrive: {(on ? "on" : "off")}");
    }

    internal static CliReply MiniLed(CliValue a, ICliTarget t)
    {
        string v = a.Text;
        if (!t.HasMiniLed)
            return Unsupported("MiniLED");
        if (v != "next")
            return Usage($"{CommandLine.MiniLed} takes next: {v}");
        int mode = t.CycleMiniLed();
        return mode < 0 ? new(CliExit.Failed, "The MiniLED mode did not change.") : Ok($"MiniLED mode: {mode}");
    }

    internal static CliReply Keyboard(CliValue a, ICliTarget t)
    {
        string v = a.Text;
        if (t.Keyboard is not int level)
            return Unsupported("keyboard backlight");
        int max = t.KeyboardMax;
        if (v == "list")
            return List(Enumerable.Range(0, max + 1).Select(n => (n.ToString(CultureInfo.InvariantCulture), n == level)));
        int target;
        if (v == "up")
            target = Math.Min(level + 1, max);
        else if (v == "down")
            target = Math.Max(level - 1, 0);
        else if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out target) || target < 0 || target > max)
            return Usage($"keyboard brightness must be up, down or 0-{max}: {v}");
        t.SetKeyboard(target);
        return Ok($"Keyboard brightness: {target}/{max}");
    }

    internal static CliReply Aura(CliValue a, ICliTarget t)
    {
        string v = a.Text;
        var modes = t.AuraModes;
        if (modes.Count == 0)
            return Unsupported("keyboard lighting");
        if (v is "next" or "prev")
        {
            int idx = Math.Max(0, modes.ToList().IndexOf(t.Aura ?? ""));
            v = modes[(idx + (v == "next" ? 1 : -1) + modes.Count) % modes.Count];
        }
        return Pick(v, modes, "lighting mode", m => t.SetAura(m), m => $"Lighting: {m}", t.Aura);
    }

    internal static CliReply RunAction(CliValue a, ICliTarget t) =>
        Pick(a.Text, t.Actions, "action", t.RunAction, x => $"Action: {x}");

    internal static CliReply OpenWindow(CliValue a, ICliTarget t) =>
        Pick(a.Text, t.Windows, "window", t.Open, _ => "");

    private static CliReply Pick(string v, IReadOnlyList<string> choices, string what,
        Action<string> run, Func<string, string> done, string? current = null)
    {
        if (choices.Count == 0)
            return Unsupported(what);
        if (v == "list")
            return List(choices.Select(c => (c, c == current)));
        if (!choices.Contains(v))
            return Usage($"unknown {what}: {v}. Run with list.");
        run(v);
        return Ok(done(v));
    }

    private static bool? OnOff(string v, bool current) => v switch
    {
        "on" or "1" or "true" => true,
        "off" or "0" or "false" => false,
        "toggle" => !current,
        _ => null,
    };

    internal static CliReply Status(CliValue _, ICliTarget t) => Ok(StatusText(t));

    private static string StatusText(ICliTarget t)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Mode: {ModeName(t.Mode, t)} ({ModeId(t.Mode)})");
        if (t.Gpu is GpuMode gpu)
            sb.AppendLine($"GPU mode: {gpu}");
        if (t.ChargeLimit is int limit)
            sb.AppendLine($"Charge limit: {limit}%{(t.ChargeFull ? ", charging to 100% once" : "")}");
        if (t.RefreshRates.Count >= 2)
            sb.AppendLine($"Refresh rate: {t.RefreshRate} Hz{(t.RefreshAuto ? " (auto)" : "")}");
        if (t.Overdrive is bool od)
            sb.AppendLine($"Overdrive: {(od ? "on" : "off")}");
        if (t.Keyboard is int kbd)
            sb.AppendLine($"Keyboard brightness: {kbd}/{t.KeyboardMax}");
        if (t.Aura is string aura)
            sb.AppendLine($"Lighting: {aura}");
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>"AuraColorCycle" and "Color Cycle" become "color-cycle".</summary>
    public static string Slug(string name)
    {
        if (name.StartsWith("Aura", StringComparison.Ordinal) && name.Length > 4 && char.IsUpper(name[4]))
            name = name[4..];
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (!char.IsLetterOrDigit(c))
            {
                if (sb.Length > 0 && sb[^1] != '-')
                    sb.Append('-');
                continue;
            }
            if (char.IsUpper(c) && i > 0 && char.IsLower(name[i - 1]) && sb[^1] != '-')
                sb.Append('-');
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString().Trim('-');
    }
}
