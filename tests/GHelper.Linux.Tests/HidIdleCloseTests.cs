// Idle close of a hidraw stream: the close runs once after a time with no use,
// and each use starts that time again.

using GHelper.Linux.USB;

namespace GHelper.Linux.Tests;

public static class HidIdleCloseTests
{
    private const int IdleMs = 300;

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- HID idle close ---");

        Harness.Scenario("HidIdleClose_ClosesOnceAfterIdle", _ =>
        {
            var gate = new object();
            int closed = 0;
            var idle = new HidIdleClose(gate, IdleMs, () => closed++);

            lock (gate)
                idle.Touch();
            Harness.AssertEqual(0, Volatile.Read(ref closed), "right after use");
            Harness.Assert(WaitFor(() => Volatile.Read(ref closed) == 1), "closed after idle");
            Thread.Sleep(IdleMs * 2);
            Harness.AssertEqual(1, Volatile.Read(ref closed), "no second close");
        });

        Harness.Scenario("HidIdleClose_UseKeepsStreamOpen", _ =>
        {
            var gate = new object();
            int closed = 0;
            var idle = new HidIdleClose(gate, IdleMs, () => closed++);

            // Uses 30 ms apart for 3 idle periods.
            for (int i = 0; i < 30; i++)
            {
                lock (gate)
                    idle.Touch();
                Thread.Sleep(30);
            }
            Harness.AssertEqual(0, Volatile.Read(ref closed), "while in use");
            Harness.Assert(WaitFor(() => Volatile.Read(ref closed) == 1), "closed after the last use");
        });
    }

    private static bool WaitFor(Func<bool> done)
    {
        for (int i = 0; i < 100 && !done(); i++)
            Thread.Sleep(50);
        return done();
    }
}
