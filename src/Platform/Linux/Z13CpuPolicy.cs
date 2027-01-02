using GHelper.Linux.Helpers;

namespace GHelper.Linux.Platform.Linux;

// Only instantiated by the Z13 control daemon. All calls serialized by ControlHost.
internal sealed class Z13CpuPolicy
{
    private const string Root = "/sys/devices/system/cpu/cpufreq";
    private const string Governor = "scaling_governor";
    private const string Preference = "energy_performance_preference";
    private string? target;
    private string? lastError;
    private static string Read(string dir,string node) => File.ReadAllText(Path.Combine(dir,node)).Trim();
    private static string[] Policies() => Directory.GetDirectories(Root,"policy*")
        .Where(d => int.TryParse(Path.GetFileName(d).AsSpan(6),out _))
        .OrderBy(d => int.Parse(Path.GetFileName(d).AsSpan(6))).ToArray();

    internal string Report { get; private set; } = "cpu_policy=pending";

    internal bool Sync(string? preference=null,bool reset=false,bool inspect=false)
    {
        try
        {
            var dirs=Policies();
            if (dirs.Length==0) throw new IOException("No CPU policies");
            if (reset || preference!=null)
            {
                target=preference;
            }
            // Without an override, retain the platform's prevailing effective EPP.
            target ??= dirs.Select(d=>Read(d,Preference)).GroupBy(x=>x)
                .OrderByDescending(g=>g.Count()).First().Key;
            bool repair=!inspect;
            string? effective=null;
            var issues=new List<string>();
            int fixedCount=0;
            foreach(var d in dirs)
            {
                string name=Path.GetFileName(d);
                try
                {
                    string gov=Read(d,Governor), epp=Read(d,Preference);
                    if (gov=="powersave" && epp==(effective ?? target)) continue;
                    if (repair)
                    {
                        if (Read(d,"scaling_driver")!="amd-pstate-epp")
                            throw new IOException("unexpected driver");
                        if (gov!="powersave")
                        {
                            var (rc,_,err)=SysfsHelper.RunProcessWithStderr(SysfsHelper.SudoPath,
                                ["-n",SysfsHelper.GpuHelperPath,"z13-governor",name],3000);
                            if (rc!=0 || Read(d,Governor)!="powersave")
                                throw new IOException("governor failed "+err);
                            epp=Read(d,Preference);
                        }
                        if (epp!=(effective ?? target))
                        {
                            if (!Read(d,"energy_performance_available_preferences").Split(' ').Contains(effective ?? target)
                                || target=="custom") throw new IOException("unsupported EPP "+target);
                            File.WriteAllText(Path.Combine(d,Preference),effective ?? target);
                        }
                        gov=Read(d,Governor);
                        epp=Read(d,Preference);
                        if (target=="default" && effective==null) effective=epp;
                        if (gov=="powersave" && epp==(effective ?? target)) { fixedCount++; continue; }
                    }
                    issues.Add($"{name}={gov}/{epp}");
                }
                catch(Exception e) { issues.Add(name+"="+e.Message.Trim()); }
            }
            if (effective!=null) target=effective;
            Report=$"governor=powersave epp={target} policies={dirs.Length} matched={dirs.Length-issues.Count} mismatches="+
                (issues.Count==0?"none":string.Join(",",issues));
            if (fixedCount>0) Logger.WriteLine($"CPU policy repaired {fixedCount}: {Report}");
            if (issues.Count==0) { lastError=null;return true; }
        }
        catch(Exception e) { Report="cpu_policy_error="+e.Message; }
        if (lastError!=Report) Logger.WriteLine(Report);
        lastError=Report;
        return false;
    }
}
