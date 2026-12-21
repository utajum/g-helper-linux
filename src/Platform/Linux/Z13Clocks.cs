using System.Buffers.Binary;
using System.Globalization;

namespace GHelper.Linux.Platform.Linux;

// Linux 7.4 Strix Halo. DPM presets select soft limits. OD commits a pair.
internal sealed class Z13Clocks(string device, Action<string,string>? writer = null)
{
    private const string Level = "power_dpm_force_performance_level";
    private const string Od = "pp_od_clk_voltage";
    private static readonly object Gate = new();
    internal record State(string Mode, int Min, int Max, int Floor, int Ceiling);
    internal record Metrics(int Average, int Limit);
    private string Read(string name) => File.ReadAllText(Path.Combine(device,name)).Trim();
    private void Write(string name, string value)
    {
        if (writer != null) writer(name,value);
        else File.WriteAllText(Path.Combine(device,name),value + "\n");
    }

    internal static Z13Clocks? Find()
    {
        foreach (var card in Directory.GetDirectories("/sys/class/drm","card*"))
        {
            if (!int.TryParse(Path.GetFileName(card).AsSpan(4), out _)) continue;
            var gpu = new Z13Clocks(Path.Combine(card,"device"));
            try
            {
                if (gpu.Read("vendor") == "0x1002" && gpu.Read("device") == "0x1586")
                    return gpu;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }

    internal State ReadState()
    {
        var rows = Read(Od).Split('\n',StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        int Number(string field) => int.Parse(field.Replace("MHz","",StringComparison.OrdinalIgnoreCase),CultureInfo.InvariantCulture);
        if (rows.Length < 5 || rows[0] != "OD_SCLK:" || !rows[1].StartsWith("0:") ||
            !rows[2].StartsWith("1:") || rows[3] != "OD_RANGE:" || !rows[4].StartsWith("SCLK:"))
            throw new InvalidDataException("OD_SCLK / OD_RANGE");
        var range = rows[4][5..].Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if (range.Length != 2) throw new InvalidDataException("OD_RANGE");
        var s = new State(Read(Level),Number(rows[1][2..]),Number(rows[2][2..]),Number(range[0]),Number(range[1]));
        if (s.Floor <= 0 || s.Ceiling <= s.Floor) throw new InvalidDataException("SCLK");
        return s;
    }

    internal Metrics? ReadMetrics()
    {
        Span<byte> data = stackalloc byte[264];
        using var file = File.OpenRead(Path.Combine(device,"gpu_metrics"));
        if (file.ReadAtLeast(data,264,false) != 264 || data[2]!=3 || data[3]!=0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(data)!=264) return null;
        return new(BinaryPrimitives.ReadUInt16LittleEndian(data[174..]),
                   BinaryPrimitives.ReadUInt16LittleEndian(data[224..]));
    }

    private void ResetOd()
    {
        Write(Level,"manual");
        Write(Od,"r");
        Write(Od,"c");
        Write(Level,"auto");
    }

    internal State Apply(string mode, int min=0, int max=0, bool confirmed=false)
    {
        lock (Gate)
        {
            if (mode is not ("manual" or "auto" or "high" or "low"))
                throw new ArgumentException(nameof(mode));
            var before = ReadState();
            if (mode=="manual" && (!confirmed || min<before.Floor || max>before.Ceiling || min>max))
                throw new ArgumentException($"HardMin ≤ SoftMax · {before.Floor}–{before.Ceiling} MHz");
            try
            {
                if (mode=="manual")
                {
                    Write(Level,"manual");
                    Write(Od,FormattableString.Invariant($"s 0 {min}"));
                    Write(Od,FormattableString.Invariant($"s 1 {max}"));
                    Write(Od,"c");
                }
                else
                {
                    // Release a previous HardMin before using a soft preset.
                    if (before.Mode=="manual" || mode=="auto") ResetOd();
                    if (mode!="auto") Write(Level,mode);
                }
                var s = ReadState();
                var expected = mode switch {
                    "high" => (s.Ceiling,s.Ceiling), "low" => (s.Floor,s.Floor),
                    "manual" => (min,max), _ => (s.Floor,s.Ceiling)
                };
                if (s.Mode!=mode || (s.Min,s.Max)!=expected)
                    throw new IOException($"OD_SCLK {s.Mode} {s.Min}–{s.Max} MHz ≠ {expected}");
                return s;
            }
            catch (Exception failure)
            {
                try { ResetOd(); }
                catch (Exception reset) { throw new IOException($"{failure.Message} · OD reset: {reset.Message}",failure); }
                throw;
            }
        }
    }
}
