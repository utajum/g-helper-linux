using System.Text;

namespace GHelper.Linux.Cli;

/// <summary>Where an option runs.</summary>
public enum CliScope
{
    /// <summary>Sent to the running app.</summary>
    App,
    /// <summary>Changes the option before it.</summary>
    Modifier,
    /// <summary>Answered by this process: help and version.</summary>
    Local,
    /// <summary>Changes how G-Helper starts.</summary>
    Startup,
    /// <summary>Started by G-Helper itself (pkexec, child processes).</summary>
    Internal,
}

/// <summary>One command-line option.</summary>
/// <param name="Name">The flag, for example "--mode".</param>
/// <param name="Arg">The value it takes, or null.</param>
/// <param name="Help">One line for --help.</param>
/// <param name="Scope">Where the option runs.</param>
/// <param name="Example">A valid value, for tests.</param>
/// <param name="Run">What a command does in the app; null for the other scopes.</param>
public sealed record CliOption(string Name, string? Arg, string Help, CliScope Scope, string? Example = null,
    Func<CliValue, ICliTarget, CliReply>? Run = null);

/// <summary>The value of a command as typed, and whether --force was given.</summary>
public sealed record CliValue(string Raw, bool Force)
{
    /// <summary>The value without spaces, in lower case.</summary>
    public string Text => Raw.Trim().ToLowerInvariant();
}

/// <summary>Exit codes of a command.</summary>
public static class CliExit
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Blocked = 2;
    public const int Unsupported = 3;
    public const int Usage = 64;
    public const int Unavailable = 69;
}

/// <summary>One option with its value.</summary>
public sealed record CliRequest(string Option, string? Value);

/// <summary>The commands of one invocation, in order.</summary>
public sealed record CliCall(IReadOnlyList<CliRequest> Requests, bool Force);

/// <summary>The answer to a call: exit code and text for the terminal.</summary>
public sealed record CliReply(int Exit, string Text);

/// <summary>
/// The option table. The parser, the --help text and the app dispatcher all
/// read it, so a flag exists in all three or in none.
/// </summary>
public static class CommandLine
{
    public const string Help = "--help";
    public const string HelpShort = "-h";
    public const string Version = "--version";
    public const string Tray = "--tray";
    public const string Osk = "--osk";
    public const string Dgpu = "--dgpu";
    public const string AsrWorker = "--asr-worker";
    public const string Force = "--force";
    public const string Show = "--show";
    public const string Hide = "--hide";
    public const string Quit = "--quit";
    public const string Status = "--status";
    public const string Mode = "--mode";
    public const string Gpu = "--gpu";
    public const string Charge = "--charge";
    public const string ChargeFull = "--charge-full";
    public const string Refresh = "--refresh";
    public const string Overdrive = "--overdrive";
    public const string MiniLed = "--miniled";
    public const string Kbd = "--kbd";
    public const string Aura = "--aura";
    public const string Action = "--action";
    public const string Open = "--open";
    public const string ExtractHelper = "--extract-helper";
    public const string InstallGpuHelper = "--install-gpu-helper";
    public const string ApplySystemFiles = "--apply-system-files";
    public const string RemoveSystemFiles = "--remove-system-files";

    public static readonly CliOption[] Options =
    [
        new(Mode, "silent|balanced|turbo|next|prev|list|NAME|ID",
            "Set the performance mode. Custom modes go by name or number.", CliScope.App, "turbo", CliDispatcher.Mode),
        new(Gpu, "eco|standard|optimized|ultimate|list",
            "Set the GPU mode. When apps use the dGPU, Eco stops and lists them.", CliScope.App, "standard",
            CliDispatcher.Gpu),
        new(Force, null,
            "With --gpu: close the apps that use the dGPU (SIGTERM, then SIGKILL). Never the desktop session.",
            CliScope.Modifier),
        new(Charge, "PERCENT|list", "Set the battery charge limit, 40-100. list prints the limit now.", CliScope.App, "80", CliDispatcher.Charge),
        new(ChargeFull, "on|off",
            "Charge to 100% once. The limit comes back when full or on unplug.", CliScope.App, "on",
            CliDispatcher.ChargeFull),
        new(Refresh, "auto|low|high|toggle|list|HZ",
            "Set the laptop screen refresh rate. Low: 60 Hz, else the lowest. Auto: high on AC, low on battery.", CliScope.App, "auto",
            CliDispatcher.Refresh),
        new(Overdrive, "on|off|toggle", "Turn the panel overdrive on or off.", CliScope.App, "toggle",
            CliDispatcher.Overdrive),
        new(MiniLed, "next", "Switch to the next MiniLED mode.", CliScope.App, "next", CliDispatcher.MiniLed),
        new(Kbd, "up|down|list|LEVEL", "Set the keyboard backlight brightness.", CliScope.App, "up",
            CliDispatcher.Keyboard),
        new(Aura, "next|prev|list|MODE", "Set the keyboard lighting mode.", CliScope.App, "next", CliDispatcher.Aura),
        new(Action, "ACTION|list", "Run a key action, the same as a bound key.", CliScope.App, "mute",
            CliDispatcher.RunAction),
        new(Open, "WINDOW|list", "Open a window.", CliScope.App, "fans", CliDispatcher.OpenWindow),
        new(Status, null, "Print the current settings.", CliScope.App, Run: CliDispatcher.Status),
        new(Show, null, "Show the main window.", CliScope.App, Run: (_, t) => CliDispatcher.Do(t.Show)),
        new(Hide, null, "Hide all windows to the tray.", CliScope.App, Run: (_, t) => CliDispatcher.Do(t.Hide)),
        new(Quit, null, "Quit G-Helper.", CliScope.App, Run: (_, t) => CliDispatcher.Do(t.Quit)),
        new(Osk, null, "Show or hide the on-screen keyboard. Starts G-Helper with it when it does not run.",
            CliScope.Startup, Run: (_, t) => CliDispatcher.Do(t.ToggleOsk)),
        new(Tray, null, "Start G-Helper hidden in the tray.", CliScope.Startup),
        new(Dgpu, "[--only] COMMAND [ARGS]", "Run a program that the eBPF GPU block lets use the dGPU.",
            CliScope.Startup),
        new(Version, null, "Print the version.", CliScope.Local),
        new(Help, null, "Print this help. Also -h.", CliScope.Local),
        new(AsrWorker, null, "Speech to text process.", CliScope.Internal),
        new(ExtractHelper, "NAME PATH", "Write an embedded helper to a file.", CliScope.Internal),
        new(InstallGpuHelper, "DIR", "Install gpu-helper (run as root).", CliScope.Internal),
        new(ApplySystemFiles, "...", "Install the system files (run as root).", CliScope.Internal),
        new(RemoveSystemFiles, "...", "Remove the system files (run as root).", CliScope.Internal),
    ];

    public static CliOption? Find(string name) =>
        Array.Find(Options, o => o.Name == name);

    /// <summary>Result of <see cref="Parse"/>. Call is null when the arguments hold no command.</summary>
    public sealed record Parsed(CliCall? Call, bool ShowHelp, bool ShowVersion, string? Error)
    {
        /// <summary>This process answers and exits: a command, help, version or an error.
        /// False: G-Helper starts.</summary>
        public bool IsCommandLine => Call != null || ShowHelp || ShowVersion || Error != null;
    }

    /// <summary>
    /// Reads the commands. Startup flags (--tray, --osk) alone and no
    /// arguments give no call, so G-Helper starts as usual.
    /// </summary>
    public static Parsed Parse(IReadOnlyList<string> args)
    {
        var requests = new List<CliRequest>();
        bool force = false, help = false, version = false, osk = false;
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            if (a == HelpShort || a == Help)
            {
                help = true;
                continue;
            }
            var opt = Find(a);
            if (opt == null || opt.Scope == CliScope.Internal || a == Dgpu)
                return new Parsed(null, false, false, $"unknown option: {a}");
            switch (opt.Scope)
            {
                case CliScope.Local:
                    version |= a == Version;
                    continue;
                case CliScope.Startup:
                    osk |= a == Osk;
                    continue;
                case CliScope.Modifier:
                    force = true;
                    continue;
            }
            string? value = null;
            if (opt.Arg != null)
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    return new Parsed(null, false, false, $"{a} needs a value: {opt.Arg}");
                value = args[++i];
            }
            requests.Add(new CliRequest(a, value));
        }
        if (help || version)
            return new Parsed(null, help, version && !help, null);
        if (force && !requests.Exists(r => r.Option == Gpu))
            return new Parsed(null, false, false, $"{Force} works only with {Gpu}");
        // --osk alone starts G-Helper with the keyboard; with commands it is one of them.
        if (osk && requests.Count > 0)
            requests.Add(new CliRequest(Osk, null));
        return new Parsed(requests.Count > 0 ? new CliCall(requests, force) : null, false, false, null);
    }

    /// <summary>The --help text: every flag, by scope.</summary>
    public static string HelpText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Usage: ghelper [OPTION [VALUE]]...");
        sb.AppendLine();
        sb.AppendLine("Without options G-Helper starts. Commands go to the running G-Helper;");
        sb.AppendLine("when it does not run, it starts in the tray first. Commands run in order.");
        sb.AppendLine("A value of \"list\" prints the choices on this laptop.");
        sb.AppendLine("At a terminal, a yellow warning follows when system files need a fix");
        sb.AppendLine("(the Updates window lists them). NO_COLOR=1 prints it without color.");
        Section(sb, "Commands", o => o.Scope is CliScope.App or CliScope.Modifier);
        sb.AppendLine("  --fan-status                CPU and GPU fan RPM");
        sb.AppendLine("  --fan-rpm 2000..8700|auto   Hold both fans or release EC control (foreground without GUI)");
        sb.AppendLine("  --daemon                     Run the Z13 hardware service without a display");
        sb.AppendLine("  --cpu-policy [sync]          Inspect all Z13 CPU policies or repair mismatches");
        sb.AppendLine("  --control-status             Show Z13 service PID and live policy");
        sb.AppendLine("  --cpu-boost on|off           Change CPU boost through the service");
        sb.AppendLine(IgpuRequest.Help);
        Section(sb, "Start", o => o.Scope is CliScope.Startup or CliScope.Local);
        Section(sb, "Internal (G-Helper starts these itself)", o => o.Scope == CliScope.Internal);
        sb.AppendLine();
        sb.AppendLine("Exit codes:");
        sb.AppendLine($"  {CliExit.Ok}   done");
        sb.AppendLine($"  {CliExit.Failed}   the change failed");
        sb.AppendLine($"  {CliExit.Blocked}   blocked: apps use the dGPU (see --force) or a reboot is needed first");
        sb.AppendLine($"  {CliExit.Unsupported}   this laptop does not have the feature");
        sb.AppendLine($"  {CliExit.Usage}  wrong option or value");
        sb.AppendLine($"  {CliExit.Unavailable}  G-Helper does not answer");
        return sb.ToString();
    }

    private static void Section(StringBuilder sb, string title, Func<CliOption, bool> pick)
    {
        sb.AppendLine();
        sb.AppendLine(title + ":");
        foreach (var o in Options.Where(pick))
        {
            sb.AppendLine(o.Arg == null ? $"  {o.Name}" : $"  {o.Name} {o.Arg}");
            sb.AppendLine($"      {o.Help}");
        }
    }
}
