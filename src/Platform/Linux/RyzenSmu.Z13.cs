using GHelper.Linux.I18n;

namespace GHelper.Linux.Platform.Linux;

public sealed partial class RyzenSmu
{
    internal readonly record struct Limits(float Spl, float Sppt, float Fppt);

    internal sealed record PowerReport(Limits Request, uint? SplStatus = null,
        uint? FastStatus = null, uint? SlowStatus = null, Limits? First = null,
        Limits? Latest = null, long SentAt = 0, long SampleMs = 0, int Samples = 0,
        int SplHits = 0, int SpptHits = 0, int FpptHits = 0, string? Error = null);

    internal const int MinPowerWatts = 1;
    internal const int MaxPowerWatts = 120;
    internal static bool ValidWatts(int watts) => watts is >= MinPowerWatts and <= MaxPowerWatts;

    // Process-wide: device re-detection must not silently clear a failed transaction.
    private static bool _mailboxFault;

    private static Limits ReadZ13Limits()
    {
        var table = ReadSysfsBytes(DriverPath + "/pm_table", 3664);
        if (table.Length != 3664)
            throw new IOException($"Short PM table: {table.Length}");
        float a = BitConverter.ToSingle(table, 0);
        float b = BitConverter.ToSingle(table, 8);
        float c = BitConverter.ToSingle(table, 16);
        if (!float.IsFinite(a) || !float.IsFinite(b) || !float.IsFinite(c) || a <= 0 || b <= 0 || c <= 0)
            throw new IOException("Invalid PM power limits");
        return new Limits(a, c, b);
    }

    internal static Limits? SampleZ13Limits() => RyzenPower.WithSmuLock<Limits?>(() =>
    {
        lock (_smuLock)
        {
            if (_mailboxFault || !RyzenPower.ManualZ13)
                return null;
            try
            {
                if (BitConverter.ToUInt32(ReadSysfsBytes(DriverPath + "/pm_table_version", 4)) != 0x64020c ||
                    BitConverter.ToUInt64(ReadSysfsBytes(DriverPath + "/pm_table_size", 8)) != 3664)
                    return null;
                return ReadZ13Limits();
            }
            catch (Exception ex)
            {
                Helpers.Logger.WriteLine("Z13 PM read failed", ex);
                return null;
            }
        }
    });

    internal PowerReport ApplyZ13Power(int sustained, int fast, int slow) =>
        Cli.ControlHost.Client
            ? System.Text.Json.JsonSerializer.Deserialize(Cli.ControlHost.Require("ppt",sustained.ToString(),fast.ToString(),slow.ToString()),
                Cli.WireJson.Default.PowerReport)!
            : SendPower(sustained, fast, slow, false);

    internal PowerReport ApplyFppt(int watts) => SendPower(0, watts, 0, true);

    private PowerReport SendPower(int sustained, int fast, int slow, bool fastOnly)
    {
        var report = new PowerReport(new Limits(sustained, slow, fast));
        return RyzenPower.WithSmuLock(() =>
        {
            lock (_smuLock)
            {
                if (_mailboxFault)
                    return report with { Error = Labels.Get("z13_power_fault") };
                if (!RyzenPower.ManualZ13 || !IsAvailable || _codename != CODENAME_STRIX_HALO ||
                    CmdPath != Mp1CmdPath || !IsWritable(Mp1CmdPath) || !IsWritable(SmuArgsPath) ||
                    !int.TryParse(SysfsHelper.ReadAttribute(CodenamePath), out int cpu) || cpu != CODENAME_STRIX_HALO ||
                    !uint.TryParse(SysfsHelper.ReadAttribute("/sys/module/ryzen_smu/parameters/smu_timeout_attempts"), out uint attempts) ||
                    attempts == 0)
                    return report with { Error = Labels.Get("not_available_short") };

                if (!ValidWatts(fast) || (!fastOnly && (!ValidWatts(sustained) || !ValidWatts(slow) ||
                    sustained > slow || slow > fast)))
                    return report with { Error = Labels.Get("failed") + $" ({MinPowerWatts}–{MaxPowerWatts} W, SPL ≤ SPPT ≤ FPPT)" };

                try
                {
                    if (BitConverter.ToUInt32(ReadSysfsBytes(DriverPath + "/pm_table_version", 4)) != 0x64020c ||
                        BitConverter.ToUInt64(ReadSysfsBytes(DriverPath + "/pm_table_size", 8)) != 3664)
                        return report with { Error = Labels.Get("not_available_short") };

                    var previous = ReadZ13Limits();
                    Helpers.Logger.WriteLine($"Z13 before MP1: SPL={previous.Spl} FPPT={previous.Fppt} SPPT={previous.Sppt}");

                    if (fastOnly)
                    {
                        report = report with { Request = previous with { Fppt = fast } };
                        if (fast + 0.01f < previous.Sppt)
                            return report with { Error = $"FPPT below current Slow PPT ({previous.Sppt} W)" };
                    }
                    // The driver bounds the idle and response polls in smu_send_command.
                    // No helper process, raw SMN writes, EC fallback or retry.
                    foreach (var (id, watts) in fastOnly ? new[] { (0x15u, fast) } : new[] { (0x14u, sustained), (0x15u, fast), (0x16u, slow) })
                    {
                        Helpers.Logger.WriteLine($"Z13 MP1 request 0x{id:X2} {watts} W");
                        long start = Environment.TickCount64;
                        var (status, response) = SendRsmuCommandRaw(id, checked((uint)watts * 1000));
                        long elapsed = Environment.TickCount64 - start;
                        Helpers.Logger.WriteLine($"Z13 MP1 response 0x{id:X2} status=0x{status:X2} elapsed={elapsed}ms");
                        report = id switch
                        {
                            0x14 => report with { SplStatus = status },
                            0x15 => report with { FastStatus = status },
                            _ => report with { SlowStatus = status }
                        };
                        if (status != SMU_RETURN_OK || response == null || elapsed >= 200)
                        {
                            _mailboxFault = true;
                            return report with { Error = Labels.Get("z13_power_fault") };
                        }
                    }

                    report = report with { SentAt = Environment.TickCount64 };
                    Thread.Sleep(250);
                    var first = ReadZ13Limits();
                    Helpers.Logger.WriteLine($"Z13 PM +250ms: {first}");
                    return report with { First = first };
                }
                catch (Exception ex)
                {
                    _mailboxFault = true;
                    Helpers.Logger.WriteLine("Z13 MP1 transaction stopped; hardware state unknown", ex);
                    return report with { Error = Labels.Get("z13_power_fault") };
                }
            }
        });
    }
}
