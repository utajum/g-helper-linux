namespace GHelper.Linux.Platform.Linux;

/// <summary>
/// AMD Ryzen SMU power/temp/current tuning via the upstream ryzenadj CLI
/// (FlyGoat/RyzenAdj, bundled static build; nixpkgs package on NixOS).
/// Invoked elevated (sudo NOPASSWD rule installed by the app). Usage model
/// mirrors Ryzen Controller and Universal x86 Tuning Utility:
///   - current limits are read from one `ryzenadj -i` table
///   - all pending values are applied in one batched invocation
///   - values are clamped to Ryzen Controller's per-option bounds
///   - applied values persist in config and re-apply at app start
/// Separate from RyzenSmu.cs, which drives the Curve Optimizer through the
/// ryzen_smu kernel driver.
/// </summary>
public sealed class RyzenPower
{
    // GZ302EA uses a single manual MP1 transaction. Even ryzenadj -i
    // sends mailbox test messages, so do not probe it on this model.
    public static bool ManualZ13 => Helpers.AppConfig.ContainsModel("GZ302EA");

    private HashSet<string>? _supported;
    private Dictionary<string, float>? _limits;
    private bool _probed;

    internal static RyzenPower Shared { get; } = new((args, interactive) =>
        SysfsHelper.RunSudoOrPkexecRaw(SysfsHelper.RyzenadjPath, args, allowPkexec: interactive));

    private readonly Func<string[], bool, (string Stdout, string Stderr, int ExitCode)> _run;
    internal RyzenPower(Func<string[], bool, (string, string, int)> run) => _run = run;

    internal object SmuLock { get; } = new();
    internal bool TimedOut { get; private set; }

    // Share this lock with the iGPU helper so its query/write/query sequence
    // cannot overlap this process's own RyzenAdj probe or power changes.
    internal static T WithSmuLock<T>(Func<T> operation)
    {
        lock (Shared.SmuLock)
            return operation();
    }

    // Params ryzenadj reported as unsupported on this family/SMU. Learned
    // from apply output; survives re-probes so rejected params stay hidden.
    private readonly HashSet<string> _confirmedUnsupported = new();

    /// <summary>CPU family reported by ryzenadj (e.g. "Hawk Point").</summary>
    public string? Family { get; private set; }

    /// <summary>Params settable but absent from the -i table, so they cannot
    /// be probed by reading. ryzenadj reports per-arg errors on apply.</summary>
    private static readonly string[] UnprobeableParams = ["min-gfxclk", "max-gfxclk"];

    /// <summary>Families whose SMU accepts the gfxclk pair (ryzenadj
    /// set_min/max_gfxclk_freq); every newer APU rejects it (#191).</summary>
    private static readonly string[] GfxClkFamilies = ["Raven", "Picasso", "Dali", "Lucienne"];

    /// <summary>
    /// Sane slider defaults for params the PM table reports as 0/nan,
    /// taken from Ryzen Controller's option definitions (display units).
    /// </summary>
    public static readonly Dictionary<string, float> Defaults = new()
    {
        ["stapm-limit"] = 25,     // W
        ["fast-limit"] = 25,      // W
        ["slow-limit"] = 10,      // W
        ["apu-slow-limit"] = 25,  // W
        ["stapm-time"] = 900,     // s
        ["slow-time"] = 60,       // s
        ["tctl-temp"] = 85,       // C
        ["apu-skin-temp"] = 45,   // C
        ["dgpu-skin-temp"] = 45,  // C
        ["vrm-current"] = 45,     // A
        ["vrmsoc-current"] = 45,  // A
        ["vrmmax-current"] = 45,  // A
        ["vrmsocmax-current"] = 45, // A
        ["min-gfxclk"] = 400,     // MHz
        ["max-gfxclk"] = 2200,    // MHz
    };

    /// <summary>
    /// Per-param bounds in display units, from Ryzen Controller's option
    /// definitions (skin temps from UXTU presets; not defined in RC).
    /// Power limits go to 250 W, the asus-wmi PPT maximum, as Strix Halo
    /// runs above 100 W.
    /// </summary>
    public static readonly Dictionary<string, (float Min, float Max)> Bounds = new()
    {
        ["stapm-limit"] = (3, 250),
        ["fast-limit"] = (3, 250),
        ["slow-limit"] = (3, 250),
        ["apu-slow-limit"] = (3, 250),
        ["stapm-time"] = (1, 3600),
        ["slow-time"] = (1, 1000),
        ["tctl-temp"] = (50, 105),
        ["apu-skin-temp"] = (40, 100),
        ["dgpu-skin-temp"] = (40, 100),
        ["vrm-current"] = (20, 150),
        ["vrmsoc-current"] = (20, 150),
        ["vrmmax-current"] = (20, 150),
        ["vrmsocmax-current"] = (20, 150),
        ["min-gfxclk"] = (400, 2200),
        ["max-gfxclk"] = (400, 2200),
    };

    /// <summary>Clamp a display-unit value to the Ryzen Controller bounds.</summary>
    public static float Clamp(string param, float value)
        => Bounds.TryGetValue(param, out var b) ? Math.Clamp(value, b.Min, b.Max) : value;

    /// <summary>True when this machine has an AMD Ryzen (or Valve custom) APU
    /// vendor/model. Cheap /proc/cpuinfo check used to gate installing and
    /// advertising the ryzenadj binary; actual SMU support is probed later.</summary>
    public static bool IsRyzenCpu { get; } = DetectRyzenCpu();

    private static bool DetectRyzenCpu()
    {
        try
        {
            bool amd = false;
            foreach (var line in File.ReadLines(SysfsHelper.HostPath("/proc/cpuinfo")))
            {
                if (line.StartsWith("vendor_id", StringComparison.Ordinal))
                    amd = line.Contains("AuthenticAMD", StringComparison.Ordinal);
                else if (amd && line.StartsWith("model name", StringComparison.Ordinal))
                    return line.Contains("Ryzen", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("Custom APU", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { }
        return false;
    }

    /// <summary>True when a temp limit is saved on a CPU family whose firmware
    /// resets it under load (upstream g-helper IsReapplyTempRequired).</summary>
    public static bool NeedsTempReapply => IsTempResetFamily && SavedValue("tctl-temp") != null;

    // Renoir, Lucienne, Van Gogh, Mendocino, Cezanne, Rembrandt, Phoenix, Hawk Point (CPUID as in RyzenAdj lib/cpuid.c).
    private static bool IsTempResetFamily { get; } = DetectTempResetFamily();

    private static bool DetectTempResetFamily()
    {
        try
        {
            int family = 0;
            foreach (var line in File.ReadLines("/proc/cpuinfo"))
            {
                var kv = line.Split(':', 2, StringSplitOptions.TrimEntries);
                if (kv.Length < 2)
                    continue;
                if (kv[0] == "cpu family")
                    family = int.Parse(kv[1]);
                else if (kv[0] == "model")
                {
                    int model = int.Parse(kv[1]);
                    return family == 0x17
                        ? model is 96 or 104 or 144 or 145 or 160
                        : family == 0x19 && model is 80 or 64 or 68 or 116 or 120 or 117;
                }
            }
        }
        catch { }
        return false;
    }

    // A reader during a probe waits for its result instead of reading null.
    public HashSet<string>? SupportedParams
    {
        get
        {
            lock (SmuLock)
                return _probed ? _supported : ProbeLocked();
        }
    }

    public bool Available => SupportedParams is { Count: > 0 };

    public bool IsSupported(string param)
        => SupportedParams?.Contains(param) == true;

    /// <summary>Log to the app log and to the systemd journal (tag
    /// "ryzenadj", like gpu-helper's syslog trail) so privileged SMU
    /// actions are auditable via journalctl -t ryzenadj.</summary>
    private static void Log(string msg)
    {
        Helpers.Logger.WriteLine("RyzenPower: " + msg);
        try
        { SysfsHelper.RunCommandWithTimeout("logger", new[] { "-t", "ryzenadj", msg }, 2000); }
        catch { }
    }

    /// <summary>
    /// Run `ryzenadj -i` and parse the PM table. Fills the supported-param
    /// set and the current limit values in one pass. Non-interactive: never
    /// pops an auth dialog (broken sudoers must not loop prompts).
    /// </summary>
    public HashSet<string>? Probe()
    {
        lock (SmuLock)
            return ProbeLocked();
    }

    private HashSet<string>? ProbeLocked()
    {
        if (ManualZ13)
            return null;
        _probed = true;
        _supported = null;
        _limits = null;
        if (!IsRyzenCpu || TimedOut)
            return null;
        try
        {
            var (stdout, _, exitCode) = RunRyzenadj(["-i"], allowPkexec: false);
            if (exitCode != 0 || string.IsNullOrEmpty(stdout))
                return null;

            var supported = new HashSet<string>();
            var limits = new Dictionary<string, float>();
            foreach (var line in stdout.Split('\n'))
            {
                if (line.StartsWith("CPU Family:", StringComparison.Ordinal))
                {
                    Family = line["CPU Family:".Length..].Trim();
                    continue;
                }
                // Table rows: | STAPM LIMIT | 45.000 | stapm-limit |
                if (!line.StartsWith("|", StringComparison.Ordinal))
                    continue;
                var cells = line.Split('|', StringSplitOptions.TrimEntries);
                // Split yields: "", name, value, param, ""
                if (cells.Length < 5)
                    continue;
                string param = cells[3];
                if (param.Length == 0
                    || !param.Any(char.IsAsciiLetterLower)
                    || !param.All(c => char.IsAsciiLetterLower(c) || c == '-'))
                    continue; // header, |---| separator, VALUE rows, "power-saving /"
                if (param == "max-performance" || param == "power-saving")
                    continue; // CCLK setpoint pseudo rows, not sliders
                if (_confirmedUnsupported.Contains(param))
                    continue;
                supported.Add(param);
                if (float.TryParse(cells[2],
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float val) && val > 0)
                    limits[param] = val;
            }

            if (supported.Count > 0)
            {
                // Settable on old APUs but absent from the -i table; apply
                // output confirms/denies them per family.
                if (Family != null && GfxClkFamilies.Contains(Family))
                    foreach (var p in UnprobeableParams)
                        if (!_confirmedUnsupported.Contains(p))
                            supported.Add(p);
                _supported = supported;
                _limits = limits;
                SnapshotStock(limits);
                Log($"probe: family={Family} supported={string.Join(",", supported)}");
            }
        }
        catch (Exception ex)
        {
            Helpers.Logger.WriteLine("RyzenPower: probe failed", ex);
            _supported = null;
        }
        return _supported;
    }

    // Stock limits snapshot. The first probe of each boot sees the BIOS
    // values (the app's own re-apply runs after that probe), so record them
    // for the Reset button. Boot id gates re-snapshots within a session.

    private static string StockKey(string param) => "ryzen_stock_" + param.Replace('-', '_');

    /// <summary>Stock (boot-time) display value for a param, or null.</summary>
    public static int? StockValue(string param)
    {
        int v = Helpers.AppConfig.Get(StockKey(param));
        return v < 0 ? null : v;
    }

    private static void SnapshotStock(Dictionary<string, float> limits)
    {
        try
        {
            string bootId = File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim();
            if (Helpers.AppConfig.GetString("ryzen_stock_boot_id") == bootId)
                return;
            foreach (var (param, val) in limits)
                Helpers.AppConfig.Set(StockKey(param), (int)Math.Round(val));
            Helpers.AppConfig.Set("ryzen_stock_boot_id", bootId);
            Log("stock limits captured: " + string.Join(" ",
                limits.Select(kv => $"{kv.Key}={kv.Value:0}")));
        }
        catch { }
    }

    /// <summary>Current limits from the last probe (display units: W/A/C/s).
    /// Re-probes if never probed.</summary>
    public Dictionary<string, float>? ReadInfo()
    {
        lock (SmuLock)
        {
            if (!_probed)
                ProbeLocked();
            return _limits;
        }
    }

    /// <summary>Force the next SupportedParams/ReadInfo to re-run ryzenadj -i.</summary>
    private void Invalidate() => _probed = false;

    private (string Stdout, string Stderr, int ExitCode) RunRyzenadj(string[] args, bool allowPkexec)
    {
        var result = _run(args, allowPkexec);
        if (result.ExitCode == -1 && result.Stderr == "timeout")
        {
            TimedOut = true;
            _supported = null;
            _limits = null;
            Log("ryzenadj did not answer, no more SMU calls until restart");
        }
        return result;
    }

    /// <summary>
    /// Apply a batch of settings in ONE ryzenadj invocation (raw units:
    /// mW/mA for power and current, plain for temp/time/clock). Params the
    /// SMU reports as unsupported are dropped and the rest is re-applied,
    /// so one bad param cannot block the batch. Transient SMU rejections
    /// are retried (Ryzen Controller behavior). Returns true when every
    /// remaining arg was accepted.
    /// </summary>
    public bool Apply(IReadOnlyCollection<(string Param, int Raw)> settings, bool interactive = true, bool quiet = false)
    {
        lock (SmuLock)
            return ApplyLocked(settings, interactive, quiet);
    }

    private bool ApplyLocked(IReadOnlyCollection<(string Param, int Raw)> settings, bool interactive, bool quiet)
    {
        if (ManualZ13)
            return false;
        var pending = settings
            .Where(s => !_confirmedUnsupported.Contains(s.Param))
            .ToList();
        if (pending.Count == 0 || TimedOut)
            return false;

        // Attempt budget covers unsupported-strip reruns + transient retries.
        for (int attempt = 1; attempt <= 4; attempt++)
        {
            var args = pending.Select(s => $"--{s.Param}={s.Raw}").ToArray();
            var (stdout, stderr, exitCode) = RunRyzenadj(args, allowPkexec: interactive);

            if (exitCode == 0)
            {
                if (!quiet)
                    Log($"applied {string.Join(" ", args)}");
                return true;
            }

            bool transient = false;
            bool stripped = false;
            foreach (var line in stdout.Split('\n'))
            {
                // "set_max_gfxclk_freq is not supported on this family" or
                // "... on this SMU": permanent, drop and re-apply the rest.
                // "set_X is rejected by SMU": transient, retry helps.
                // The token is the internal setter name, which may carry a
                // suffix over the CLI param (max_gfxclk_freq vs max-gfxclk,
                // apu_skin_temp_limit vs apu-skin-temp): prefix-match it
                // against the batch.
                if (!line.StartsWith("set_", StringComparison.Ordinal))
                    continue;
                if (line.Contains("is not supported", StringComparison.Ordinal))
                {
                    int end = line.IndexOf(' ');
                    if (end <= 4)
                        continue;
                    string token = line[4..end].Replace('_', '-');
                    var hit = pending.FirstOrDefault(s =>
                        token == s.Param
                        || token.StartsWith(s.Param + "-", StringComparison.Ordinal));
                    if (hit.Param != null)
                    {
                        _confirmedUnsupported.Add(hit.Param);
                        _supported = _supported?.Where(p => p != hit.Param).ToHashSet();
                        pending.Remove(hit);
                        stripped = true;
                        Log($"{line.Trim()} (dropped {hit.Param})");
                    }
                }
                else if (line.Contains("rejected by SMU", StringComparison.Ordinal))
                {
                    transient = true;
                    Log($"{line.Trim()} (attempt {attempt})");
                }
            }

            if (pending.Count == 0)
            {
                Log("no supported params left in batch");
                return false;
            }
            if (!stripped && !transient)
            {
                Log($"apply failed exit={exitCode} stderr={stderr.Trim()}");
                return false;
            }
        }
        Log("apply gave up after 4 attempts");
        return false;
    }

    /// <summary>Set a single parameter. Value is raw (mW for power, mA for
    /// current, C/s/MHz plain).</summary>
    public bool Set(string param, int value)
        => Apply([(param, value)]);

    // Config persistence (display units). Mirrors Ryzen Controller's
    // apply-on-start preset / UXTU's ApplyOnStart command string.

    private static string ConfigKey(string param) => "ryzen_" + param.Replace('-', '_');

    /// <summary>Saved display-unit value for a param, or null.</summary>
    public static int? SavedValue(string param)
    {
        int v = Helpers.AppConfig.Get(ConfigKey(param));
        return v < 0 ? null : v;
    }

    public static void SaveValue(string param, int displayValue)
        => Helpers.AppConfig.Set(ConfigKey(param), displayValue);

    // Old profiles can contain 45 A placeholders for unreadable currents.
    private static bool UnknownCurrent(string param, IReadOnlyDictionary<string, float>? live)
        => param.EndsWith("-current", StringComparison.Ordinal) && live?.ContainsKey(param) != true;

    // RyzenAdj time readings can vary without a change to the limits.
    private static bool IsTimeLimit(string param) => param is "stapm-time" or "slow-time";

    /// <summary>True when the panel has a row for this limit. A current that
    /// ryzenadj cannot read has no stock value for Reset, so it has no row.</summary>
    internal bool IsOffered(string param)
    {
        lock (SmuLock)
            return IsSupported(param) && !UnknownCurrent(param, _limits);
    }

    /// <summary>Write and save the rows that are on (display units). A row
    /// that is off (null) is not written and its saved value is forgotten.</summary>
    internal bool ApplyPanel(IEnumerable<(string Param, int? Value)> rows)
    {
        lock (SmuLock)
        {
            var batch = new List<(string Param, int Raw)>();
            foreach (var (param, value) in rows)
            {
                if (!IsOffered(param))
                    continue;
                if (value is int on)
                    batch.Add((param, (int)Clamp(param, on) * RawScale(param)));
                else
                    Helpers.AppConfig.Set(ConfigKey(param), -1);
            }
            if (!ApplyLocked(batch, interactive: true, quiet: false))
                return false;
            foreach (var (param, raw) in batch)
                if (IsSupported(param))
                    SaveValue(param, raw / RawScale(param));
            return true;
        }
    }

    /// <summary>Raw multiplier for a param (display -> mW/mA).</summary>
    public static int RawScale(string param)
        => param.EndsWith("-limit", StringComparison.Ordinal)
        || param.EndsWith("-current", StringComparison.Ordinal)
            ? 1000 : 1;

    /// <summary>
    /// Re-apply saved values at app start (one batch, non-interactive so a
    /// broken sudoers cannot spawn an auth prompt loop). No-op when nothing
    /// was saved or the CPU is not a Ryzen APU.
    /// </summary>
    public void ApplySavedOnStart()
    {
        lock (SmuLock)
            ApplySavedLocked();
    }

    private void ApplySavedLocked()
    {
        if (ManualZ13 || !IsRyzenCpu)
            return;
        var batch = new List<(string Param, int Raw)>();
        foreach (var param in Defaults.Keys)
        {
            int? saved = SavedValue(param);
            if (saved == null)
                continue;
            int display = (int)Clamp(param, saved.Value);
            batch.Add((param, display * RawScale(param)));
        }
        if (batch.Count == 0)
            return;
        // Probe first: on a fresh boot the table still holds the BIOS
        // values, and this snapshot is what the Reset button restores.
        if (Probe() == null)
            return;
        batch.RemoveAll(s => UnknownCurrent(s.Param, _limits));
        if (batch.Count == 0)
            return;
        Log($"re-applying {batch.Count} saved value(s) at start");
        Apply(batch, interactive: false);
    }

    /// <summary>Re-apply the saved temp limit on a reapply timer tick.
    /// Non-interactive, no probe, and no log line on success.</summary>
    public void ReapplyTempLimit()
    {
        lock (SmuLock)
        {
            int? saved = SavedValue("tctl-temp");
            if (saved != null && _supported?.Contains("tctl-temp") == true)
                ApplyLocked([("tctl-temp", (int)Clamp("tctl-temp", saved.Value))], interactive: false, quiet: true);
        }
    }

    /// <summary>
    /// Reset to stock: forget all saved values (no more re-apply at start)
    /// and restore the limits captured at boot. Params without a stock
    /// snapshot (e.g. the gfxclk pair, absent from the -i table) are only
    /// cleared; the SMU keeps them until reboot. Returns true when the
    /// restore batch was accepted.
    /// </summary>
    public bool ResetToStock()
    {
        if (!IsRyzenCpu)
            return false;
        lock (SmuLock)
            return ResetToStockLocked();
    }

    private bool ResetToStockLocked()
    {
        Invalidate();
        var batch = new List<(string Param, int Raw)>();
        foreach (var param in Defaults.Keys)
        {
            Helpers.AppConfig.Set(ConfigKey(param), -1); // forget saved value
            if (IsTimeLimit(param) || !IsSupported(param))
                continue;
            int? stock = StockValue(param);
            if (stock == null || UnknownCurrent(param, _limits))
                continue;
            batch.Add((param, stock.Value * RawScale(param)));
        }
        if (batch.Count == 0)
            return false;
        bool ok = Apply(batch);
        Invalidate();
        Log(ok ? "reset to stock limits" : "reset to stock failed");
        return ok;
    }

    /// <summary>State dump for the diagnostics report.</summary>
    public string DebugDump()
    {
        lock (SmuLock)
            return DebugDumpLocked();
    }

    private string DebugDumpLocked()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"  ryzenadj: {SysfsHelper.RyzenadjPath}");
        sb.AppendLine($"  IsRyzenCpu: {IsRyzenCpu}");
        if (!IsRyzenCpu)
            return sb.ToString();
        bool available = Available; // probes on first call
        sb.AppendLine(TimedOut ? "  available: False (ryzenadj timed out)" : $"  available: {available}");
        sb.AppendLine($"  family: {Family ?? "n/a"}");
        if (_supported != null)
            sb.AppendLine($"  supported: {string.Join(",", _supported)}");
        if (_confirmedUnsupported.Count > 0)
            sb.AppendLine($"  dropped as unsupported: {string.Join(",", _confirmedUnsupported)}");
        if (_limits is { Count: > 0 })
            sb.AppendLine("  limits at last probe: " + string.Join(" ",
                _limits.Select(kv => $"{kv.Key}={kv.Value}")));
        var saved = Defaults.Keys.Select(p => (p, v: SavedValue(p)))
            .Where(t => t.v != null).Select(t => $"{t.p}={t.v}").ToList();
        sb.AppendLine("  saved in config: " + (saved.Count > 0 ? string.Join(" ", saved) : "none"));
        var stock = Defaults.Keys.Select(p => (p, v: StockValue(p)))
            .Where(t => t.v != null).Select(t => $"{t.p}={t.v}").ToList();
        if (stock.Count > 0)
            sb.AppendLine("  stock (boot snapshot): " + string.Join(" ", stock));
        return sb.ToString();
    }

    /// <summary>Map PPT attribute name to ryzenadj parameter name.</summary>
    public static string? PptToParam(string attribute) => attribute switch
    {
        "ppt_pl1_spl" => "stapm-limit",
        "ppt_fppt" => "fast-limit",
        "ppt_pl2_sppt" => "slow-limit",
        "ppt_apu_sppt" => "apu-slow-limit",
        _ => null,
    };

    /// <summary>True when the SMU can set this PPT attribute.</summary>
    public bool CanSetPpt(string attribute)
        => PptToParam(attribute) is string param && IsSupported(param);

    /// <summary>Try to set a PPT attribute via the SMU. Returns true if
    /// handled. Non-interactive: mode auto-apply must never pop an auth
    /// dialog (issue #146).</summary>
    public bool TrySetPpt(string attribute, int watts)
    {
        var param = PptToParam(attribute);
        if (param == null || !IsSupported(param))
            return false;
        int raw = (int)Clamp(param, watts) * 1000; // watts to mW
        return Apply([(param, raw)], interactive: false);
    }
}
