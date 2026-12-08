using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using IPPingMonitor.Core;

namespace IPPingMonitor.Desktop;

public sealed class DeviceViewModel : INotifyPropertyChanged
{
    private readonly Action _changed;
    private readonly MonitorState _state = new();

    public DeviceConfig Config { get; }
    public Guid Id => Config.Id;
    public string Name => Config.Name;
    public string Address => Config.Address;
    public bool IsWarning => _state.Status != DeviceStatus.Offline && _state.ConsecutiveFailures > 0;
    public string StatusText => IsWarning ? "Warning" : _state.Status.ToString();
    public Brush StatusBrush => _state.Status switch
    {
        DeviceStatus.Offline => ThemeBrush("OfflineBrush", Brushes.LightCoral),
        _ when IsWarning => ThemeBrush("WarningBrush", Brushes.Goldenrod),
        DeviceStatus.Online => ThemeBrush("OnlineBrush", Brushes.MediumSpringGreen),
        DeviceStatus.Checking => ThemeBrush("WarningBrush", Brushes.Goldenrod),
        _ => ThemeBrush("SecondaryTextBrush", Brushes.SlateGray)
    };
    public long? ResponseMilliseconds => _state.ResponseMilliseconds;
    public DateTimeOffset? LastChecked => _state.LastChecked;
    public DateTimeOffset? LastSuccess => _state.LastSuccessfulResponse;
    public DateTimeOffset? StatusSince => _state.StatusSince;
    public string ResponseText => _state.ResponseMilliseconds is long ms ? $"{ms} ms" : "—";
    public string LastCheckedText => FormatTime(_state.LastChecked);
    public string LastSuccessText => FormatTime(_state.LastSuccessfulResponse);
    public DeviceStatus Status => _state.Status;
    public bool IsOffline => _state.Status == DeviceStatus.Offline;

    public bool IsEnabled
    {
        get => Config.IsEnabled;
        set
        {
            if (Config.IsEnabled == value) return;
            Config.IsEnabled = value;
            _state.Reset(value);
            Refresh();
            OnPropertyChanged();
            _changed();
        }
    }

    public DeviceViewModel(DeviceConfig config, Action changed)
    {
        Config = config;
        _changed = changed;
        _state.Reset(config.IsEnabled);
    }

    public StatusChange Record(PingResult result, int threshold, int recoveryThreshold = 1)
    {
        if (!IsEnabled) return StatusChange.None;
        var change = _state.Record(result.Succeeded, result.ElapsedMilliseconds, result.CheckedAt, threshold, recoveryThreshold);
        Refresh();
        return change;
    }

    public void Update(DeviceConfig edited)
    {
        var endpointChanged = Config.IsEnabled != edited.IsEnabled ||
                              !Config.Address.Equals(edited.Address, StringComparison.OrdinalIgnoreCase);
        Config.Name = edited.Name;
        Config.Address = edited.Address;
        Config.IsEnabled = edited.IsEnabled;
        if (endpointChanged)
        {
            _state.Reset(edited.IsEnabled);
        }
        Refresh();
        OnPropertyChanged(nameof(IsEnabled));
        _changed();
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Address));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(IsOffline));
        OnPropertyChanged(nameof(IsWarning));
        OnPropertyChanged(nameof(ResponseMilliseconds));
        OnPropertyChanged(nameof(LastChecked));
        OnPropertyChanged(nameof(LastSuccess));
        OnPropertyChanged(nameof(ResponseText));
        OnPropertyChanged(nameof(LastCheckedText));
        OnPropertyChanged(nameof(LastSuccessText));
    }

    public void ResetForMonitoring(bool running)
    {
        _state.Reset(running && IsEnabled);
        Refresh();
    }

    private static string FormatTime(DateTimeOffset? value) => value?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "—";
    private static Brush ThemeBrush(string key, Brush fallback)
        => System.Windows.Application.Current?.TryFindResource(key) as Brush ?? fallback;
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? property = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
