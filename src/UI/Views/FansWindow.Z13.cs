using Avalonia.Controls;
using Avalonia.Media;
using GHelper.Linux.I18n;
using Smu = GHelper.Linux.Platform.Linux.RyzenSmu;

namespace GHelper.Linux.UI.Views;

public partial class FansWindow
{
    private static readonly IBrush WarningInk = Brush.Parse("#FFC276");
    private static readonly IBrush AcceptedInk = Brush.Parse("#82DCB6");
    private static readonly IBrush NormalInk = Brush.Parse("#E0E4E9");
    private Smu.PowerReport? _shownReport;
    private bool _rendered;

    private void RefreshZ13Report()
    {
        var power = Gpu.AMD.LinuxAmdGpuMetrics.GetIgpuPowerWatts();
        z13Watts.Text = power is >= 0 ? $"{power.Value:F1} W" : "—";

        var r = App.Mode?.LastPowerReport;
        if (_rendered && ReferenceEquals(r, _shownReport))
            return;
        _rendered = true;
        _shownReport = r;
        z13Time.Text = Labels.Get("z13_check") +
            (r?.Latest != null ? $" · {r.SampleMs / 1000.0:0.#} s" : "");
        var problems = new List<string>();
        void Column(string name, TextBlock request, TextBlock response, TextBlock first,
            TextBlock later, TextBlock hits, float? target, uint? code, float? early, float? last, int count)
        {
            static string Format(float? x) => x?.ToString("0.##") ?? "—";
            request.Text = Format(target);
            response.Text = r == null ? "—" : code switch
            {
                null => Labels.Get("z13_unsent"),
                0 => Labels.Get("z13_unknown"),
                _ => $"0x{code:X2}"
            };
            response.Foreground = code == 1 ? AcceptedInk : r == null ? NormalInk : WarningInk;
            void Show(TextBlock cell, float? value)
            {
                cell.Text = Format(value);
                cell.Foreground = value.HasValue && target.HasValue &&
                    Math.Abs(value.Value - target.Value) >= .1f ? WarningInk : NormalInk;
            }
            Show(first, early);
            Show(later, last);
            hits.Text = r is { Samples: > 0 } ? $"{count}/{r.Samples}" : "—";
            bool missed = r != null && count < r.Samples;
            hits.Foreground = missed ? WarningInk : NormalInk;
            if (missed)
                problems.Add(name + (Math.Abs(last.GetValueOrDefault() - target.GetValueOrDefault()) >= .1f
                    ? $" {Format(target)} → {Format(last)} W" : ""));
        }
        Column("SPL", z13Cell11, z13Cell21, z13Cell31, z13Cell41, z13Cell51,
            r?.Request.Spl, r?.SplStatus, r?.First?.Spl, r?.Latest?.Spl, r?.SplHits ?? 0);
        Column("SPPT", z13Cell12, z13Cell22, z13Cell32, z13Cell42, z13Cell52,
            r?.Request.Sppt, r?.SlowStatus, r?.First?.Sppt, r?.Latest?.Sppt, r?.SpptHits ?? 0);
        Column("FPPT", z13Cell13, z13Cell23, z13Cell33, z13Cell43, z13Cell53,
            r?.Request.Fppt, r?.FastStatus, r?.First?.Fppt, r?.Latest?.Fppt, r?.FpptHits ?? 0);
        bool warning = r?.Error != null || problems.Count > 0;
        z13Banner.Background = Brush.Parse(warning ? "#392F23" : "#273138");
        z13Outcome.Foreground = warning ? WarningInk : NormalInk;
        z13Outcome.Text = r?.Error ?? (r == null ? Labels.Get("z13_none") :
            problems.Count > 0 ? Labels.Get("z13_mismatch") + " · " + string.Join(", ", problems) :
            r.Samples == 5 ? Labels.Get("z13_held") : $"{Labels.Get("z13_observing")} {r.Samples}/5");
    }
}
