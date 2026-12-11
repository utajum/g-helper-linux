using System.ComponentModel;
using System.Diagnostics;
using GHelper.Linux.Helpers;
using Tmds.DBus.Protocol;

namespace GHelper.Linux.Speech;

/// <summary>
/// The "Dictate (hold)" desktop shortcut, through the GlobalShortcuts portal (KDE
/// Plasma, GNOME 48+, Hyprland, Deepin). The portal reports key down and key up,
/// so the key can be held. The desktop stores the key; the user sets it in the
/// desktop's shortcut settings.
/// </summary>
internal static class ShortcutPortal
{
    private const string Service = "org.freedesktop.portal.Desktop";
    private const string DesktopPath = "/org/freedesktop/portal/desktop";
    private const string Iface = "org.freedesktop.portal.GlobalShortcuts";
    private const string ShortcutId = "dictate";

    private delegate void BodyWriter(ref MessageWriter writer, string token);

    private static readonly object Lock = new();
    private static DBusConnection? _conn;
    private static string? _session;
    private static int _token;
    private static Timer? _keyWatch;
    private static Input.KeyState? _keys;
    private static bool _keySeen;

    /// <summary>False until a session is open, and on desktops without the portal.</summary>
    internal static bool Available { get; private set; }

    /// <summary>The last start found no portal (the desktop lacks it). A desktop that did
    /// not answer in time does not count: Set... asks it again.</summary>
    internal static bool Failed { get; private set; }

    /// <summary>The key the desktop shows for the shortcut, for example "Meta+F12", or null.</summary>
    internal static string? Trigger { get; private set; }

    /// <summary>The key includes a modifier, so typing while it is held would fire shortcuts.</summary>
    internal static bool TriggerHasModifier =>
        Trigger is { } t && new[] { "Ctrl", "Control", "Alt", "Shift", "Meta", "Super" }
            .Any(m => t.Contains(m, StringComparison.OrdinalIgnoreCase));

    internal static async Task StartAsync()
    {
        DBusConnection conn;
        lock (Lock)
        {
            if (_conn != null)
                return;
            _conn = conn = new DBusConnection(DBusAddress.Session!);
        }
        Failed = false;
        try
        {
            // Before the connection: the portal names the app after its systemd unit.
            await AppScope.EnsureAsync();
            await conn.ConnectAsync();
            await Watch(conn, DesktopPath, Iface, "Activated", ReadShortcutId, id => OnKey(id, down: true));
            await Watch(conn, DesktopPath, Iface, "Deactivated", ReadShortcutId, id => OnKey(id, down: false));
            await Watch(conn, DesktopPath, Iface, "ShortcutsChanged", ReadChangedTrigger, OnTrigger);

            var session = await Request(conn, "CreateSession", "a{sv}", (ref MessageWriter w, string token) =>
                w.WriteDictionary(new Dictionary<string, VariantValue>
                {
                    ["handle_token"] = VariantValue.String(token),
                    ["session_handle_token"] = VariantValue.String(NextToken()),
                }));
            _session = session.TryGetValue("session_handle", out var handle) ? handle.GetString() : null;
            if (_session == null)
                throw new InvalidOperationException("no session handle");

            string description = I18n.Labels.Get("action_dictate");
            var bound = await Request(conn, "BindShortcuts", "oa(sa{sv})sa{sv}", (ref MessageWriter w, string token) =>
            {
                w.WriteObjectPath(_session);
                var shortcuts = w.WriteArrayStart(DBusType.Struct);
                w.WriteStructureStart();
                w.WriteString(ShortcutId);
                w.WriteDictionary(new Dictionary<string, VariantValue> { ["description"] = VariantValue.String(description) });
                w.WriteArrayEnd(shortcuts);
                w.WriteString("");
                w.WriteDictionary(new Dictionary<string, VariantValue> { ["handle_token"] = VariantValue.String(token) });
            });
            lock (Lock)
                if (_conn != conn)
                    return;
            Trigger = bound.TryGetValue("shortcuts", out var list) ? TriggerOf(list) : null;
            Available = true;
            Logger.WriteLine($"Shortcut portal: session open, trigger '{Trigger}'");
        }
        catch (Exception ex)
        {
            // Stop() ran meanwhile, for example the switch went off: not a failure, and a
            // newer start may own the connection now.
            lock (Lock)
                if (_conn != conn)
                    return;
            Stop();
            if (ex is OperationCanceledException)
            {
                // The user closed the desktop's shortcut dialog; Set... asks again.
                Logger.WriteLine("Shortcut portal: the user cancelled the shortcut");
            }
            else if (ex is TimeoutException)
            {
                // For example a desktop dialog left open; Set... asks again.
                Logger.WriteLine("Shortcut portal: the desktop did not answer");
            }
            else
            {
                Logger.WriteLine("Shortcut portal not available: " + ex.Message);
                Failed = true;
            }
        }
        Dictation.NotifyChanged();
    }

    // The shortcut settings of KDE and GNOME, where the user sets the key; other desktops have none to open.
    private static (string File, string Args)? Settings
    {
        get
        {
            string desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "";
            return desktop.Contains("KDE") ? ("systemsettings", "kcm_keys")
                : desktop.Contains("GNOME") ? ("gnome-control-center", "keyboard")
                : null;
        }
    }

    internal static bool CanConfigure => !Failed && Settings != null;

    /// <summary>Opens the desktop's shortcut settings, where the user sets the key. Without
    /// a session (the user cancelled the dialog), asks the desktop for the shortcut again.</summary>
    internal static void Configure()
    {
        if (Settings is not { } s)
            return;
        if (!Available)
        {
            _ = StartAsync();
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(s.File, s.Args) { UseShellExecute = false })?.Dispose();
        }
        catch (Win32Exception ex)
        {
            Logger.WriteLine($"Shortcut settings ({s.File}) did not open: {ex.Message}");
        }
    }

    internal static void Stop()
    {
        DBusConnection? conn;
        lock (Lock)
        {
            conn = _conn;
            _conn = null;
            _session = null;
            StopKeyWatch();
        }
        Available = false;
        Trigger = null;
        conn?.Dispose();
    }

    private static ValueTask<IDisposable> Watch<T>(DBusConnection conn, string path, string iface, string member,
        MessageValueReader<T> reader, Action<T> handler) =>
        conn.WatchSignalAsync(Service, path, iface, member, reader,
            n =>
            {
                if (n.HasValue)
                    handler(n.Value);
            }, ObserverFlags.None, false);

    // A portal call answers in the Response signal of a Request object. Its path follows
    // from our bus name and handle_token, so the watch starts before the call.
    private static async Task<Dictionary<string, VariantValue>> Request(
        DBusConnection conn, string method, string signature, BodyWriter body)
    {
        string token = NextToken();
        string path = $"{DesktopPath}/request/{conn.UniqueName!.TrimStart(':').Replace('.', '_')}/{token}";
        var done = new TaskCompletionSource<Dictionary<string, VariantValue>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await Watch(conn, path, "org.freedesktop.portal.Request", "Response",
            (m, _) =>
            {
                var r = m.GetBodyReader();
                uint code = r.ReadUInt32();
                return (code, results: r.ReadDictionaryOfStringToVariantValue());
            },
            reply =>
            {
                if (reply.code == 1)
                    done.TrySetCanceled();
                else if (reply.code != 0)
                    done.TrySetException(new InvalidOperationException($"{method}: response {reply.code}"));
                else
                    done.TrySetResult(reply.results);
            });
        await conn.CallMethodAsync(Message(conn, method, signature, body, token), (m, _) => m.GetBodyReader().ReadObjectPathAsString(), null);
        // The desktop may wait for the user in a dialog.
        return await done.Task.WaitAsync(TimeSpan.FromMinutes(10));
    }

    private static MessageBuffer Message(DBusConnection conn, string method, string signature, BodyWriter body, string token)
    {
        var writer = conn.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(Service, DesktopPath, Iface, method, signature, MessageFlags.None);
            body(ref writer, token);
            return writer.CreateMessage();
        }
        finally { writer.Dispose(); }
    }

    // Activated / Deactivated: (o session, s id, t timestamp, a{sv} options).
    private static string? ReadShortcutId(Message m, object? _)
    {
        var r = m.GetBodyReader();
        string session = r.ReadObjectPathAsString();
        string id = r.ReadString();
        return session == _session ? id : null;
    }

    /// <summary>The evdev code of a trigger without modifiers ("F7"), or null.</summary>
    internal static ushort? TriggerKey =>
        Trigger is { } t && !TriggerHasModifier ? Input.KeyState.CodeOf(t) : null;

    // KDE ends a held shortcut when another key is typed and then sends no release.
    // When this user can read the trigger key, its own release ends the session.
    private static void OnKey(string? id, bool down)
    {
        if (id != ShortcutId)
            return;
        if (down)
        {
            if (Dictation.KeyDown(deferTyping: TriggerHasModifier) && TriggerKey is { } code)
                StartKeyWatch(code);
        }
        else
        {
            lock (Lock)
                if (_keyWatch != null)
                    return;
            Dictation.ShortcutKeyUp();
        }
    }

    private static void StartKeyWatch(ushort code)
    {
        lock (Lock)
        {
            StopKeyWatch();
            _keySeen = false;
            // One shot at a time, so a slow poll cannot overlap the next.
            _keyWatch = new Timer(_ => PollKey(code), null, 0, Timeout.Infinite);
        }
    }

    // Seen down and now up: a real release. Never seen down: this user cannot read the
    // key, so the desktop's events decide.
    private static void PollKey(ushort code)
    {
        bool open;
        lock (Lock)
            open = _keyWatch != null && _keys == null;
        // Opening is slow, so it runs outside the lock; the first poll opens.
        var opened = open ? Input.KeyState.Open(code) : null;
        bool released, unreadable;
        lock (Lock)
        {
            if (_keyWatch == null)
            {
                opened?.Dispose();
                return;
            }
            _keys ??= opened;
            bool down = _keys?.IsDown() == true;
            if (down && Dictation.Listening)
            {
                _keySeen = true;
                _keyWatch.Change(100, Timeout.Infinite);
                return;
            }
            released = _keySeen && !down;
            unreadable = !_keySeen && !down;
            StopKeyWatch();
        }
        if (released)
            Dictation.KeyUp();
        else if (unreadable)
            Logger.WriteLine("Shortcut portal: the trigger key is not readable, so the desktop's events end dictation");
    }

    private static void StopKeyWatch()
    {
        _keyWatch?.Dispose();
        _keyWatch = null;
        _keys?.Dispose();
        _keys = null;
    }

    // ShortcutsChanged: (o session, a(sa{sv}) shortcuts).
    private static string? ReadChangedTrigger(Message m, object? _)
    {
        var r = m.GetBodyReader();
        if (r.ReadObjectPathAsString() != _session)
            return Trigger;
        string? trigger = null;
        var end = r.ReadArrayStart(DBusType.Struct);
        while (r.HasNext(end))
        {
            r.AlignStruct();
            string id = r.ReadString();
            var props = r.ReadDictionaryOfStringToVariantValue();
            if (id == ShortcutId && props.TryGetValue("trigger_description", out var t))
                trigger = t.GetString();
        }
        return trigger;
    }

    private static string? TriggerOf(VariantValue shortcuts)
    {
        for (int i = 0; i < shortcuts.Count; i++)
        {
            var item = shortcuts.GetItem(i);
            if (item.GetItem(0).GetString() != ShortcutId)
                continue;
            var props = item.GetItem(1);
            for (int j = 0; j < props.Count; j++)
            {
                var entry = props.GetDictionaryEntry(j);
                if (entry.Key.GetString() == "trigger_description")
                    return entry.Value.GetString();
            }
        }
        return null;
    }

    private static void OnTrigger(string? trigger)
    {
        trigger = trigger is { Length: > 0 } ? trigger : null;
        if (trigger == Trigger)
            return;
        Trigger = trigger;
        Dictation.NotifyChanged();
    }

    private static string NextToken() => "ghelper" + Interlocked.Increment(ref _token);
}
