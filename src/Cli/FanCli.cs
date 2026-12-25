using GHelper.Linux.Fan;
using GHelper.Linux.Helpers;

namespace GHelper.Linux.Cli;

internal static class FanCli
{
    internal static bool Matches(IReadOnlyList<string> args) => args.Count>0 &&
        args[0] is "--fan-rpm" or "--fan-status";

    internal static (int Exit,string Text) Execute(IReadOnlyList<string> args)
    {
        if (args is ["--fan-rpm","auto"])
            ManualFanService.Stop();
        else if (args is ["--fan-rpm",var raw] && int.TryParse(raw,out int rpm) && RpmControl.Valid(rpm))
        {
            if (!ManualFanService.Hold(rpm))
                return (1,"Cannot hold RPM. " + ManualFanService.RpmError);
        }
        else if (args is not ["--fan-status"])
            return (64,"Use --fan-status or --fan-rpm 2000..8700|auto");
        var (a,b)=ManualFanService.Rpms();
        return (a<0 || b<0 ? 1:0, $"cpu_rpm={a} gpu_rpm={b} target_rpm={ManualFanService.Target} control={ManualFanService.RpmMode} {ManualFanService.RpmError}");
    }

    internal static int Run(string[] args)
    {
        try
        {
            using var lease=InstanceLock.Take(InstanceLock.UserPath,TimeSpan.Zero);
            var result=lease==null ? CommandIpc.Call(args,TimeSpan.FromSeconds(40)) ??
                (69,"G-Helper unavailable") : Execute(args);
            (result.Item1==0?Console.Out:Console.Error).WriteLine(result.Item2);
            if (lease==null || result.Item1!=0 || ManualFanService.Target==0) return result.Item1;
            // Keep the EC watchdog alive only while this foreground command owns the lock.
            using var done=new ManualResetEventSlim();
            Console.CancelKeyPress+=(_,e)=>{e.Cancel=true;done.Set();};
            CommandIpc.StartServer(_=>{},a=>
            {
                if (Matches(a)) return Execute(a);
                if (IgpuCli.Matches(a))
                {
                    var reply=IgpuCli.Execute(a,null);
                    return (reply.Exit,reply.Text);
                }
                return (69,"Stop foreground RPM control with --fan-rpm auto before starting the desktop app.");
            });
            Console.Error.WriteLine("Foreground RPM control. Ctrl+C or --fan-rpm auto releases the fans.");
            while (!done.Wait(1000) && ManualFanService.Target>0)
                Console.WriteLine(Execute(["--fan-status"]).Text);
            Thread.Sleep(150);
            CommandIpc.Stop();
            return ManualFanService.RpmError.Length==0 ? 0:1;
        }
        catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}
        finally { ManualFanService.Stop(); }
    }
}
