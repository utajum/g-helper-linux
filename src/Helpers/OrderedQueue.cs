namespace GHelper.Linux.Helpers;

/// <summary>
/// Runs actions off the UI thread one after another, in the order they were added.
/// An action that throws is logged under <paramref name="name"/>; the next ones still run.
/// </summary>
public sealed class OrderedQueue(string name)
{
    private readonly object _lock = new();
    private Task _last = Task.CompletedTask;

    public void Run(Action action)
    {
        lock (_lock)
        {
            _last = _last.ContinueWith(_ =>
            {
                try
                { action(); }
                catch (Exception ex) { Logger.WriteLine(name + ": " + ex.Message); }
            }, TaskScheduler.Default);
        }
    }
}
