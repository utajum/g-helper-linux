namespace GHelper.Linux.Speech;

/// <summary>
/// Rules of hold-to-talk, without processes or UI: when a key starts or stops a
/// session, and where each finished phrase goes. Not thread-safe; the caller locks.
/// </summary>
internal sealed class DictationSession(Func<long> clock, long tapTicks)
{
    internal enum Change { None, Start, Stop }

    // One session from its start until the worker sends its Done.
    private sealed class Run(bool test, bool deferTyping)
    {
        internal readonly bool Test = test;
        internal readonly bool DeferTyping = deferTyping;
        internal bool Typed;
        internal readonly List<string> Deferred = new();
    }

    // Oldest first. The worker sends a stopped session's last phrases and its Done before
    // the next session's phrases, so phrases and Done belong to the first run.
    private readonly List<Run> _runs = new();
    private long _downAt;

    internal bool Active { get; private set; }

    private Run? Current => Active ? _runs[^1] : null;

    /// <summary>The hotkey went down: starts a session, or stops the running one.
    /// <paramref name="deferTyping"/>: the hotkey holds a modifier, so the text waits
    /// for the end instead of firing shortcuts.</summary>
    internal Change KeyDown(bool deferTyping)
    {
        if (Active)
            return End();
        _downAt = clock();
        return Begin(test: false, deferTyping);
    }

    /// <summary>The hotkey went up. A key that reports release sooner than the tap
    /// time cannot be held, so its session runs until the next press.</summary>
    internal Change KeyUp() =>
        Current is { Test: false } && clock() - _downAt >= tapTicks ? End() : Change.None;

    /// <summary>The desktop shortcut went up. KDE ends a held shortcut when another key
    /// is typed, and then sends no release. So after text was typed this event is not
    /// trusted: the session runs until the next press.</summary>
    internal Change ShortcutKeyUp() => Current is { Typed: true } ? Change.None : KeyUp();

    /// <summary>The Test button: the text goes to the preview only.</summary>
    internal Change BeginTest() => Begin(test: true, deferTyping: false);

    internal Change EndTest() => Current is { Test: true } ? End() : Change.None;

    internal Change End()
    {
        if (!Active)
            return Change.None;
        Active = false;
        return Change.Stop;
    }

    /// <summary>The worker is gone, so no Done comes for the open sessions.</summary>
    internal void Reset()
    {
        Active = false;
        _runs.Clear();
    }

    /// <summary>A finished phrase: the text to type now, or null when it goes to the
    /// preview only (a test, or a G-Helper window has the focus) or waits for the end.</summary>
    internal string? Phrase(string text, bool appWindowActive)
    {
        if (_runs.Count == 0 || _runs[0].Test || appWindowActive)
            return null;
        var run = _runs[0];
        if (!run.DeferTyping)
        {
            run.Typed = true;
            return text + " ";
        }
        run.Deferred.Add(text);
        return null;
    }

    /// <summary>The worker finished a stopped session: its waiting text to type now.</summary>
    internal string Done()
    {
        if (_runs.Count == 0 || _runs[0] == Current)
            return "";
        var run = _runs[0];
        _runs.RemoveAt(0);
        return string.Concat(run.Deferred.Select(t => t + " "));
    }

    private Change Begin(bool test, bool deferTyping)
    {
        if (Active)
            return Change.None;
        Active = true;
        _runs.Add(new Run(test, deferTyping));
        return Change.Start;
    }
}
