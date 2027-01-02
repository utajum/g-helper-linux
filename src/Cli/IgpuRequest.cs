namespace GHelper.Linux.Cli;

internal sealed record IgpuRequest(string Kind,int Min=0,int Max=0)
{
    internal const string Help = """
Z13 iGPU (one command at a time, works without a desktop)
  --gfxoff status|disable|allow              Read or acquire/release the G-Helper GFXOFF blocker
  --fppt W                                   Z13 Fast PPT only, 1-120 W and at least Slow PPT
  --igpu-status                              Hardware CO, driver range and live clocks
  --igpu-clock auto|low|high                 Reset OD to auto or choose a DPM preset
  --igpu-clock manual --min MHz --max MHz    Commit HardMin + SoftMax (may impair throttling and cause reboot)
  --igpu-margin N                            Apply and verify CO steps from -30 to 0, without editing drafts
""";

    internal static IgpuRequest? Parse(IReadOnlyList<string> args) => args switch
    {
        ["--gfxoff","status" or "disable" or "allow"] => new("gfxoff:"+args[1]),
        ["--fppt",var watts] when int.TryParse(watts,out int w) && w is >=1 and <=120 => new("fppt",w),
        ["--igpu-status"] => new("status"),
        ["--igpu-clock","auto" or "low" or "high"] => new(args[1]),
        ["--igpu-clock","manual","--min",var lo,"--max",var hi] => Manual(lo,hi),
        ["--igpu-clock","manual","--max",var hi,"--min",var lo] => Manual(lo,hi),
        ["--igpu-margin",var raw] when int.TryParse(raw,out int n) && n is >= -30 and <= 0 => new("margin",n),
        _ => null
    };

    private static IgpuRequest? Manual(string lo,string hi) =>
        int.TryParse(lo,out int min) && int.TryParse(hi,out int max) && min>0 && min<=max
            ? new("manual",min,max) : null;
}
