using GHelper.Linux.Helpers;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Cli;

internal static class IgpuCli
{
    internal static event Action? MarginChanged;
    internal static void RefreshCo() => MarginChanged?.Invoke();
    internal static bool Matches(IReadOnlyList<string> args) =>
        args.Count > 0 && (args[0]=="--gfxoff" || args[0]=="--fppt" || args[0].StartsWith("--igpu-", StringComparison.Ordinal));

    internal static int Run(IReadOnlyList<string> args)
    {
        CliReply reply;
        try
        {
            if (IgpuRequest.Parse(args) == null)
                reply = Usage();
            else
            {
                using var lease = InstanceLock.Take(InstanceLock.UserPath,TimeSpan.Zero);
                if (lease != null)
                    reply = Execute(args, null);
                else if (CommandIpc.Call(args,TimeSpan.FromSeconds(40)) is { } result)
                    reply = new(result.Exit,result.Text);
                else
                    reply = new(CliExit.Unavailable,"G-Helper busy or unreachable. Check --igpu-status before retrying.");
            }
        }
        catch (Exception ex) { reply = new(CliExit.Failed,ex.Message); }
        (reply.Exit == 0 ? Console.Out : Console.Error).WriteLine(reply.Text.TrimEnd());
        return reply.Exit;
    }

    private static CliReply Usage() => new(CliExit.Usage,IgpuRequest.Help);

    internal static CliReply Execute(IReadOnlyList<string> args, RyzenSmu? existing)
    {
        var cmd = IgpuRequest.Parse(args);
        if (cmd == null) return Usage();
        try
        {
            if (!File.ReadAllText("/sys/class/dmi/id/product_name").Contains("GZ302EA",StringComparison.OrdinalIgnoreCase)
                || Z13Clocks.Find() is not { } gpu)
                return new(CliExit.Unsupported,"Z13 GZ302EA / Radeon 8060S not detected.");
            if (cmd.Kind.StartsWith("gfxoff:",StringComparison.Ordinal))
            {
                var (code, text) = GfxOff.Request(cmd.Kind[7..]);
                return new(code,text);
            }
            if (cmd.Kind == "fppt")
            {
                var r = (existing ?? new RyzenSmu()).ApplyFppt(cmd.Min);
                bool match = r.FastStatus==1 && r.First is {} x && Math.Abs(x.Fppt-cmd.Min)<0.1;
                return new(match ? 0:1,
                    $"requested_fppt_w={cmd.Min} mp1_15={r.FastStatus?.ToString("X2") ?? "unknown"} readback_250ms={r.First} {r.Error}");
            }
            if (cmd.Kind == "margin")
            {
                var smu = existing ?? new RyzenSmu();
                if (!smu.IsIGpuSupported) return new(CliExit.Unsupported,smu.UnavailableReason ?? "RSMU unavailable");
                var r = smu.Apply(cmd.Min);
                MarginChanged?.Invoke();
                return new(r.Accepted ? CliExit.Ok : CliExit.Failed,
                    $"requested_co={cmd.Min} command={r.Status} previous_co={Value(r.PreviousOffset)} hardware_co={Value(r.ReadbackOffset)} {r.Detail}");
            }
            if (cmd.Kind == "status")
            {
                var s = gpu.ReadState();
                var co = (existing ?? new RyzenSmu()).ReadIgpuMargin();
                return Report(gpu,s,$"hardware_co={Value(co)}",co.HasValue);
            }
            // The explicit manual CLI request is the equivalent of the GUI confirmation.
            if (cmd.Kind=="manual")
            {
                var bounds = gpu.ReadState();
                if (cmd.Min<bounds.Floor || cmd.Max>bounds.Ceiling)
                    return new(CliExit.Usage,$"Expected {bounds.Floor} <= min <= max <= {bounds.Ceiling} MHz.");
            }
            var state = gpu.Apply(cmd.Kind,cmd.Min,cmd.Max,confirmed:cmd.Kind=="manual");
            return Report(gpu,state,$"request={cmd.Kind} driver_match=true",true,true);
        }
        catch (Exception ex) { return new(CliExit.Failed,ex.Message); }
    }

    private static string Value(int? v) => v?.ToString() ?? "unknown";
    private static CliReply Report(Z13Clocks gpu,Z13Clocks.State s,string prefix,bool valid,bool applied=false)
    {
        Z13Clocks.Metrics? m = null;
        try { m = gpu.ReadMetrics(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        static string Clock(int? v) => v is > 0 and < 65535 ? Value(v) : "unknown";
        var complete = m is { Limit: >0 and <65535, Average: >0 and <65535 };
        return new(valid && (complete || applied) ? CliExit.Ok : CliExit.Failed,
            $"{prefix}\nmode={s.Mode} driver_min_mhz={s.Min} driver_max_mhz={s.Max} range_mhz={s.Floor}..{s.Ceiling}\n" +
            $"firmware_limit_mhz={Clock(m?.Limit)} average_mhz={Clock(m?.Average)}");
    }
}
