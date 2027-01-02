using Avalonia.Controls;
using Avalonia.Interactivity;
using GHelper.Linux.I18n;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.UI.Views;

public partial class FansWindow
{
    private Z13Clocks? _gfx;
    private bool _gfxBusy;

    private void InitGfx()
    {
        if (!RyzenPower.ManualZ13) return;
        try
        {
            _gfx = Z13Clocks.Find();
            if (_gfx == null) return;
            gfxPanel.IsVisible = true;
            var s = _gfx.ReadState();
            gfxMin.Maximum = gfxMax.Maximum = s.Ceiling;
            gfxMin.Minimum = gfxMax.Minimum = s.Floor;
            gfxMin.Value = s.Floor;
            gfxMax.Value = s.Ceiling;
            gfxBounds.Text = $"{s.Floor}–{s.Ceiling} MHz";
            gfxMin.ValueChanged += (_,_) => gfxConfirm.IsChecked = false;
            gfxMax.ValueChanged += (_,_) => gfxConfirm.IsChecked = false;
            RefreshGfx();
        }
        catch (Exception ex)
        {
            _gfx = null;
            gfxPanel.IsEnabled = false;
            gfxResult.Text = ex.Message;
        }
    }

    private void GfxOff_Expanded(object? sender, RoutedEventArgs e) => RequestGate("status");

    private void Gate_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string action }) RequestGate(action);
    }

    private async void RequestGate(string action)
    {
        if (!gateControls.IsEnabled) return;
        gateControls.IsEnabled = false;
        gateReport.Text = "…";
        try
        {
            var (code, text) = await Task.Run(() => GfxOff.Request(action));
            gateReport.Text = $"{DateTime.Now:HH:mm:ss}  {action}  (rc={code})\n" + GfxOff.Format(text);
        }
        catch (Exception ex) { gateReport.Text = ex.Message; }
        finally { gateControls.IsEnabled = true; }
    }

    private void RefreshGfx()
    {
        if (_gfx == null || _gfxBusy || !gfxPanel.IsEffectivelyVisible) return;
        try
        {
            var s = _gfx.ReadState();
            gfxDriver.Text = $"{Labels.Get("gfx_driver")}   {s.Mode} · {s.Min}–{s.Max} MHz";
        }
        catch (Exception ex) { gfxDriver.Text = "OD — " + ex.Message; }
        try
        {
            var m = _gfx.ReadMetrics();
            static string MHz(int? v) => v is >0 and <65535 ? $"{v} MHz" : "—";
            gfxLive.Text = $"{Labels.Get("gfx_limit")}  {MHz(m?.Limit)}    {Labels.Get("gfx_avg")}  {MHz(m?.Average)}";
        }
        catch (Exception) { gfxLive.Text = "GPU Metrics —"; }
    }

    private async void GfxApply_Click(object? sender, RoutedEventArgs e)
    {
        var gpu = _gfx;
        if (gpu == null || _gfxBusy || sender is not Button { Tag: string mode }) return;
        bool confirmed = gfxConfirm.IsChecked == true;
        int min = (int)(gfxMin.Value ?? 0), max = (int)(gfxMax.Value ?? 0);
        if (mode=="manual" && (!confirmed || gfxMin.Value!=min || gfxMax.Value!=max)) return;
        var request = mode=="manual" ? $"HardMin {min} · SoftMax {max} MHz" : mode;
        _gfxBusy = true;
        gfxPanel.IsEnabled = false;
        gfxConfirm.IsChecked = false;
        gfxResult.Text = request + " …";
        try
        {
            await Task.Run(() =>
            {
                if (!Cli.ControlHost.Client) gpu.Apply(mode,min,max,confirmed);
                else if (mode=="manual") Cli.ControlHost.Require("--igpu-clock",mode,"--min",min.ToString(),"--max",max.ToString());
                else Cli.ControlHost.Require("--igpu-clock",mode);
            });
            gfxResult.Text = $"{DateTime.Now:HH:mm:ss}  {request} · {Labels.Get("gfx_ok")}";
        }
        catch (Exception ex)
        {
            gfxResult.Text = $"{request} · {Labels.Get("failed")} · {ex.Message}";
            Helpers.Logger.WriteLine("Z13 GFX clock request failed",ex);
        }
        finally
        {
            _gfxBusy = false;
            gfxPanel.IsEnabled = true;
            RefreshGfx();
        }
    }
}
