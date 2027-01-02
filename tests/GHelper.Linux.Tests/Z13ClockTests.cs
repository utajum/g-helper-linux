using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Tests;

public static class Z13ClockTests
{
    public static void RunAll() => Harness.Scenario("Z13 clocks and OD recovery", _ =>
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var commands = new List<string>();
            int min=600,max=2900;
            bool fail=false;
            void Set(string name,string value) => File.WriteAllText(Path.Combine(dir,name),value);
            void Od() => Set("pp_od_clk_voltage",$"OD_SCLK:\n0: {min}Mhz\n1: {max}Mhz\nOD_RANGE:\nSCLK: 600Mhz 2900Mhz\n");
            Set("power_dpm_force_performance_level","auto");
            Od();
            var gpu = new Z13Clocks(dir,(node,v) =>
            {
                commands.Add(v);
                if (v=="c" && fail) { fail=false; throw new IOException("test"); }
                if (v=="r") (min,max)=(600,2900);
                if (v=="high") min=max=2900;
                if (v=="low") min=max=600;
                if (v.StartsWith("s 0 ")) min=int.Parse(v[4..]);
                if (v.StartsWith("s 1 ")) max=int.Parse(v[4..]);
                if (node!="pp_od_clk_voltage") Set(node,v);
                Od();
            });
            foreach(var (lo,hi,ok) in new[]{(599,2900,true),(600,2901,true),(900,800,true),(600,2000,false)})
            {
                try { gpu.Apply("manual",lo,hi,ok); throw new Exception("accepted invalid request"); }
                catch(ArgumentException) { }
            }
            Harness.AssertEqual(0,commands.Count,"no implicit writes");
            gpu.Apply("manual",1200,2200,true);
            Harness.AssertEqual("manual,s 0 1200,s 1 2200,c",string.Join(",",commands),"OD pair");
            commands.Clear();
            gpu.Apply("high");
            Harness.AssertEqual("manual,r,c,auto,high",string.Join(",",commands),"clear hard minimum first");
            gpu.Apply("low");
            gpu.Apply("auto");
            gpu.Apply("manual",1500,1500,true);
            fail=true;
            try { gpu.Apply("manual",1000,1800,true); throw new Exception("missed failed commit"); }
            catch(IOException) { }
            Harness.AssertEqual("auto",gpu.ReadState().Mode,"rollback");
            var bytes = new byte[264];
            bytes[0]=8; bytes[1]=1; bytes[2]=3;
            bytes[174]=0x98;bytes[175]=8;bytes[224]=0x54;bytes[225]=11;
            var path = Path.Combine(dir,"gpu_metrics");
            File.WriteAllBytes(path,bytes);
            Harness.AssertEqual(2200,gpu.ReadMetrics()!.Average,"average");
            Harness.AssertEqual(2900,gpu.ReadMetrics()!.Limit,"limit");
            bytes[3]=1;
            File.WriteAllBytes(path,bytes);
            Harness.AssertEqual(true,gpu.ReadMetrics()==null,"unknown format");
        }
        finally { Directory.Delete(dir,true); }
    });
}
