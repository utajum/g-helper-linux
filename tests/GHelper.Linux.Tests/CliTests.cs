// Command line: option table, parser, wire format and dispatcher.

using GHelper.Linux.Cli;
using GHelper.Linux.Gpu;
using GHelper.Linux.Helpers;

namespace GHelper.Linux.Tests;

public static class CliTests
{
    /// <summary>A laptop with every feature, recording the calls.</summary>
    private sealed class FakeTarget : ICliTarget
    {
        public readonly List<string> Calls = [];
        public bool HasFeatures = true;
        public GpuSwitchResult GpuResult = GpuSwitchResult.Applied;
        public bool CanClose = true;
        public IReadOnlyList<string> Survivors = [];

        public IReadOnlyList<(int Id, string Name)> Modes { get; set; } =
            [(2, "Silent"), (0, "Balanced"), (1, "Turbo"), (3, "Quiet work")];
        public int Mode { get; set; } = 0;
        public void SetMode(int id) { Calls.Add($"mode {id}"); Mode = id; }

        public GpuMode? Gpu => HasFeatures ? GpuMode.Standard : null;
        public GpuSwitchResult SwitchGpu(GpuMode mode) { Calls.Add($"gpu {mode}"); return GpuResult; }
        public IReadOnlyList<string> GpuApps() => ["steam (42)", "blender (7)"];
        public bool CanCloseGpuApps => CanClose;
        public (GpuSwitchResult Result, IReadOnlyList<string> Survivors) CloseGpuAppsAndSwitch(GpuMode mode)
        {
            Calls.Add($"close {mode}");
            return Survivors.Count > 0 ? (GpuSwitchResult.DriverBlocking, Survivors) : (GpuSwitchResult.Applied, []);
        }

        public int? ChargeLimit => HasFeatures ? 80 : null;
        public int SetChargeLimit(int percent) { Calls.Add($"charge {percent}"); return percent; }
        public bool ChargeFull { get; set; }
        public void SetChargeFull(bool on) { Calls.Add($"full {on}"); ChargeFull = on; }

        public int[] Rates = [165, 60];
        public IReadOnlyList<int> RefreshRates => HasFeatures ? Rates : [60];
        public int RefreshRate { get; set; } = 165;
        public bool RefreshAuto { get; set; }
        public void SetRefreshAuto() { Calls.Add("refresh auto"); RefreshAuto = true; }
        public void SetRefreshRate(int hz) { Calls.Add($"refresh {hz}"); RefreshRate = hz; }

        public bool? Overdrive => HasFeatures ? true : null;
        public void SetOverdrive(bool on) => Calls.Add($"overdrive {on}");

        public bool HasMiniLed => HasFeatures;
        public int MiniLedNext = 1;
        public int CycleMiniLed() { Calls.Add("miniled"); return MiniLedNext; }

        public int? Keyboard => HasFeatures ? 3 : null;
        public int KeyboardMax => 3;
        public void SetKeyboard(int level) => Calls.Add($"kbd {level}");

        public IReadOnlyList<string> AuraModes => HasFeatures ? ["static", "breathe", "color-cycle"] : [];
        public string? Aura => HasFeatures ? "color-cycle" : null;
        public void SetAura(string mode) => Calls.Add($"aura {mode}");

        public IReadOnlyList<string> Actions => ["mute", "camera"];
        public void RunAction(string action) => Calls.Add($"action {action}");

        public IReadOnlyList<string> Windows => ["main", "fans"];
        public void Open(string window) => Calls.Add($"open {window}");

        public void ToggleOsk() => Calls.Add("osk");
        public void Show() => Calls.Add("show");
        public void Hide() => Calls.Add("hide");
        public void Quit() => Calls.Add("quit");
    }

    private static CliReply Run(FakeTarget t, params string[] args)
    {
        var parsed = CommandLine.Parse(args);
        Harness.Assert(parsed.Error == null && parsed.Call != null, $"parse {string.Join(" ", args)}: {parsed.Error}");
        return CliDispatcher.Run(parsed.Call!, t);
    }

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Command line ---");

        Harness.Scenario("Cli_StartArgumentsAreNoCall", _ =>
        {
            foreach (var args in new[] { new string[0], ["--tray"], ["--osk"] })
            {
                var p = CommandLine.Parse(args);
                Harness.Assert(!p.IsCommandLine, $"'{string.Join(" ", args)}' starts G-Helper");
            }
        });

        Harness.Scenario("Cli_ParseCommands", _ =>
        {
            var p = CommandLine.Parse(["--mode", "turbo", "--gpu", "eco", "--force", "--status"]);
            Harness.AssertEqual(3, p.Call!.Requests.Count, "three commands");
            Harness.AssertEqual("turbo", p.Call.Requests[0].Value, "mode value");
            Harness.Assert(p.Call.Force, "--force");
            Harness.AssertEqual<string?>(null, p.Call.Requests[2].Value, "--status takes no value");

            Harness.Assert(CommandLine.Parse(["-h"]).ShowHelp, "-h");
            Harness.Assert(CommandLine.Parse(["--mode", "turbo", "--help"]).ShowHelp, "--help wins");
            Harness.Assert(CommandLine.Parse(["--version"]).ShowVersion, "--version");
            var withOsk = CommandLine.Parse(["--osk", "--mode", "turbo"]).Call!;
            Harness.AssertEqual(CommandLine.Osk, withOsk.Requests[^1].Option, "--osk with commands is a command");
            var t = new FakeTarget();
            CliDispatcher.Run(withOsk, t);
            Harness.Assert(t.Calls.SequenceEqual(["mode 1", "osk"]), string.Join(",", t.Calls));
            foreach (var args in new[] { ["--status"], ["-h"], ["--version"], new[] { "--bogus" } })
                Harness.Assert(CommandLine.Parse(args).IsCommandLine, $"'{args[0]}' is answered here");
        });

        Harness.Scenario("Cli_ParseErrors", _ =>
        {
            Harness.Assert(CommandLine.Parse(["--bogus"]).Error!.Contains("unknown option"), "unknown option");
            Harness.Assert(CommandLine.Parse(["--mode"]).Error!.Contains("needs a value"), "missing value");
            Harness.Assert(CommandLine.Parse(["--mode", "--gpu", "eco"]).Error!.Contains("needs a value"), "flag as value");
            Harness.Assert(CommandLine.Parse(["--force"]).Error!.Contains("--gpu"), "--force alone");
            Harness.Assert(CommandLine.Parse(["--mode", "turbo", "--force"]).Error != null, "--force without --gpu");
            Harness.Assert(CommandLine.Parse(["--extract-helper", "x", "y"]).Error != null, "internal flags are not commands");
            Harness.Assert(CommandLine.Parse(["--status", "--dgpu"]).Error != null, "--dgpu only goes first");
        });

        Harness.Scenario("Cli_HelpListsEveryOption", _ =>
        {
            string help = CommandLine.HelpText();
            foreach (var o in CommandLine.Options)
                Harness.Assert(help.Contains("  " + o.Name), $"help lists {o.Name}");
            Harness.Assert(help.Contains("-h"), "help lists -h");
            Harness.Assert(help.All(c => c < 128), "help is ASCII");
            var names = CommandLine.Options.Select(o => o.Name).ToList();
            Harness.AssertEqual(names.Count, names.Distinct().Count(), "no flag twice");
        });

        Harness.Scenario("Cli_EveryCommandHasAHandler", _ =>
        {
            foreach (var o in CommandLine.Options.Where(o => o.Scope == CliScope.App))
            {
                Harness.Assert(o.Arg == null || o.Example != null, $"{o.Name} has an example value");
                var args = o.Arg == null ? new[] { o.Name } : [o.Name, o.Example!];
                var reply = Run(new FakeTarget(), args);
                Harness.AssertEqual(CliExit.Ok, reply.Exit, $"{o.Name} {o.Example}: {reply.Text}");
            }
        });

        Harness.Scenario("Cli_WireFormat", _ =>
        {
            string[] args = ["--mode", "Quiet work", "--status"];
            string payload = CommandIpc.EncodeCall(args)!;
            Harness.Assert(payload.StartsWith("cli\n", StringComparison.Ordinal) && payload.EndsWith("\n\n", StringComparison.Ordinal), "framing");
            Harness.Assert(CommandIpc.DecodeCall(payload)!.SequenceEqual(args), "round trip");
            Harness.AssertEqual<IReadOnlyList<string>?>(null, CommandIpc.DecodeCall("show\n"), "a single line is no call");
            Harness.AssertEqual<string?>(null, CommandIpc.EncodeCall(["--mode", "a\nb"]), "line break refused");
            Harness.AssertEqual<string?>(null, CommandIpc.EncodeCall(["--mode", ""]), "empty value refused");

            var bytes = System.Text.Encoding.UTF8.GetBytes(payload).ToList();
            Harness.Assert(CommandIpc.IsComplete(bytes), "a call ends at its empty line");
            Harness.Assert(!CommandIpc.IsComplete(bytes.Take(bytes.Count - 1).ToList()), "a call needs its empty line");
            Harness.Assert(CommandIpc.IsComplete(System.Text.Encoding.UTF8.GetBytes("show\n")), "a single line ends at its line break");
            Harness.Assert(!CommandIpc.IsComplete(System.Text.Encoding.UTF8.GetBytes("cli\n")), "a call without arguments needs its empty line");

            var reply = CommandIpc.DecodeReply(CommandIpc.EncodeReply(2, "Apps use the dGPU\n"))!.Value;
            Harness.AssertEqual(2, reply.Exit, "exit code");
            Harness.AssertEqual("Apps use the dGPU\n", reply.Text, "text");
            Harness.Assert(CommandIpc.DecodeReply("") == null && CommandIpc.DecodeReply("show") == null, "no exit code");
        });

        Harness.Scenario("Cli_SocketRoundTrip", sb =>
        {
            string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", sb.TempRoot);
            var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
            try
            {
                Harness.Assert(!CommandIpc.IsListening(), "no app yet");
                Harness.AssertEqual<(int, string)?>(null, CommandIpc.Call(["--status"], TimeSpan.FromSeconds(5)), "no reply without an app");
                CommandIpc.StartServer(lines.Enqueue, args => (CliExit.Blocked, "got " + string.Join("|", args)));
                Harness.Assert(CommandIpc.IsListening(), "listening");
                Harness.AssertEqual<(int, string)?>((CliExit.Blocked, "got --mode|Quiet work"),
                    CommandIpc.Call(["--mode", "Quiet work"], TimeSpan.FromSeconds(5)), "call and reply over the socket");
                Harness.Assert(CommandIpc.TrySend("show"), "a single line is sent");
                for (int i = 0; i < 50 && lines.IsEmpty; i++)
                    Thread.Sleep(20);
                Harness.Assert(lines.SequenceEqual(["show"]), "the single line arrives: " + string.Join(",", lines));
            }
            finally
            {
                CommandIpc.Stop();
                Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", runtime);
            }
        });

        Harness.Scenario("Cli_SocketCall", _ =>
        {
            var t = new FakeTarget();
            var reply = CliDispatcher.Handle(["--mode", "turbo", "--status"], t);
            Harness.AssertEqual(CliExit.Ok, reply.Exit, "exit");
            Harness.Assert(reply.Text.StartsWith("Mode: Turbo\nMode: Turbo (turbo)\n", StringComparison.Ordinal), reply.Text);
            Harness.AssertEqual(CliExit.Usage, CliDispatcher.Handle(["--mode"], t).Exit, "bad call from an older client");
            reply = CliDispatcher.Handle(["--tray"], t);
            Harness.Assert(reply.Exit == CliExit.Ok && reply.Text.Length == 0, "nothing to do");
        });

        Harness.Scenario("Cli_Mode", _ =>
        {
            var t = new FakeTarget();
            Run(t, "--mode", "next");
            Harness.AssertEqual(1, t.Mode, "balanced -> turbo");
            Run(t, "--mode", "next");
            Harness.AssertEqual(3, t.Mode, "turbo -> custom");
            Run(t, "--mode", "next");
            Harness.AssertEqual(2, t.Mode, "wraps to silent");
            Run(t, "--mode", "prev");
            Harness.AssertEqual(3, t.Mode, "prev wraps back");
            // A mode that is not in the list, as the Fn+F5 cycle (Modes.GetNext).
            t.Mode = 7;
            Run(t, "--mode", "next");
            Harness.AssertEqual(2, t.Mode, "next from a removed mode goes to the first");
            t.Mode = 7;
            Run(t, "--mode", "prev");
            Harness.AssertEqual(3, t.Mode, "prev from a removed mode goes to the last");
            Run(t, "--mode", "BALANCED");
            Harness.AssertEqual(0, t.Mode, "built-in name, any case");
            Run(t, "--mode", "quiet work");
            Harness.AssertEqual(3, t.Mode, "custom by name");
            Run(t, "--mode", "1");
            Harness.AssertEqual(1, t.Mode, "by number");
            Harness.AssertEqual(CliExit.Usage, Run(t, "--mode", "9").Exit, "unknown number");
            var list = Run(t, "--mode", "list").Text;
            Harness.Assert(list.Contains("* turbo     Turbo") && list.Contains("  3         Quiet work"), "list marks the current mode: " + list);
        });

        Harness.Scenario("Cli_GpuClosesAppsOnlyWithForce", _ =>
        {
            var t = new FakeTarget { GpuResult = GpuSwitchResult.DriverBlocking };
            var r = Run(t, "--gpu", "eco");
            Harness.AssertEqual(CliExit.Blocked, r.Exit, "blocked");
            Harness.Assert(r.Text.Contains("steam (42), blender (7)") && r.Text.Contains("--force"), r.Text);
            Harness.Assert(t.Calls.SequenceEqual(["gpu Eco"]), "nothing closed without --force: " + string.Join(",", t.Calls));

            t.Calls.Clear();
            r = Run(t, "--gpu", "eco", "--force");
            Harness.AssertEqual(CliExit.Ok, r.Exit, "closed and switched: " + r.Text);
            Harness.Assert(t.Calls.SequenceEqual(["gpu Eco", "close Eco"]), string.Join(",", t.Calls));

            t.Calls.Clear();
            t.Survivors = ["kwin-helper (3)"];
            r = Run(t, "--gpu", "eco", "--force");
            Harness.Assert(r.Exit == CliExit.Blocked && r.Text.Contains("did not close: kwin-helper (3)"), "survivors: " + r.Text);

            t.Calls.Clear();
            t.CanClose = false;
            r = Run(t, "--gpu", "eco", "--force");
            Harness.Assert(r.Exit == CliExit.Blocked && r.Text.Contains("cannot close"), "cannot close: " + r.Text);
            Harness.Assert(t.Calls.SequenceEqual(["gpu Eco"]), "nothing closed when the session cannot release the driver");
        });

        Harness.Scenario("Cli_GpuResults", _ =>
        {
            var t = new FakeTarget();
            (GpuSwitchResult Result, int Exit)[] cases =
            [
                (GpuSwitchResult.Applied, CliExit.Ok), (GpuSwitchResult.AlreadySet, CliExit.Ok),
                (GpuSwitchResult.RebootRequired, CliExit.Ok), (GpuSwitchResult.Deferred, CliExit.Ok),
                (GpuSwitchResult.EcoBlocked, CliExit.Blocked), (GpuSwitchResult.Failed, CliExit.Failed),
                (GpuSwitchResult.DgpuReenableFailed, CliExit.Failed),
            ];
            foreach (var (result, exit) in cases)
            {
                t.GpuResult = result;
                Harness.AssertEqual(exit, Run(t, "--gpu", "ultimate").Exit, result.ToString());
            }
            Harness.AssertEqual(CliExit.Usage, Run(t, "--gpu", "turbo").Exit, "unknown GPU mode");
            Harness.Assert(Run(t, "--gpu", "list").Text.Contains("* standard"), "list marks the current mode");
        });

        Harness.Scenario("Cli_ValuesAndRanges", _ =>
        {
            var t = new FakeTarget();
            Harness.AssertEqual("  auto\n  60\n* 165\n", Run(t, "--refresh", "list").Text, "rates, lowest first");
            Harness.AssertEqual("  static\n  breathe\n* color-cycle\n", Run(t, "--aura", "list").Text, "lighting modes");
            Harness.AssertEqual(CliExit.Usage, Run(t, "--charge", "30").Exit, "charge below 40");
            Harness.AssertEqual(CliExit.Usage, Run(t, "--charge", "101").Exit, "charge above 100");
            Harness.AssertEqual("Charge limit: 60%\n", Run(t, "--charge", "60%").Text, "percent sign");
            Run(t, "--refresh", "low");
            Run(t, "--refresh", "high");
            Run(t, "--refresh", "toggle");
            Run(t, "--refresh", "165hz");
            Harness.Assert(t.Calls.SequenceEqual(["charge 60", "refresh 60", "refresh 165", "refresh 60", "refresh 165"]),
                string.Join(",", t.Calls));
            Harness.AssertEqual(CliExit.Usage, Run(t, "--refresh", "144").Exit, "rate the panel lacks");
            t.Rates = [165, 60, 48];
            Harness.AssertEqual("Refresh rate: 60 Hz\n", Run(t, "--refresh", "low").Text, "low is 60 Hz, as the button and auto");
            Run(t, "--kbd", "up");
            Harness.AssertEqual("kbd 3", t.Calls[^1], "up stays at the top");
            Harness.AssertEqual(CliExit.Usage, Run(t, "--kbd", "4").Exit, "above max");
            Harness.AssertEqual("  0\n  1\n  2\n* 3\n", Run(t, "--kbd", "list").Text, "levels");
            Run(t, "--aura", "next");
            Harness.AssertEqual("aura static", t.Calls[^1], "next wraps");
            Run(t, "--overdrive", "toggle");
            Harness.AssertEqual("overdrive False", t.Calls[^1], "toggle flips");
            Harness.AssertEqual(CliExit.Usage, Run(t, "--charge-full", "maybe").Exit, "on or off");
            Harness.AssertEqual(CliExit.Usage, Run(t, "--action", "dictate").Exit, "not a listed action");
            Harness.AssertEqual("MiniLED mode: 1\n", Run(t, "--miniled", "next").Text, "next mode");
            t.MiniLedNext = -1;
            Harness.AssertEqual(CliExit.Failed, Run(t, "--miniled", "next").Exit, "mode did not change");
        });

        Harness.Scenario("Cli_UnsupportedAndOrder", _ =>
        {
            var t = new FakeTarget { HasFeatures = false };
            foreach (var cmd in new[] { "--gpu", "--charge", "--refresh", "--overdrive", "--miniled", "--kbd", "--aura" })
            {
                var o = CommandLine.Find(cmd)!;
                Harness.AssertEqual(CliExit.Unsupported, Run(t, cmd, o.Example!).Exit, cmd);
            }
            t.Calls.Clear();
            var r = Run(t, "--mode", "turbo", "--charge", "80", "--mode", "silent");
            Harness.AssertEqual(CliExit.Unsupported, r.Exit, "stops at the first failure");
            Harness.Assert(t.Calls.SequenceEqual(["mode 1"]), string.Join(",", t.Calls));
            Harness.Assert(r.Text.StartsWith("Mode: Turbo\n", StringComparison.Ordinal), "earlier output kept");
        });

        Harness.Scenario("Cli_StatusShowsOnlyFeatures", _ =>
        {
            string full = Run(new FakeTarget(), "--status").Text;
            foreach (var line in new[] { "Mode: Balanced (balanced)", "GPU mode: Standard", "Charge limit: 80%",
                         "Refresh rate: 165 Hz", "Overdrive: on", "Keyboard brightness: 3/3", "Lighting: color-cycle" })
                Harness.Assert(full.Contains(line), $"status has '{line}'");
            string bare = Run(new FakeTarget { HasFeatures = false }, "--status").Text;
            Harness.AssertEqual("Mode: Balanced (balanced)\n", bare, "no lines for missing features");
        });

        Harness.Scenario("Cli_Slug", _ =>
        {
            Harness.AssertEqual("static", CliDispatcher.Slug("AuraStatic"), "Aura prefix");
            Harness.AssertEqual("color-cycle", CliDispatcher.Slug("AuraColorCycle"), "camel case");
            Harness.AssertEqual("gpu-mode", CliDispatcher.Slug("GpuMode"), "no prefix");
            Harness.AssertEqual("zone-test", CliDispatcher.Slug("ZoneTest"), "two words");
            Harness.AssertEqual("spiral-rainbow", CliDispatcher.Slug("Spiral Rainbow"), "display name");
            Harness.AssertEqual("auras", CliDispatcher.Slug("Auras"), "Aura without a capital after it stays");
        });

        Harness.Scenario("Cli_ClientAnswersWithoutTheApp", _ =>
        {
            Harness.AssertEqual<int?>(null, CliClient.TryRun([]), "no arguments: G-Helper starts");
            Harness.AssertEqual<int?>(null, CliClient.TryRun(["--tray"]), "--tray: G-Helper starts");
            Harness.AssertEqual<int?>(CliExit.Usage, CliClient.TryRun(["--bogus"]), "usage error");
            Harness.AssertEqual<int?>(CliExit.Usage, CliClient.TryRun(["--mode", "a\nb"]), "value with a line break");
            var stdout = Console.Out;
            try
            {
                var help = new StringWriter();
                Console.SetOut(help);
                Harness.AssertEqual<int?>(CliExit.Ok, CliClient.TryRun(["-h"]), "help");
                Harness.Assert(help.ToString() == CommandLine.HelpText(), "help text on stdout");
            }
            finally
            {
                Console.SetOut(stdout);
            }
        });

        Harness.Scenario("Cli_SystemFilesWarning", _ =>
        {
            Harness.AssertEqual("", CliClient.SystemFilesWarning([], true), "no warning when every file is OK");
            Harness.AssertEqual(
                "warning: system files need a fix:\n  Autostart entry: Missing\n  Application icon: Outdated\n"
                + "Fix them in the Updates window: ghelper --open updates\n",
                CliClient.SystemFilesWarning(["Autostart entry: Missing", "Application icon: Outdated"], false)
                    .Replace(Environment.NewLine, "\n"), "plain text");
            Harness.Assert(CliClient.SystemFilesWarning(["Autostart entry: Missing"], true)
                .StartsWith("\u001b[1;33mwarning:\u001b[0m", StringComparison.Ordinal), "yellow warning");

            var stdout = Console.Out;
            var stderr = Console.Error;
            try
            {
                Console.SetOut(new StringWriter());
                var err = new StringWriter();
                Console.SetError(err);
                int probes = 0;
                IReadOnlyList<string> Probe()
                {
                    Interlocked.Increment(ref probes);
                    return ["Autostart entry: Missing"];
                }
                Harness.AssertEqual<int?>(null, CliClient.TryRun(["--tray"], Probe), "--tray: G-Helper starts");
                Harness.AssertEqual(0, probes, "no check when G-Helper starts");
                Harness.AssertEqual<int?>(CliExit.Ok, CliClient.TryRun(["--version"], Probe), "version");
                Harness.Assert(err.ToString().Contains("  Autostart entry: Missing"), err.ToString());
                Harness.AssertEqual<int?>(CliExit.Ok,
                    CliClient.TryRun(["--version"], () => throw new IOException("no access")), "a failed check keeps the answer");
            }
            finally
            {
                Console.SetOut(stdout);
                Console.SetError(stderr);
            }
        });

        Harness.Scenario("Cli_InstanceLockHeldWhileStarting", sb =>
        {
            string path = Path.Combine(sb.TempRoot, "ghelper.lock");
            Harness.Assert(!InstanceLock.IsHeld(path), "no instance: the command starts one");
            using (InstanceLock.Take(path, TimeSpan.Zero))
                Harness.Assert(InstanceLock.IsHeld(path), "a starting instance holds it: the command waits");
            Harness.Assert(!InstanceLock.IsHeld(path), "released on exit");
        });

        Harness.Scenario("Cli_TrayStart", _ =>
        {
            var psi = CliClient.TrayStart(null, "/usr/local/bin/ghelper")!;
            Harness.AssertEqual("/bin/sh", psi.FileName, "through sh");
            Harness.AssertEqual("/usr/local/bin/ghelper", psi.ArgumentList[^1], "this binary");
            string script = psi.ArgumentList[1];
            Harness.Assert(script.Contains("setsid \"$0\" --tray") && script.EndsWith("</dev/null >/dev/null 2>&1 &", StringComparison.Ordinal),
                "own session, no terminal: " + script);
            Harness.AssertEqual("/home/u/GHelper.AppImage",
                CliClient.TrayStart("/home/u/GHelper.AppImage", "/tmp/.mount_x/ghelper")!.ArgumentList[^1], "AppImage file");
            Harness.Assert(CliClient.TrayStart("", null) == null, "no file");
        });

        Harness.Scenario("Cli_SwitchNowPossible", _ =>
        {
            Harness.Assert(!GpuSwitchNow.Possible(0, bpf: true, wayland: true), "Ultimate: the dGPU drives the screen");
            Harness.Assert(GpuSwitchNow.Possible(1, bpf: false, wayland: true), "Wayland");
            Harness.Assert(!GpuSwitchNow.Possible(1, bpf: false, wayland: false), "X11 holds nvidia_drm");
            Harness.Assert(GpuSwitchNow.Possible(1, bpf: true, wayland: false), "eBPF on X11");
            Harness.Assert(GpuSwitchNow.Possible(-1, bpf: false, wayland: true), "no MUX");
        });
    }
}
