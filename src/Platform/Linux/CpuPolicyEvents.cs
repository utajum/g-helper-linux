using System.Diagnostics;
using GHelper.Linux.Helpers;

namespace GHelper.Linux.Platform.Linux;

internal sealed class CpuPolicyEvents : IDisposable
{
    private readonly UdevMonitor devices;
    private readonly CancellationTokenSource stop = new();
    private readonly Action<string> sync;
    private readonly Func<bool> onAc;
    private bool ac;
    private readonly object gate = new();

    internal CpuPolicyEvents(Func<bool> onAc, Action<string> sync)
    {
        this.onAc = onAc;
        this.sync = sync;
        ac = onAc();
        devices = new UdevMonitor(["cpu","power_supply"], TimeSpan.FromMilliseconds(500), Batch);
    }

    internal void Start()
    {
        devices.Start();
        _ = WatchResume(stop.Token);
    }

    internal static bool Resumed(string line) =>
        line.StartsWith("/org/freedesktop/login1: org.freedesktop.login1.Manager.PrepareForSleep ", StringComparison.Ordinal)
        && line.EndsWith("(false,)", StringComparison.Ordinal);

    internal void Batch(IReadOnlyList<UdevMonitor.Event> events)
    {
        lock (gate)
        {
            if (stop.IsCancellationRequested) return;
            bool online = events.Any(e => e.Subsystem=="cpu" && e.Action is "online" or "add"
                && e.SysName.StartsWith("cpu",StringComparison.Ordinal) && int.TryParse(e.SysName.AsSpan(3),out _));
            bool changed = false;
            if (events.Any(e => e.Subsystem=="power_supply"))
            {
                bool current = onAc();
                changed = current != ac;
                ac = current;
            }
            if (changed || online)
                sync(changed ? (ac ? "AC" : "battery") : "cpu-online");
        }
    }

    private async Task WatchResume(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "/usr/bin/gdbus",
                    ArgumentList = { "monitor", "--system", "--dest", "org.freedesktop.login1",
                                     "--object-path", "/org/freedesktop/login1" },
                    RedirectStandardOutput = true, UseShellExecute = false
                }) ?? throw new IOException("gdbus unavailable");
                using var registration = token.Register(() => { try { proc.Kill(); } catch (InvalidOperationException) { } });
                Logger.WriteLine($"CPU policy: logind watcher pid={proc.Id}");
                while (await proc.StandardOutput.ReadLineAsync(token) is { } line)
                {
                    if (!Resumed(line)) continue;
                    await Task.Delay(750, token);
                    sync("resume");
                }
                if (!token.IsCancellationRequested) Logger.WriteLine("CPU policy: logind watcher exited");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) { Logger.WriteLine("CPU policy: logind watcher failed",ex); }
            // Reconnect only after the event stream failed. No periodic policy reads.
            try { await Task.Delay(10000,token); }
            catch (OperationCanceledException) { return; }
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        devices.Dispose();
    }
}
