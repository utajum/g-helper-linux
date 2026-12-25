using GHelper.Linux.Platform;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Tests;

public static class RyzenIGpuCurveOptimizerTests
{
    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Ryzen iGPU curve optimizer backend ---");

        Harness.Scenario("IGpuCO_RejectsUnsupportedAndOutOfRangeWithoutSending", _ =>
        {
            var calls = new List<(uint command, uint arg)>();
            var unavailable = new RyzenIGpuCurveOptimizer(() => false, (cmd, arg) =>
            {
                calls.Add((cmd, arg));
                return (1, new uint[] { 0 });
            });
            Harness.AssertEqual(CurveOptimizerApplyStatus.Unsupported, unavailable.Apply(-5).Status, "unsupported status");
            var available = new RyzenIGpuCurveOptimizer(() => true, (cmd, arg) =>
            {
                calls.Add((cmd, arg));
                return (1, new uint[] { 0 });
            });
            Harness.AssertEqual(CurveOptimizerApplyStatus.InvalidOffset, available.Apply(-31).Status, "minimum bound");
            Harness.AssertEqual(CurveOptimizerApplyStatus.InvalidOffset, available.Apply(1).Status, "maximum bound");
            Harness.AssertEqual(0, calls.Count, "no mailbox commands sent");
        });

        Harness.Scenario("IGpuCO_UsesReadWriteReadAndSignedOffset", _ =>
        {
            var calls = new List<(uint command, uint arg)>();
            int read = 0;
            var backend = new RyzenIGpuCurveOptimizer(() => true, (cmd, arg) =>
            {
                calls.Add((cmd, arg));
                if (cmd == 0x20)
                {
                    read++;
                    return (1, new[] { read == 1 ? 0u : 0xFFFBu });
                }
                return (1, Array.Empty<uint>());
            });
            var result = backend.Apply(-5);
            Harness.AssertEqual(CurveOptimizerApplyStatus.Accepted, result.Status, "apply result");
            Harness.AssertEqual(0, result.PreviousOffset, "prior offset");
            Harness.AssertEqual(-5, result.ReadbackOffset, "readback offset");
            Harness.AssertEqual(3, calls.Count, "read/write/read count");
            Harness.AssertEqual((0x20u, 0u), calls[0], "pre-read");
            Harness.AssertEqual((0x1Fu, 0xFFFBu), calls[1], "signed write argument");
            Harness.AssertEqual((0x20u, 0u), calls[2], "post-read");
        });

        Harness.Scenario("IGpuCO_DoesNotWriteWhenInitialReadFails", _ =>
        {
            int calls = 0;
            var backend = new RyzenIGpuCurveOptimizer(() => true, (cmd, arg) =>
            {
                calls++;
                return (0xFE, null);
            });
            Harness.AssertEqual(CurveOptimizerApplyStatus.Unsupported, backend.Apply(-5).Status, "unknown read command");
            Harness.AssertEqual(1, calls, "only initial read attempted");
        });

        Harness.Scenario("IGpuCO_ReportsFirmwareRejection", _ =>
        {
            var backend = new RyzenIGpuCurveOptimizer(() => true, (cmd, arg) =>
                cmd == 0x20 ? (1u, new uint[] { 0 }) : (0xFDu, null));
            Harness.AssertEqual(CurveOptimizerApplyStatus.Rejected, backend.Apply(-10).Status, "rejected status");
        });

        Harness.Scenario("IGpuCO_ReportsBusyWithoutRetry", _ =>
        {
            int writes = 0;
            var backend = new RyzenIGpuCurveOptimizer(() => true, (cmd, arg) =>
            {
                if (cmd == 0x20) return (1u, new uint[] { 0 });
                writes++;
                return (0xFCu, null);
            });
            Harness.AssertEqual(CurveOptimizerApplyStatus.Busy, backend.Apply(-5).Status, "busy status");
            Harness.AssertEqual(1, writes, "single write attempt");
        });

        Harness.Scenario("IGpuCO_ReportsPostReadFailure", _ =>
        {
            int reads = 0;
            var backend = new RyzenIGpuCurveOptimizer(() => true, (cmd, arg) =>
            {
                if (cmd != 0x20) return (1u, Array.Empty<uint>());
                reads++;
                return reads == 1 ? (1u, new uint[] { 0 }) : (0xFFu, null);
            });
            Harness.AssertEqual(CurveOptimizerApplyStatus.ReadbackFailed, backend.Apply(-5).Status, "post-read status");
        });

        Harness.Scenario("IGpuCO_ReportsReadbackMismatch", _ =>
        {
            int read = 0;
            var backend = new RyzenIGpuCurveOptimizer(() => true, (cmd, arg) =>
            {
                if (cmd == 0x20)
                    return (1u, new[] { read++ == 0 ? 0u : 0xFFFCu });
                return (1u, Array.Empty<uint>());
            });
            var result = backend.Apply(-5);
            Harness.AssertEqual(CurveOptimizerApplyStatus.Mismatch, result.Status, "mismatch status");
            Harness.AssertEqual(-4, result.ReadbackOffset, "reported readback");
        });
    }
}
