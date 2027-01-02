using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using GHelper.Linux.Fan;
using GHelper.Linux.Helpers;
using GHelper.Linux.Mode;
using GHelper.Linux.Platform;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Cli;

[JsonSerializable(typeof(RyzenSmu.PowerReport))]
[JsonSerializable(typeof(CurveOptimizerApplyResult))]
internal partial class WireJson : JsonSerializerContext { }

internal static class ControlHost
{
    private static readonly Z13CpuPolicy Cpu = new();
    private static readonly object Gate = new();
    internal static bool Server { get; private set; }
    internal static bool Client => !Server && File.Exists(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".config/systemd/user/default.target.wants/ghelper-control.service"));

    internal static (int Exit,string Text) Call(params string[] args) =>
        CommandIpc.Call(args, TimeSpan.FromSeconds(15), CommandIpc.ControlPath)
        ?? (69,"G-Helper control service unavailable. Check systemctl --user status ghelper-control.");

    internal static string Require(params string[] args)
    {
        var r=Call(args);
        if (r.Exit==0 && args is ["--igpu-margin",_] && CommandIpc.IsListening())
            CommandIpc.TrySend("refresh-co");
        if (r.Exit!=0) throw new IOException(r.Text);
        return r.Text;
    }

    internal static int? Dispatch(string[] args)
    {
        if (args is ["--daemon"]) return Run();
        if (!Client)
            return args is ["--control-status"] ? PrintUnavailable() : null;
        bool mode = args is ["--mode", "turbo" or "balanced" or "silent" or "list" or "0" or "1" or "2"];
        if (mode && CommandIpc.IsListening()) return null;
        if (!(mode || FanCli.Matches(args) || IgpuCli.Matches(args) ||
              args is ["--control-status"] or ["--cpu-policy"] or ["--cpu-policy","sync"] || args is ["--cpu-boost",_])) return null;
        if (CommandIpc.EncodeCall(args)==null) return 64;
        var r=Call(args);
        if (r.Exit==0 && args is ["--igpu-margin",_] && CommandIpc.IsListening())
            CommandIpc.TrySend("refresh-co");
        (r.Exit==0 ? Console.Out:Console.Error).WriteLine(r.Text.TrimEnd());
        return r.Exit;
    }

    private static int PrintUnavailable()
    {
        Console.Error.WriteLine("G-Helper control service is not enabled.");
        return 69;
    }

    private static string Status() =>
        $"daemon_pid={Environment.ProcessId} profile={App.Power!.GetPlatformProfile()} boost={(App.Power.GetCpuBoost()?1:0)} " +
        $"gpu={Z13Clocks.Find()?.ReadState().Mode} rpm_target={ManualFanService.Target} {Cpu.Report}";

    private static void ApplyProfile(int mode)
    {
        int b=Modes.GetBase(mode);
        if (b is <0 or >2) throw new ArgumentException("Unknown mode");
        string p=AppConfig.GetString($"platform_profile_{b}") ?? new[]{"balanced","performance","low-power"}[b];
        if (App.Power!.GetPlatformProfile()!=p && !(p=="low-power" && App.Power.GetPlatformProfile()=="quiet"))
        {
            App.Wmi!.SetThrottleThermalPolicy(b);
            App.Power.SetPlatformProfile(p);
        }
        int boost=AppConfig.Get($"auto_boost_{mode}",0);
        App.Power.SetCpuBoost(boost==1);
        Cpu.Sync(AppConfig.GetString($"epp_{b}"),reset:true);
        var actual=App.Power.GetPlatformProfile();
        if ((actual!=p && !(p=="low-power" && actual=="quiet")) || App.Power.GetCpuBoost()!=(boost==1))
            throw new IOException("Profile or boost readback mismatch: "+Status());
    }

    private static (int,string) Handle(IReadOnlyList<string> a)
    {
        lock (Gate)
        try
        {
            var smu=App.Smu!;
            if (IgpuCli.Matches(a))
            {
                var r=IgpuCli.Execute(a,smu);
                return (r.Exit,r.Text);
            }
            if (FanCli.Matches(a)) return FanCli.Execute(a);
            switch (a)
            {
                case ["--control-status"]:
                    Cpu.Sync(inspect:true);
                    return (0,Status());
                case ["--cpu-policy"]:
                    return (Cpu.Sync(inspect:true)?0:1,Cpu.Report);
                case ["--cpu-policy","sync"]:
                    return (Cpu.Sync()?0:1,Cpu.Report);
                case ["epp",var epp]:
                    if (!CpuEpp.GetChoices().Contains(epp) || epp=="custom") return (64,"Invalid EPP");
                    return (Cpu.Sync(epp)?0:1,Cpu.Report);
                case ["--mode","list"]: return (0,"balanced turbo silent\n"+Status());
                case ["--mode",var name]:
                    int mode=name switch { "balanced" or "0"=>0,"turbo" or "1"=>1,"silent" or "2"=>2,_=>-1 };
                    if(mode<0) return (64,"Invalid mode");
                    AppConfig.ReloadControl();
                    ApplyProfile(mode);
                    Modes.SetCurrent(mode);
                    AppConfig.Flush();
                    return (0,Status());
                case ["--cpu-boost","on" or "off"]:
                    bool on=a[1]=="on";
                    App.Power!.SetCpuBoost(on);
                    return (App.Power.GetCpuBoost()==on?0:1,Status());
                case ["profile",var profile] when profile is "performance" or "balanced" or "low-power" or "quiet":
                    App.Power!.SetPlatformProfile(profile);
                    Cpu.Sync(reset:true);
                    return (0,Status());
                case ["thermal",var policy] when policy is "0" or "1" or "2":
                    App.Wmi!.SetThrottleThermalPolicy(int.Parse(policy));
                    return (0,"OK");
                case ["co-read"]: return (0,smu.ReadIgpuMargin()?.ToString() ?? "unknown");
                case ["co-write",var co] when int.TryParse(co,out var n) && n is >=-30 and <=0:
                    return (0,JsonSerializer.Serialize(smu.Apply(n),WireJson.Default.CurveOptimizerApplyResult));
                case ["cpu-co",var offset] when int.TryParse(offset,out var cpu):
                    return (smu.SetCoAll(cpu)?0:1,"CPU CO");
                case ["ppt",var sustained,var fast,var slow]:
                    var report=smu.ApplyZ13Power(int.Parse(sustained),int.Parse(fast),int.Parse(slow));
                    return (0,JsonSerializer.Serialize(report,WireJson.Default.PowerReport));
                case ["curve",var index,var payload] when index is "0" or "1" or "2":
                    int fan=int.Parse(index);
                    if (payload=="reset") App.Wmi!.ResetFanCurveToDefaults(fan);
                    else if (payload=="disable") App.Wmi!.DisableFanCurve(fan);
                    else if(payload.Length==32) App.Wmi!.SetFanCurve(fan,Convert.FromHexString(payload));
                    else return (64,"Invalid curve");
                    return (0,"OK");
                case ["fan-sync"]:
                    AppConfig.ReloadControl();
                    ManualFanService.Sync();
                    return (0,ManualFanService.Running?"1":"0");
                case ["fan-mode"]:return (0,ManualFanService.RpmMode);
                case ["fan-stop"]: ManualFanService.Stop();return (0,"OK");
                default:return (64,"Invalid control command");
            }
        }
        catch(Exception ex) { return (1,ex.Message); }
    }

    private static int Run()
    {
        if (!RyzenPower.ManualZ13 || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"))) return 3;
        using var lease=InstanceLock.Take(CommandIpc.ControlPath+".lock",TimeSpan.Zero);
        if(lease==null) return 2;
        Server=true;
        CommandIpc.ControlServer=true;
        using var done=new ManualResetEventSlim();
        using var signal=PosixSignalRegistration.Create(PosixSignal.SIGTERM,c=>{c.Cancel=true;done.Set();});
        for(int i=0;i<45;i++)
        {
            if (Z13Clocks.Find()!=null && File.Exists("/sys/kernel/ryzen_smu_drv/igpu_margin") &&
                File.Exists("/sys/devices/system/cpu/cpufreq/boost")) break;
            Thread.Sleep(1000);
        }
        App.InitControl();
        if (!App.Smu!.IsAvailable) return 69;
        int mode=ModeSlot.Read();
        if(mode<0) mode=Modes.GetCurrent();
        if (!Modes.Exists(mode)) mode=0;
        ApplyProfile(mode);
        var gpu=Z13Clocks.Find() ?? throw new IOException("Radeon iGPU unavailable");
        if(gpu.ReadState().Mode!="auto") gpu.Apply("auto");
        Logger.WriteLine("G-Helper control ready: "+Status());
        CommandIpc.StartServer(_=>{},Handle);
        if (!CommandIpc.IsListening()) return 69;
        using (var events = new CpuPolicyEvents(App.Power!.IsOnAcPower, reason =>
        {
            lock (Gate)
            {
                if (done.IsSet) return;
                Cpu.Sync();
                Logger.WriteLine($"CPU policy event={reason} {Cpu.Report}");
            }
        }))
        {
            events.Start();
            done.Wait();
        }
        CommandIpc.Stop();
        lock(Gate) ManualFanService.Stop();
        return 0;
    }
}
