using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using GHelper.Linux.Helpers;

namespace GHelper.Linux.Speech;

/// <summary>
/// Speech to text: hold a hotkey, speak, and each phrase is typed into the focused
/// app when you pause. Runs the worker process (<see cref="AsrWorker"/>), the
/// desktop shortcut (<see cref="ShortcutPortal"/>) and the typing
/// (<see cref="TextTyper"/>); <see cref="DictationSession"/> holds the session rules.
/// Settings: "asr_enabled" (the On switch) and "disable_asr" (hides the feature).
/// </summary>
internal static class Dictation
{
    private const string EnabledKey = "asr_enabled";
    internal const string DisableKey = "disable_asr";

    private static readonly object Lock = new();
    // A key that reports release sooner than 50 ms (asus-nb-wmi, Lenovo WMI keys) cannot be held.
    private static readonly DictationSession Session = new(Stopwatch.GetTimestamp, Stopwatch.Frequency / 20);
    private static Process? _worker;

    // A finished download or a delete starts or stops the worker.
    static Dictation() => AsrModel.Changed += () =>
    {
        if (AsrModel.Progress == null)
            Post(Apply);
    };

    /// <summary>False when the feature is turned off in Extra or the system cannot run it.</summary>
    internal static bool Visible => AsrModel.Supported && !AppConfig.Is(DisableKey);

    /// <summary>The On switch, when the files are there.</summary>
    internal static bool On => Visible && AppConfig.Is(EnabledKey) && AsrModel.Installed;

    internal static bool Listening
    {
        get { lock (Lock) return Session.Active; }
    }

    /// <summary>Last worker error, or null.</summary>
    internal static string? Error { get; private set; }

    /// <summary>Raised on the UI thread when the state or a setting changes.</summary>
    internal static event Action? Changed;

    /// <summary>Raised on the UI thread for each phrase: its text, and false while it is
    /// still open (a preview that can change).</summary>
    internal static event Action<string, bool>? TextReceived;

    internal static void SetOn(bool on)
    {
        AppConfig.Set(EnabledKey, on ? 1 : 0);
        Apply();
    }

    internal static void SetDisabled(bool disabled)
    {
        AppConfig.Set(DisableKey, disabled ? 1 : 0);
        Apply();
    }

    /// <summary>Starts or stops the worker, keyboard and shortcut to match the settings.
    /// Call at startup and after a setting changes.</summary>
    internal static void Apply()
    {
        if (On)
        {
            TextTyper.Start();
            StartWorker();
            _ = ShortcutPortal.StartAsync();
        }
        else
        {
            StopWorker();
            ShortcutPortal.Stop();
            TextTyper.Stop();
        }
        NotifyChanged();
    }

    internal static void Shutdown()
    {
        StopWorker();
        ShortcutPortal.Stop();
        TextTyper.Stop();
    }

    /// <summary>Tells the views that a setting changed elsewhere (for example the key binding).</summary>
    internal static void NotifyChanged() => Post(() => Changed?.Invoke());

    /// <summary>The hotkey went down. <paramref name="deferTyping"/>: the hotkey holds a
    /// modifier, so the text is typed after release instead of shortcuts firing.
    /// True when this press started a session.</summary>
    internal static bool KeyDown(bool deferTyping = false) =>
        On && ApplyRule(s => s.KeyDown(deferTyping)) == DictationSession.Change.Start;

    internal static void KeyUp() => ApplyRule(s => s.KeyUp());

    /// <summary>The desktop shortcut went up; see <see cref="DictationSession.ShortcutKeyUp"/>.</summary>
    internal static void ShortcutKeyUp() => ApplyRule(s => s.ShortcutKeyUp());

    /// <summary>The Test button: the text goes to the preview only.</summary>
    internal static void BeginTest()
    {
        if (On)
            ApplyRule(s => s.BeginTest());
    }

    internal static void EndTest() => ApplyRule(s => s.EndTest());

    // Applies a session rule and sends its start or stop to the worker.
    private static DictationSession.Change ApplyRule(Func<DictationSession, DictationSession.Change> rule)
    {
        DictationSession.Change change;
        lock (Lock)
        {
            change = rule(Session);
            if (change == DictationSession.Change.Start)
            {
                Error = null;
                StartWorker();
                Send(AsrProtocol.Start);
            }
            else if (change == DictationSession.Change.Stop)
            {
                Send(AsrProtocol.Stop);
            }
        }
        if (change == DictationSession.Change.Start)
            TextTyper.RefreshLayout();
        if (change != DictationSession.Change.None)
        {
            Logger.WriteLine($"Dictation: {change.ToString().ToLowerInvariant()}");
            NotifyChanged();
        }
        return change;
    }

    private static void StartWorker()
    {
        lock (Lock)
        {
            if (_worker is { HasExited: false })
                return;
            Error = null;
            try
            {
                var psi = new ProcessStartInfo(Environment.ProcessPath ?? "ghelper", "--asr-worker")
                {
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                var proc = Process.Start(psi)!;
                proc.StandardInput.AutoFlush = true;
                _worker = proc;
                new Thread(() => ReadLoop(proc)) { IsBackground = true, Name = "AsrWorkerOut" }.Start();
                new Thread(() => ErrLoop(proc)) { IsBackground = true, Name = "AsrWorkerErr" }.Start();
                Logger.WriteLine($"ASR worker started (pid {proc.Id})");
            }
            catch (Exception ex)
            {
                Logger.WriteLine("ASR worker did not start", ex);
                Error = ex.Message;
            }
        }
    }

    private static void StopWorker()
    {
        Process? proc;
        lock (Lock)
        {
            proc = _worker;
            _worker = null;
            Session.Reset();
        }
        if (proc == null)
            return;
        try
        {
            if (!proc.HasExited)
            {
                proc.StandardInput.WriteLine(AsrProtocol.Quit);
                if (!proc.WaitForExit(2000))
                    proc.Kill();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        proc.Dispose();
    }

    private static void Send(string command)
    {
        try
        {
            _worker?.StandardInput.WriteLine(command);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            Logger.WriteLine($"ASR worker: '{command}' not sent: {ex.Message}");
        }
    }

    private static void ReadLoop(Process proc)
    {
        try
        {
            string? line;
            while ((line = proc.StandardOutput.ReadLine()) != null)
            {
                if (!AsrProtocol.TryDecode(line, out var kind, out var text))
                    continue;
                switch (kind)
                {
                    case AsrProtocol.Kind.Final:
                        Post(() => OnPhrase(text));
                        break;
                    case AsrProtocol.Kind.Partial:
                        Post(() => TextReceived?.Invoke(text, false));
                        break;
                    case AsrProtocol.Kind.Done:
                        Post(OnSessionDone);
                        break;
                    case AsrProtocol.Kind.Error:
                        Logger.WriteLine("ASR worker: " + text);
                        Error = text;
                        NotifyChanged();
                        break;
                    case AsrProtocol.Kind.Ready:
                        Logger.WriteLine("ASR worker ready");
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }

        lock (Lock)
        {
            if (_worker != proc)
                return;
            _worker = null;
            Session.Reset();
        }
        Logger.WriteLine("ASR worker exited");
        Error ??= "the speech process stopped";
        NotifyChanged();
    }

    private static void ErrLoop(Process proc)
    {
        try
        {
            string? line;
            while ((line = proc.StandardError.ReadLine()) != null)
                Logger.WriteLine("ASR worker stderr: " + line);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    // UI thread: a finished phrase goes to the preview, and to the focused app when the session says so.
    private static void OnPhrase(string text)
    {
        TextReceived?.Invoke(text, true);
        bool appWindow = AppWindowActive();
        string? typed;
        lock (Lock)
            typed = Session.Phrase(text, appWindow);
        if (typed != null)
            TextTyper.Type(typed);
    }

    private static void OnSessionDone()
    {
        string typed;
        lock (Lock)
            typed = Session.Done();
        TextTyper.Type(typed);
    }

    private static bool AppWindowActive() =>
        Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
        && desktop.Windows.Any(w => w.IsActive);

    private static void Post(Action action) => Dispatcher.UIThread.Post(action);
}
