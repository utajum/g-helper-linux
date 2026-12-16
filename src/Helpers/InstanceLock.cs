namespace GHelper.Linux.Helpers;

/// <summary>The per-user lock file that keeps one app instance.</summary>
internal static class InstanceLock
{
    /// <summary>Opens <paramref name="path"/> for this process alone, and tries again until
    /// <paramref name="wait"/> passes. Null while another instance holds it.</summary>
    internal static FileStream? Take(string path, TimeSpan wait)
    {
        var until = DateTime.UtcNow + wait;
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < until)
            {
                Thread.Sleep(100);
            }
            catch (IOException)
            {
                return null;
            }
        }
    }

    /// <summary>The lock file of this user's G-Helper.</summary>
    internal static string UserPath =>
        Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "/tmp", "ghelper.lock");

    /// <summary>True while an instance holds the lock, for example while it starts.</summary>
    internal static bool IsHeld(string path)
    {
        using var file = Take(path, TimeSpan.Zero);
        return file == null;
    }

    /// <summary>How long a new instance waits for the lock. Restart to apply starts the new version
    /// as a child of the old one, which holds the lock while it shuts down: a child of a process
    /// with the same name waits up to 10 s. A second launch waits 500 ms.</summary>
    internal static TimeSpan WaitTime(string proc = "/proc")
    {
        try
        {
            string? ppid = File.ReadLines(Path.Combine(proc, "self", "status"))
                .FirstOrDefault(l => l.StartsWith("PPid:"))?[5..].Trim();
            if (ppid != null
                && File.ReadAllText(Path.Combine(proc, ppid, "comm")) == File.ReadAllText(Path.Combine(proc, "self", "comm")))
                return TimeSpan.FromSeconds(10);
        }
        catch { }
        return TimeSpan.FromMilliseconds(500);
    }
}
