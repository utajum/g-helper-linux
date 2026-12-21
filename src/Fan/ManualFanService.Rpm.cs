using GHelper.Linux.Platform.Linux;
using GHelper.Linux.Helpers;

namespace GHelper.Linux.Fan;

public static partial class ManualFanService
{
    private static int _target;
    private static int[] _duties = new int[2];
    private static int _ticks;
    private static int _stall;
    private static bool _hot;
    public static int Target => Volatile.Read(ref _target);
    public static string RpmError { get; private set; } = "";

    private static int Sensor(string driver, string node)
    {
        var dir = SysfsHelper.FindAllHwmonByName(driver).FirstOrDefault(d => File.Exists(Path.Combine(d,node)));
        return dir == null ? -1 : SysfsHelper.ReadInt(Path.Combine(dir,node),-1);
    }

    internal static (int Cpu,int Gpu) Rpms() =>
        (Sensor("asus","fan1_input"),Sensor("asus","fan2_input"));

    internal static bool Hold(int rpm)
    {
        if (Cli.ControlHost.Client)
        {
            var result=Cli.ControlHost.Call("--fan-rpm",rpm.ToString());
            RpmError=result.Exit==0?"":result.Text;
            return result.Exit==0;
        }
        lock (_lock)
        {
            if (!RpmControl.Valid(rpm) || !RyzenPower.ManualZ13) return false;
            if (Running && Target==0 && _fans!=2)
            {
                RpmError = "Manual EC curve active";
                return false;
            }
            RpmError = "";
            if (!Running)
            {
                var (cpu,gpu) = Rpms();
                if (cpu<0 || gpu<0) { RpmError="Fan sensors unavailable"; return false; }
                var channel = EcFanChannel.Open(false,cpu,out _);
                if (channel == null || channel.Probe.Fans != 2)
                {
                    channel?.Dispose();
                    RpmError="EC unavailable";
                    return false;
                }
                _channel=channel;
                _fans=2;
                _hot=false;
                _timer=new System.Timers.Timer(TickMs);
                _timer.Elapsed+=(_,_)=>Tick();
                Running=true;
            }
            if (Target==0) _duties=[RpmControl.Initial(rpm,8700),RpmControl.Initial(rpm,8900)];
            _target=rpm;
            _ticks=_stall=0;
            try
            {
                HoldTick();
                _timer!.Start();
                return true;
            }
            catch(Exception ex) { FailHold(ex); return false; }
        }
    }

    private static void FailHold(Exception ex)
    {
        RpmError=ex.Message;
        Logger.WriteLine($"Fan RPM stopped: {RpmError}");
        Stop();
    }

    private static void HoldTick()
    {
        int cpu=Sensor("k10temp","temp1_input"),gpu=Sensor("amdgpu","temp1_input");
        var (a,b)=Rpms();
        if (cpu<=0 || gpu<=0 || a<0 || b<0) throw new IOException("Sensor unavailable");
        if (a==0 || b==0)
        {
            if (++_stall>=4) throw new IOException("Fan stalled");
        }
        else _stall=0;
        int temp=Math.Max(cpu,gpu);
        bool wasHot=_hot;
        _hot=temp>=90000 || (_hot && temp>=85000);
        if (_hot) _duties=[100,100];
        else if (wasHot || (_ticks>0 && _ticks%3==0))
        {
            _duties[0]=RpmControl.Next(_duties[0],_target,a);
            _duties[1]=RpmControl.Next(_duties[1],_target,b);
        }
        _ticks++;
        if (_channel==null || !_channel.Set(_duties.Select(ManualFanMath.ToDuty255).ToArray()))
            throw new IOException("EC write failed");
    }

    private static string _remoteRpm = "—";
    private static int _readingRpm;
    internal static string RpmMode
    {
        get
        {
            if (!Cli.ControlHost.Client) return LocalRpm;
            if (Interlocked.Exchange(ref _readingRpm,1)==0)
                Task.Run(() =>
                {
                    try { _remoteRpm = Cli.ControlHost.Call("fan-mode").Text; }
                    finally { Volatile.Write(ref _readingRpm,0); }
                });
            return _remoteRpm;
        }
    }

    private static string LocalRpm => Target>0 ? (_hot ? "thermal 100%" : $"{Target} RPM") :
        Running ? "EC curve" : "—";
}
