using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using GHelper.Linux.Helpers;

namespace GHelper.Linux.UI;

/// <summary>
/// Gold coin donate button: coin sound, shake, click count and a mute badge.
/// Each click adds a coin; two seconds after the last click the donation page opens.
/// </summary>
internal sealed class CoinButton
{
    internal const string DonateUrl = "https://buymeacoffee.com/utajum";

    private static readonly IBrush GoldBrush = new SolidColorBrush(Color.Parse("#FFD700"));
    private static readonly IBrush DarkBrush = new SolidColorBrush(Color.Parse("#8B6914"));

    // Shake pattern: decaying oscillation over ~10 frames (300ms)
    private static readonly double[] ShakeOffsets = { 3, -3, 2.5, -2.5, 2, -2, 1.5, -1.5, 1, 0 };

    private readonly TextBlock _count;
    private readonly TextBlock _mute;
    private readonly TranslateTransform _transform = new();
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _shake = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private int _clicks;
    private int _frame;

    internal CoinButton(Button button, TextBlock count, Border muteBorder, TextBlock mute)
    {
        CoinSound.EnsureReady();
        _count = count;
        _mute = mute;
        UpdateMuteVisual();

        button.RenderTransform = _transform;
        button.Click += (_, _) => OnClick();
        button.PointerEntered += (_, _) =>
        {
            if (!Muted)
                CoinSound.Play();
            StartShake();
        };
        button.PointerExited += (_, _) => StopShake();

        // The badge sits inside the button, so its press must not count as a coin.
        muteBorder.PointerPressed += OnMutePressed;
        mute.PointerPressed += OnMutePressed;

        _debounce.Tick += (_, _) => OpenPage();
        _shake.Tick += (_, _) =>
        {
            if (_frame >= ShakeOffsets.Length)
                StopShake();
            else
                _transform.X = ShakeOffsets[_frame++];
        };
    }

    private static bool Muted => AppConfig.Get("donate_muted", 1) == 1;

    private void OnClick()
    {
        _clicks++;
        _count.Text = $"\u00D7{_clicks}";
        if (!Muted)
            CoinSound.Play();
        StartShake();

        // Restart 2-second debounce
        _debounce.Stop();
        _debounce.Start();
    }

    private void OnMutePressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true; // Don't trigger parent button click
        AppConfig.Set("donate_muted", Muted ? 0 : 1);
        UpdateMuteVisual();
    }

    private void UpdateMuteVisual()
    {
        bool muted = Muted;
        _mute.Text = muted ? "M" : "\u266A";
        _mute.Foreground = muted ? DarkBrush : GoldBrush;
    }

    private void OpenPage()
    {
        _debounce.Stop();
        try
        {
            string url = $"{DonateUrl}?coins={_clicks}";
            Process.Start(new ProcessStartInfo("xdg-open", url) { UseShellExecute = false });
            Logger.WriteLine($"Donate: opened {url}");
        }
        catch (Exception ex)
        {
            Logger.WriteLine($"Donate: failed to open URL: {ex.Message}");
        }
        _clicks = 0;
        _count.Text = "";
    }

    private void StartShake()
    {
        _frame = 0;
        _shake.Start();
    }

    private void StopShake()
    {
        _shake.Stop();
        _transform.X = 0;
    }
}
