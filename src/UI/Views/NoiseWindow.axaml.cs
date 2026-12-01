using Avalonia.Controls;
using GHelper.Linux.Helpers;

namespace GHelper.Linux.UI.Views;

public partial class NoiseWindow : Window
{
    // No Reset button here: the noise-suppression stage has only the
    // on/off bit, and that bit lives on the main window's chain tile.
    // A "Reset" inside this mini-window had nothing meaningful to do.
    public NoiseWindow()
    {
        InitializeComponent();
        comboModel.ItemsSource = AudioState.NoiseModelNames;
        comboModel.SelectedIndex = AudioState.Instance.NoiseModel;
        AudioHelper.Instance.FrameReceived += OnFrame;
        Closed += (_, _) => AudioHelper.Instance.FrameReceived -= OnFrame;
    }

    private void ComboModel_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (comboModel.SelectedIndex >= 0 && comboModel.SelectedIndex != AudioState.Instance.NoiseModel)
            AudioHelper.Instance.SetNoiseModel(comboModel.SelectedIndex);
    }

    private void OnFrame(AudioFrame f)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            meterVad.Value = f.VadProb * 100.0;
            // Real noise reduction (positive scale, 0 when bypassed).
            meterRed.Value = Math.Clamp(f.NoiseReductionDb, 0, 40);
            labelVad.Text = $"{f.VadProb * 100:F0}%";
            labelRed.Text = $"{f.NoiseReductionDb:F1} dB";
        });
    }
}
