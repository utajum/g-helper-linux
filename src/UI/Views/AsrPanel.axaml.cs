using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GHelper.Linux.Helpers;
using GHelper.Linux.I18n;
using GHelper.Linux.Input;
using GHelper.Linux.Speech;

namespace GHelper.Linux.UI.Views;

/// <summary>
/// Speech to text settings: On switch, model download, hotkeys and a test area.
/// Every copy shows the same state, so the window and the Extra window mirror each other.
/// </summary>
public partial class AsrPanel : UserControl
{
    private bool _suppress;
    private bool _keysBuilt;
    private string _committed = "";

    public AsrPanel()
    {
        InitializeComponent();
        buttonAsrTest.AddHandler(PointerPressedEvent, (_, _) => Dictation.BeginTest(),
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        buttonAsrTest.AddHandler(PointerReleasedEvent, (_, _) => Dictation.EndTest(),
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        buttonAsrTest.AddHandler(PointerCaptureLostEvent, (_, _) => Dictation.EndTest(),
            RoutingStrategies.Bubble, handledEventsToo: true);

        AttachedToVisualTree += (_, _) =>
        {
            Dictation.Changed += Refresh;
            Dictation.TextReceived += OnText;
            AsrModel.Changed += OnModelChanged;
            Labels.LanguageChanged += OnLanguageChanged;
            Refresh();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            Dictation.Changed -= Refresh;
            Dictation.TextReceived -= OnText;
            AsrModel.Changed -= OnModelChanged;
            Labels.LanguageChanged -= OnLanguageChanged;
            Dictation.EndTest();
        };
    }

    private void OnModelChanged() => Dispatcher.UIThread.Post(Refresh);

    private void OnLanguageChanged() => Dispatcher.UIThread.Post(() =>
    {
        _keysBuilt = false;
        Refresh();
    });

    private void Refresh()
    {
        _suppress = true;
        bool installed = AsrModel.Installed;
        bool on = Dictation.On;
        double? progress = AsrModel.Progress;

        labelAsrToggle.Text = Labels.Get(on ? "on" : "off");
        buttonAsrToggle.Classes.Set("audio-on", on);
        buttonAsrToggle.IsEnabled = installed && progress == null;

        labelAsrModel.Text = Labels.Format("asr_model_name", AsrModel.SizeMb);
        labelAsrStatus.Text = !AsrModel.Supported ? Labels.Get("asr_unsupported")
            : progress is { } p ? Labels.Format("asr_downloading", (int)(p * 100))
            : AsrModel.Error is { } err ? Labels.Format("asr_download_failed", err)
            : !installed ? Labels.Get("asr_not_downloaded")
            : Dictation.Error is { } werr ? Labels.Format("asr_error", werr)
            : Dictation.Listening ? Labels.Get("asr_listening")
            : Labels.Get("asr_ready");

        buttonAsrDownload.IsVisible = AsrModel.Supported && !installed && progress == null;
        buttonAsrDelete.IsVisible = installed && progress == null;
        progressAsr.IsVisible = progress != null;
        progressAsr.Value = (progress ?? 0) * 100;

        FillKeys();
        labelAsrShortcut.Text = ShortcutPortal.Trigger
            ?? Labels.Get(ShortcutPortal.Failed ? "asr_shortcut_unavailable" : "asr_shortcut_none");
        buttonAsrShortcut.IsEnabled = on && ShortcutPortal.CanConfigure;

        buttonAsrTest.IsEnabled = on;
        buttonAsrTest.Classes.Set("audio-on", Dictation.Listening);
        _suppress = false;
    }

    // The key list: None, then the configurable keys of this device. Built once and for a
    // new language, so a refresh (each percent of a download) does not close the open list.
    private void FillKeys()
    {
        var keys = InputDispatcher.BindableKeys();
        if (!_keysBuilt)
        {
            comboAsrKey.Items.Clear();
            comboAsrKey.Items.Add(new ComboBoxItem { Content = Labels.Get("action_none"), Tag = "" });
            foreach (var key in keys)
                comboAsrKey.Items.Add(new ComboBoxItem { Content = InputDispatcher.GetKeyDisplayName(key), Tag = key });
            _keysBuilt = true;
        }
        comboAsrKey.SelectedIndex = Array.IndexOf(keys, InputDispatcher.DictateKey) + 1;
    }

    private void ComboAsrKey_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppress || comboAsrKey.SelectedItem is not ComboBoxItem { Tag: string chosen })
            return;
        InputDispatcher.DictateKey = chosen.Length > 0 ? chosen : null;
        Logger.WriteLine($"Dictation key: '{chosen}'");
        Dictation.NotifyChanged();
    }

    private void ButtonAsrToggle_Click(object? sender, RoutedEventArgs e) =>
        Dictation.SetOn(!Dictation.On);

    // The download turns the feature on when it ends, as the user asked for it.
    private void ButtonAsrDownload_Click(object? sender, RoutedEventArgs e)
    {
        Dictation.SetOn(true);
        AsrModel.StartDownload();
    }

    private void ButtonAsrDelete_Click(object? sender, RoutedEventArgs e)
    {
        Dictation.SetOn(false);
        AsrModel.Delete();
    }

    private void ButtonAsrShortcut_Click(object? sender, RoutedEventArgs e) => ShortcutPortal.Configure();

    private void ButtonAsrClear_Click(object? sender, RoutedEventArgs e)
    {
        _committed = "";
        textAsrPreview.Text = "";
    }

    // A finished phrase is kept; an open one shows after it until it finishes.
    private void OnText(string text, bool final)
    {
        if (final)
            _committed += text + " ";
        textAsrPreview.Text = final ? _committed : _committed + text;
        textAsrPreview.CaretIndex = textAsrPreview.Text?.Length ?? 0;
    }
}
