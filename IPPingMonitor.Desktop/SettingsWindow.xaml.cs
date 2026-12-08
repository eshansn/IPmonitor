using System.Windows;
using IPPingMonitor.Core;

namespace IPPingMonitor.Desktop;

public partial class SettingsWindow : Window
{
    private readonly MonitorSettings _settings;
    private readonly AudioService _audio;
    public MonitorSettings? Result { get; private set; }

    public SettingsWindow(MonitorSettings settings, AudioService audio)
    {
        InitializeComponent();
        WindowFrameTheme.Apply(this);
        _settings = settings;
        _audio = audio;
        IntervalInput.Text = settings.IntervalSeconds.ToString();
        TimeoutInput.Text = settings.TimeoutMilliseconds.ToString();
        ThresholdInput.Text = settings.FailureThreshold.ToString();
        RecoveryThresholdInput.Text = settings.RecoveryThreshold.ToString();
        RetentionInput.ItemsSource = new[] { 30, 90, 180, 365 };
        RetentionInput.SelectedItem = settings.HistoryRetentionDays;
        SoundEnabledInput.IsChecked = settings.SoundEnabled;
        OfflinePathInput.Text = settings.OfflineSoundPath;
        RecoveryEnabledInput.IsChecked = settings.RecoverySoundEnabled;
        RecoveryPathInput.Text = settings.RecoverySoundPath;
        RepeatInput.Text = settings.AlertRepeatSeconds.ToString();
        VolumeInput.Value = settings.VolumePercent;
    }

    private void BrowseOffline_Click(object sender, RoutedEventArgs e) => BrowseInto(OfflinePathInput);
    private void BrowseRecovery_Click(object sender, RoutedEventArgs e) => BrowseInto(RecoveryPathInput);

    private void BrowseInto(System.Windows.Controls.TextBox target)
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Audio files (*.wav;*.mp3)|*.wav;*.mp3|WAV files (*.wav)|*.wav|MP3 files (*.mp3)|*.mp3",
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) == true) target.Text = picker.FileName;
    }

    private async void PreviewOffline_Click(object sender, RoutedEventArgs e) => await PreviewAsync(OfflinePathInput.Text, false);
    private async void PreviewRecovery_Click(object sender, RoutedEventArgs e) => await PreviewAsync(RecoveryPathInput.Text, true);

    private async Task PreviewAsync(string path, bool recovery)
    {
        try
        {
            await _audio.PreviewAsync(path.Trim(), recovery, (int)VolumeInput.Value);
            var warning = _audio.GetOutputWarning();
            if (warning is not null)
                AppDialog.Show(this, "Audio output", $"Playback completed, but you may not have heard it. {warning}", DialogTone.Warning);
        }
        catch (AudioProblem ex)
        {
            AppDialog.Show(this, "Audio preview failed", $"{ex.Message}\nSee {_audio.LogPath} for details.", DialogTone.Error);
        }
        catch (OperationCanceledException) { }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!TryNumber(IntervalInput.Text, 1, 3600, out var interval)
            || !TryNumber(TimeoutInput.Text, 100, 60000, out var timeout)
            || !TryNumber(ThresholdInput.Text, 1, 20, out var threshold)
            || !TryNumber(RecoveryThresholdInput.Text, 1, 20, out var recoveryThreshold)
            || !TryNumber(RepeatInput.Text, 0, 86400, out var repeat))
        {
            AppDialog.Show(this, "Invalid settings",
                "Use: interval 1–3600 s, timeout 100–60000 ms, failures and successes 1–20, repeat 0–86400 s.", DialogTone.Warning);
            return;
        }

        SaveButton.IsEnabled = false;
        try
        {
            var offlinePath = NormalizePath(OfflinePathInput.Text);
            var recoveryPath = NormalizePath(RecoveryPathInput.Text);
            await Task.Run(() =>
            {
                _audio.ValidateFile(offlinePath);
                _audio.ValidateFile(recoveryPath);
            });
            _settings.IntervalSeconds = interval;
            _settings.TimeoutMilliseconds = timeout;
            _settings.FailureThreshold = threshold;
            _settings.RecoveryThreshold = recoveryThreshold;
            _settings.HistoryRetentionDays = RetentionInput.SelectedItem is int retention ? retention : 90;
            _settings.SoundEnabled = SoundEnabledInput.IsChecked == true;
            _settings.OfflineSoundPath = offlinePath;
            _settings.RecoverySoundEnabled = RecoveryEnabledInput.IsChecked == true;
            _settings.RecoverySoundPath = recoveryPath;
            _settings.AlertRepeatSeconds = repeat;
            _settings.VolumePercent = (int)VolumeInput.Value;
            Result = _settings;
            DialogResult = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _audio.LogFailure("Validate settings", "", ex);
            AppDialog.Show(this, "Invalid audio file", $"{ex.Message}\nSee {_audio.LogPath} for details.", DialogTone.Error);
        }
        finally { SaveButton.IsEnabled = true; }
    }

    private static string NormalizePath(string path)
        => string.IsNullOrWhiteSpace(path) ? "" : Path.GetFullPath(path.Trim());

    private static bool TryNumber(string text, int min, int max, out int value)
        => int.TryParse(text, out value) && value >= min && value <= max;
}
