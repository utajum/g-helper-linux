using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Skia;
using Avalonia.X11;
using GHelper.Linux;
using GHelper.Linux.Cli;
using GHelper.Linux.Helpers;
using GHelper.Linux.Platform.Linux;

class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        UseInvariantGlobalizationWithoutIcu();

        // Before anything touches the environment the program inherits.
        if (args.Length > 0 && args[0] == CommandLine.Dgpu)
        {
            Environment.Exit(DgpuLauncher.Run(args[1..]));
            return;
        }

        if (args.Length > 0 && args[0] == CommandLine.AsrWorker)
        {
            Environment.Exit(GHelper.Linux.Speech.AsrWorker.Run());
            return;
        }

        if (ControlHost.Dispatch(args) is int controlExit)
        {
            Environment.Exit(controlExit);
            return;
        }
        if (ControlHost.Client)
        {
            CommandIpc.ForwardThermal = mode => ControlHost.Require("thermal",mode.ToString());
            CommandIpc.ForwardCurve = (fan,value) => ControlHost.Require("curve",fan.ToString(),value);
        }

        if (FanCli.Matches(args))
        {
            Environment.Exit(FanCli.Run(args));
            return;
        }

        if (IgpuCli.Matches(args))
        {
            Environment.Exit(IgpuCli.Run(args));
            return;
        }

        // Early-start systemd units (COSMIC autostart) may lack session vars;
        // import them from the systemd user manager before anything reads them.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")))
            Cosmic.ImportSessionEnvironment();

        SetGpuPreferenceEnv();

        var rc = ResourceExtractorCli.TryDispatch(args);
        if (rc.HasValue)
        {
            Environment.Exit(rc.Value);
            return;
        }

        // Commands, help and version: answered without starting a second instance.
        // At a terminal, a warning follows when the Updates window marks system files for a fix.
        if (CliClient.TryRun(args, Console.IsErrorRedirected ? null : GHelper.Linux.Install.Installer.ProblemLines) is int cliExit)
        {
            Environment.Exit(cliExit);
            return;
        }

        // "ghelper --osk" toggles the on-screen keyboard of a running
        // instance (hotkey/controller-chord friendly). When no instance is
        // running, normal startup continues and App opens the keyboard.
        if (args.Contains(CommandLine.Osk) && CommandIpc.TrySend("toggle-osk"))
            return;

        // Last-resort logging: capture fatal exceptions to the log file before
        // the process dies (stderr is swallowed under Steam game mode).
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Logger.WriteLine($"FATAL unhandled exception: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Logger.WriteLine($"Unobserved task exception: {e.Exception}");
            e.SetObserved();
        };

        // Before the extract step, so a second launch leaves the cache alone.
        if (!App.TryAcquireSingleInstanceLock())
        {
            Console.Error.WriteLine("g-helper: another instance is already running - exiting");
            // A command started this one: the window stays in the tray.
            if (!args.Contains(CommandLine.Tray))
                CommandIpc.TrySend("show");
            Environment.Exit(0);
            return;
        }

        // Ask KDE for its panels now, so the answer is there when the window opens.
        PlasmaPanels.Refresh();

        NativeLibExtractor.ExtractAndLoad();

        // Suppress X11 SMLib/ICELib noise on pure-Wayland sessions (COSMIC, niri).
        // Avalonia's X11 backend tries to connect when SESSION_MANAGER is unset
        // but the SM socket doesn't exist; clearing it prevents the attempt.
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SESSION_MANAGER")))
            Environment.SetEnvironmentVariable("SESSION_MANAGER", "");

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UseX11()
            .With(BuildX11Options())
            .UseSkia()
            // Status marks (U+2713, U+2717, U+26A0): some systems have no font with them.
            // The font is a DejaVu Sans 2.37 subset (pyftsubset), license in vendor/dejavu-fonts.
            .With(new FontManagerOptions
            {
                FontFallbacks = [new FontFallback { FontFamily = new FontFamily("avares://ghelper/UI/Assets/Fonts#DejaVu Sans") }],
            })
            .UseHarfBuzz()
            .LogToTrace();

    // Rendering backend. Explicit `render_mode` config wins (software | egl |
    // glx). Otherwise: on Wayland the Avalonia X11 backend runs under
    // XWayland, where GLX glXSwapBuffers can wedge the render thread forever
    // in poll() (the UI thread then deadlocks in SyncWaitCompositorBatch on
    // the next paint or window close); default to EGL there, which keeps GPU
    // acceleration without the wedge. Native Xorg keeps Avalonia's default
    // Glx + Software list.
    private static X11PlatformOptions BuildX11Options()
    {
        var opts = new X11PlatformOptions { WmClass = "ghelper" };
        string mode = AppConfig.GetString("render_mode") ?? "";
        bool wayland = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        opts.RenderingMode = mode switch
        {
            "software" => [X11RenderingMode.Software],
            "egl" => [X11RenderingMode.Egl, X11RenderingMode.Software],
            "glx" => [X11RenderingMode.Glx, X11RenderingMode.Software],
            _ when wayland => [X11RenderingMode.Egl, X11RenderingMode.Software],
            _ => opts.RenderingMode,
        };
        return opts;
    }

    // Without libicu the runtime aborts at the first culture lookup. Fall back to
    // invariant globalization (English number and date formats). No culture-aware
    // call may run before this.
    private static void UseInvariantGlobalizationWithoutIcu()
    {
        for (int version = 60; version <= 255; version++) // 60: oldest ICU the runtime loads
        {
            if (NativeLibrary.TryLoad("libicuuc.so." + version.ToString(), out _))
                return;
        }
        AppContext.SetSwitch("System.Globalization.Invariant", true);
        AppContext.SetSwitch("System.Globalization.PredefinedCulturesOnly", false);
    }

    private static void SetGpuPreferenceEnv()
    {
        SetIfUnset("__NV_PRIME_RENDER_OFFLOAD", "0");
        SetIfUnset("__GLX_VENDOR_LIBRARY_NAME", "mesa");
        SetIfUnset("DRI_PRIME", "0");
    }

    private static void SetIfUnset(string name, string value)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)))
            Environment.SetEnvironmentVariable(name, value);
    }
}
