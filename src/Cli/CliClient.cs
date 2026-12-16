using System.Diagnostics;
using System.Text;
using GHelper.Linux.Helpers;

namespace GHelper.Linux.Cli;

/// <summary>
/// The terminal side of a command: prints help and version itself, and sends
/// commands to the running G-Helper. When none runs, it starts G-Helper in
/// the tray and waits for it.
/// </summary>
public static class CliClient
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);

    // A GPU switch can wait for the driver for a minute.
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(150);

    // The sudoers check alone may take 3 s.
    private static readonly TimeSpan SystemFilesTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Answers a command line and returns its exit code. Null when the
    /// arguments are no command (none, --tray, --osk): G-Helper starts.
    /// systemFileProblems lists the system files that need a fix; a warning
    /// follows the answer when it lists any.
    /// </summary>
    public static int? TryRun(IReadOnlyList<string> args, Func<IReadOnlyList<string>>? systemFileProblems = null)
    {
        var parsed = CommandLine.Parse(args);
        if (!parsed.IsCommandLine)
            return null;
        var problems = systemFileProblems == null ? null : Task.Run(systemFileProblems);
        int exit = Answer(parsed, args);
        if (problems != null)
            WarnSystemFiles(problems);
        return exit;
    }

    private static int Answer(CommandLine.Parsed parsed, IReadOnlyList<string> args)
    {
        if (parsed.Error != null)
            return Fail(CliExit.Usage, $"ghelper: {parsed.Error}\nRun \"ghelper --help\" for the options.");
        if (parsed.ShowHelp)
        {
            Console.Write(CommandLine.HelpText());
            return CliExit.Ok;
        }
        if (parsed.ShowVersion)
        {
            Console.WriteLine(AppConfig.AppVersion);
            return CliExit.Ok;
        }

        if (CommandIpc.EncodeCall(args) == null)
            return Fail(CliExit.Usage, "ghelper: a value cannot be empty or hold a line break.");

        if (!CommandIpc.IsListening() && !StartInTray())
            return Fail(CliExit.Unavailable, "ghelper: G-Helper did not start.");

        if (CommandIpc.Call(args, ReplyTimeout) is not { } reply)
            return Fail(CliExit.Unavailable,
                "ghelper: the running G-Helper does not take commands. Quit it and run the command again.");
        var (exit, text) = reply;

        if (text.Length > 0)
            (exit == CliExit.Ok ? Console.Out : Console.Error).Write(text);
        return exit;
    }

    private static int Fail(int exit, string text)
    {
        Console.Error.WriteLine(text);
        return exit;
    }

    private static void WarnSystemFiles(Task<IReadOnlyList<string>> problems)
    {
        try
        {
            if (problems.Wait(SystemFilesTimeout))
                Console.Error.Write(SystemFilesWarning(problems.Result,
                    string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"))));
        }
        catch (Exception ex)
        {
            Logger.WriteLine($"CliClient: system file check failed: {ex.Message}");
        }
    }

    /// <summary>The warning for system files that need a fix, in yellow when
    /// color is true. Empty when no file needs one.</summary>
    internal static string SystemFilesWarning(IReadOnlyList<string> problems, bool color)
    {
        if (problems.Count == 0)
            return "";
        var sb = new StringBuilder();
        sb.Append(color ? "\u001b[1;33mwarning:\u001b[0m" : "warning:").AppendLine(" system files need a fix:");
        foreach (var p in problems)
            sb.AppendLine("  " + p);
        sb.AppendLine($"Fix them in the Updates window: ghelper {CommandLine.Open} updates");
        return sb.ToString();
    }

    /// <summary>
    /// The command that starts "ghelper --tray" in its own session, so it
    /// outlives this process and the terminal. An AppImage starts the
    /// AppImage file: its mount ends with this process. Null without a file.
    /// </summary>
    internal static ProcessStartInfo? TrayStart(string? appImage, string? processPath)
    {
        string? exe = string.IsNullOrEmpty(appImage) ? processPath : appImage;
        if (string.IsNullOrEmpty(exe))
            return null;
        var psi = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("if command -v setsid >/dev/null 2>&1; then setsid \"$0\" " + CommandLine.Tray
            + "; else \"$0\" " + CommandLine.Tray + "; fi </dev/null >/dev/null 2>&1 &");
        psi.ArgumentList.Add(exe);
        return psi;
    }

    /// <summary>Starts G-Helper in the tray and waits for its command socket.
    /// An instance that holds the lock is starting: it only waits for that one.</summary>
    private static bool StartInTray()
    {
        if (!InstanceLock.IsHeld(InstanceLock.UserPath))
        {
            var psi = TrayStart(Environment.GetEnvironmentVariable("APPIMAGE"), Environment.ProcessPath);
            if (psi == null)
                return false;
            try
            {
                using var sh = Process.Start(psi);
                sh?.WaitForExit(5000);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"ghelper: cannot start {psi.ArgumentList[^1]}: {ex.Message}");
                return false;
            }
        }

        var deadline = DateTime.UtcNow + StartTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (CommandIpc.IsListening())
                return true;
            Thread.Sleep(200);
        }
        return false;
    }
}
