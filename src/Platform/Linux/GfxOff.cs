using GHelper.Linux.I18n;

namespace GHelper.Linux.Platform.Linux;

internal static class GfxOff
{
    internal static (int Code, string Text) Request(string action)
    {
        if (Cli.ControlHost.Client) return Cli.ControlHost.Call("--gfxoff",action);
        if (action is not ("status" or "allow" or "disable"))
            return (64,"Expected status, allow or disable");
        if (!RyzenPower.ManualZ13 || Z13Clocks.Find() == null)
            return (3,"Z13 GFXOFF unavailable");
        var (rc, output, error) = SysfsHelper.RunProcessWithStderr(SysfsHelper.SudoPath,
            ["-n", SysfsHelper.GpuHelperPath, "gfxoff", action], 5000);
        return (rc < 0 ? 69 : rc, output.Length > 0 ? output :
            error.Length > 0 ? error : "No GFXOFF readback");
    }

    internal static string Format(string text)
    {
        if (!text.StartsWith("action=", StringComparison.Ordinal)) return text;
        var fields = text.Split(' ',StringSplitOptions.RemoveEmptyEntries)
            .Select(x=>x.Split('=',2)).Where(x=>x.Length==2).ToDictionary(x=>x[0],x=>x[1]);
        string Field(string key,string label)
        {
            var raw = fields.GetValueOrDefault(key);
            string value = raw switch {
                "unsupported" => Labels.Get("gate_unsupported"),
                "unavailable" or null => "—",
                _ when key is "driver_allow" or "blocker" => Labels.Get(raw=="1" ? "gate_yes":"gate_no"),
                _ when key=="residency_x100" && uint.TryParse(raw,out uint n) => $"{n/100.0:F2}%",
                _ => raw
            };
            return label+"  "+value;
        }
        return string.Join("   ·   ", Field("driver_allow",Labels.Get("gate_driver")),Field("blocker",Labels.Get("gate_held")),
            Field("hw_state",Labels.Get("gate_state")),Field("entries",Labels.Get("gate_count")),Field("residency_x100",Labels.Get("gate_percent")));
    }
}
