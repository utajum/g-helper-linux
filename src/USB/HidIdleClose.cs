namespace GHelper.Linux.USB;

/// <summary>
/// Closes a hidraw stream after a time with no use. An open hidraw node keeps its
/// USB controller at full power, so the keyboard controller cannot runtime-suspend.
/// </summary>
internal sealed class HidIdleClose
{
    private readonly object _lock;
    private readonly int _idleMs;
    private readonly Action _close;
    private readonly Timer _timer;
    private long _lastUse;

    /// <summary>The owner holds <paramref name="streamLock"/> for each use of the stream.</summary>
    public HidIdleClose(object streamLock, int idleMs, Action close)
    {
        _lock = streamLock;
        _idleMs = idleMs;
        _close = close;
        _timer = new Timer(_ => OnTimer(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Call with the lock held, before each use of the stream.</summary>
    public void Touch()
    {
        _lastUse = Environment.TickCount64;
        _timer.Change(_idleMs, Timeout.Infinite);
    }

    private void OnTimer()
    {
        lock (_lock)
        {
            // A timer that was already due can run after a later Touch.
            long wait = _idleMs - (Environment.TickCount64 - _lastUse);
            if (wait <= 0)
                _close();
            else
                _timer.Change(wait, Timeout.Infinite);
        }
    }
}
