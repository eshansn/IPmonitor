using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Data;
using System.Windows.Threading;
using IPPingMonitor.Core;

namespace IPPingMonitor.Desktop;

public interface IMonitorDialogs
{
    DeviceConfig? EditDevice(DeviceConfig? existing);
    string? ChooseImportFile();
    void ShowImportResult(IpImportResult result);
    MonitorSettings? EditSettings(MonitorSettings current);
    bool ConfirmRemoval(string name);
    void ShowError(string message);
}

public sealed class MainViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly ConfigStore _store;
    private readonly AppConfig _config;
    private readonly IMonitorDialogs _dialogs;
    private readonly PingMonitor _monitor;
    private readonly AudioService _audio;
    private readonly HistoryStore _history;
    private readonly Dictionary<Guid, (bool Enabled, string Address, DeviceStatus Status)> _knownDevices = [];
    private readonly RelayCommand _editCommand;
    private readonly RelayCommand _removeCommand;
    private readonly RelayCommand _analyticsCommand;
    private readonly RelayCommand _startCommand;
    private readonly RelayCommand _stopCommand;
    private readonly DispatcherTimer _summaryTimer;
    private DeviceViewModel? _selectedDevice;
    private bool _running;
    private bool _stopping;
    private Task? _stopTask;
    private bool _dashboardDirty;
    private string _searchText = "";
    private string _statusFilter = "All statuses";

    public ObservableCollection<DeviceViewModel> Devices { get; } = [];
    public ICollectionView DeviceView { get; }
    public string[] StatusFilters { get; } = ["All statuses", "Online", "Offline", "Warning", "Checking", "Paused"];
    public string SearchText
    {
        get => _searchText;
        set { if (_searchText == value) return; _searchText = value; OnPropertyChanged(); RefreshVisibleDevices(); }
    }
    public string StatusFilter
    {
        get => _statusFilter;
        set { if (_statusFilter == value) return; _statusFilter = value; OnPropertyChanged(); RefreshVisibleDevices(); }
    }
    public bool HasNoVisibleDevices => DeviceView.IsEmpty;
    public int TotalCount => Devices.Count;
    public int OnlineCount => Devices.Count(d => d.Status == DeviceStatus.Online);
    public int OfflineCount => Devices.Count(d => d.Status == DeviceStatus.Offline);
    public string AverageResponseText
    {
        get
        {
            var values = Devices.Where(d => d.Status == DeviceStatus.Online && d.ResponseMilliseconds.HasValue)
                .Select(d => d.ResponseMilliseconds!.Value).ToArray();
            return values.Length == 0 ? "—" : $"{values.Average():0} ms";
        }
    }
    public string AvailabilityText
    {
        get
        {
            var checkedCount = OnlineCount + OfflineCount;
            return checkedCount == 0 ? "—" : $"{100.0 * OnlineCount / checkedCount:0.#}%";
        }
    }
    public string LastCheckedText
    {
        get
        {
            var last = Devices.Where(d => d.LastChecked.HasValue).Select(d => d.LastChecked!.Value)
                .DefaultIfEmpty().Max();
            return last == default ? "No checks yet" : last.ToLocalTime().ToString("dd MMM yyyy, HH:mm:ss");
        }
    }
    public string MonitoringText => _running ? "Monitoring active" : "Monitoring stopped";
    public bool IsRunning => _running;
    public string MuteText => _config.IsMuted ? "Unmute" : "Mute";
    public bool IsMuted => _config.IsMuted;

    public DeviceViewModel? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            _selectedDevice = value;
            OnPropertyChanged();
            _editCommand.Refresh();
            _removeCommand.Refresh();
            _analyticsCommand.Refresh();
        }
    }

    public ICommand AddCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand EditCommand => _editCommand;
    public ICommand RemoveCommand => _removeCommand;
    public ICommand AnalyticsCommand => _analyticsCommand;
    public HistoryStore History => _history;
    public event Action<DeviceViewModel>? AnalyticsRequested;
    public event Action<Guid>? DeviceUpdated;
    public ICommand StartCommand => _startCommand;
    public ICommand StopCommand => _stopCommand;
    public ICommand SettingsCommand { get; }
    public ICommand MuteCommand { get; }

    public MainViewModel(ConfigStore store, AppConfig config, IMonitorDialogs dialogs, AudioService audio)
    {
        _store = store;
        _config = config;
        _dialogs = dialogs;
        _audio = audio;
        _audio.PlaybackFailed += OnAudioFailure;
        foreach (var device in _config.Devices)
        {
            var view = new DeviceViewModel(device, DeviceChanged);
            Devices.Add(view);
            _knownDevices[view.Id] = (view.IsEnabled, view.Address, view.Status);
        }
        _history = new HistoryStore(store.DataDirectory, config.Settings.HistoryRetentionDays);
        _history.WriteFailed += OnHistoryFailure;
        DeviceView = CollectionViewSource.GetDefaultView(Devices);
        DeviceView.Filter = item => item is DeviceViewModel device &&
            (string.IsNullOrWhiteSpace(SearchText) ||
             device.Name.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase) ||
             device.Address.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase)) &&
            (StatusFilter == "All statuses" ||
             (StatusFilter == "Warning" ? device.IsWarning : device.StatusText == StatusFilter));
        _monitor = new PingMonitor(() => _config.Devices.ToArray(), () => _config.Settings);
        _monitor.PingCompleted += OnPingCompleted;
        AddCommand = new RelayCommand(AddDevice);
        ImportCommand = new RelayCommand(ImportDevices);
        _editCommand = new RelayCommand(EditDevice, () => SelectedDevice is not null);
        _removeCommand = new RelayCommand(RemoveDevice, () => SelectedDevice is not null);
        _analyticsCommand = new RelayCommand(() => { if (SelectedDevice is not null) AnalyticsRequested?.Invoke(SelectedDevice); }, () => SelectedDevice is not null);
        _startCommand = new RelayCommand(StartMonitoring, () => !_running && !_stopping);
        _stopCommand = new RelayCommand(() => _ = StopMonitoringAsync(), () => _running);
        SettingsCommand = new RelayCommand(EditSettings);
        MuteCommand = new RelayCommand(ToggleMute);
        _summaryTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _summaryTimer.Tick += (_, _) =>
        {
            if (!_dashboardDirty) return;
            _dashboardDirty = false;
            RefreshDashboard();
        };
        _summaryTimer.Start();
    }

    public void StartMonitoring()
    {
        if (_running || _stopping) return;
        _running = true;
        foreach (var device in Devices.Where(d => d.IsEnabled))
        {
            var resumed = _knownDevices[device.Id].Status == DeviceStatus.Paused;
            device.ResetForMonitoring(true);
            _knownDevices[device.Id] = (true, device.Address, device.Status);
            _history.BeginMonitoring(device.Config, resumed, DateTimeOffset.UtcNow);
        }
        _monitor.Start();
        RefreshRunning();
    }

    public Task StopMonitoringAsync()
    {
        if (_stopTask is { IsCompleted: false }) return _stopTask;
        if (!_running) return Task.CompletedTask;
        _stopTask = StopCoreAsync();
        return _stopTask;
    }

    private async Task StopCoreAsync()
    {
        _stopping = true;
        _running = false;
        RefreshRunning();
        try
        {
            _audio.StopAllIncidents();
            await _monitor.StopAsync();
            foreach (var device in Devices.Where(d => d.IsEnabled))
            {
                _history.PauseMonitoring(device.Config, device.Status, DateTimeOffset.UtcNow);
                device.ResetForMonitoring(false);
                _knownDevices[device.Id] = (true, device.Address, DeviceStatus.Paused);
            }
        }
        finally { _stopping = false; RefreshRunning(); }
    }

    private void RefreshRunning()
    {
        OnPropertyChanged(nameof(MonitoringText));
        OnPropertyChanged(nameof(IsRunning));
        _startCommand.Refresh();
        _stopCommand.Refresh();
    }

    private void OnPingCompleted(PingResult result)
    {
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            _ = dispatcher.BeginInvoke(new Action(() => OnPingCompleted(result)), DispatcherPriority.Background);
            return;
        }
        if (!_running) return;
        var device = Devices.FirstOrDefault(d => d.Id == result.DeviceId);
        if (device is null || !device.IsEnabled || !device.Address.Equals(result.Address, StringComparison.OrdinalIgnoreCase)) return;
        var previous = device.Status;
        var transition = device.Record(result, _config.Settings.FailureThreshold, _config.Settings.RecoveryThreshold);
        _history.RecordPing(result, previous, device.Status);
        _knownDevices[device.Id] = (true, device.Address, device.Status);
        DeviceUpdated?.Invoke(device.Id);
        _dashboardDirty = true;

        if (transition == StatusChange.Recovered)
        {
            _audio.StopIncident(device.Id);
            _ = _audio.PlayRecoveryAsync();
        }
        else if (transition == StatusChange.BecameOffline)
        {
            _audio.StartIncident(device.Id);
        }
    }

    private void AddDevice()
    {
        var device = _dialogs.EditDevice(null);
        if (device is null || !ValidateDevice(device, null)) return;
        _config.Devices.Add(device);
        var view = new DeviceViewModel(device, DeviceChanged);
        Devices.Add(view);
        _knownDevices[device.Id] = (view.IsEnabled, view.Address, view.Status);
        if (_running && view.IsEnabled) _history.BeginMonitoring(device, false, DateTimeOffset.UtcNow);
        Save();
        RefreshDashboard();
    }

    private void ImportDevices()
    {
        var path = _dialogs.ChooseImportFile();
        if (path is null) return;
        try
        {
            var result = IpFileImporter.Import(path, _config.Devices.Select(d => d.Address));
            foreach (var device in result.Devices)
            {
                _config.Devices.Add(device);
                var view = new DeviceViewModel(device, DeviceChanged);
                Devices.Add(view);
                _knownDevices[device.Id] = (view.IsEnabled, view.Address, view.Status);
                if (_running && view.IsEnabled) _history.BeginMonitoring(device, false, DateTimeOffset.UtcNow);
            }
            if (result.Devices.Count > 0)
            {
                Save();
                RefreshDashboard();
            }
            _dialogs.ShowImportResult(result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or System.Xml.XmlException)
        {
            _dialogs.ShowError($"Could not import IPs: {ex.Message}");
        }
    }

    private void EditDevice()
    {
        if (SelectedDevice is null) return;
        var edited = _dialogs.EditDevice(SelectedDevice.Config);
        if (edited is null || !ValidateDevice(edited, SelectedDevice.Id)) return;
        _audio.StopIncident(SelectedDevice.Id);
        SelectedDevice.Update(edited);
    }

    private bool ValidateDevice(DeviceConfig device, Guid? currentId)
    {
        if (string.IsNullOrWhiteSpace(device.Name) || !IPAddress.TryParse(device.Address, out _))
        {
            _dialogs.ShowError("Enter a device name and a valid IPv4 or IPv6 address.");
            return false;
        }
        if (_config.Devices.Any(d => d.Id != currentId && d.Address.Equals(device.Address, StringComparison.OrdinalIgnoreCase)))
        {
            _dialogs.ShowError("This IP address is already in the list.");
            return false;
        }
        return true;
    }

    private void RemoveDevice()
    {
        if (SelectedDevice is null || !_dialogs.ConfirmRemoval(SelectedDevice.Name)) return;
        _audio.StopIncident(SelectedDevice.Id);
        if (_running && SelectedDevice.IsEnabled)
            _history.PauseMonitoring(SelectedDevice.Config, SelectedDevice.Status, DateTimeOffset.UtcNow);
        _knownDevices.Remove(SelectedDevice.Id);
        _config.Devices.Remove(SelectedDevice.Config);
        Devices.Remove(SelectedDevice);
        SelectedDevice = null;
        Save();
        RefreshDashboard();
    }

    private void DeviceChanged()
    {
        foreach (var device in Devices)
        {
            if (!_knownDevices.TryGetValue(device.Id, out var old)) continue;
            var endpointChanged = !old.Address.Equals(device.Address, StringComparison.OrdinalIgnoreCase);
            if (_running && old.Enabled && (!device.IsEnabled || endpointChanged))
                _history.PauseMonitoring(new DeviceConfig { Id = device.Id, Address = old.Address }, old.Status, DateTimeOffset.UtcNow);
            if (_running && device.IsEnabled && (!old.Enabled || endpointChanged))
                _history.BeginMonitoring(device.Config, !endpointChanged && !old.Enabled, DateTimeOffset.UtcNow);
            _knownDevices[device.Id] = (device.IsEnabled, device.Address, device.Status);
            DeviceUpdated?.Invoke(device.Id);
        }
        foreach (var device in Devices.Where(d => !d.IsEnabled || d.Status != DeviceStatus.Offline))
            _audio.StopIncident(device.Id);
        Save();
        RefreshDashboard();
    }

    private void RefreshDashboard()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(OnlineCount));
        OnPropertyChanged(nameof(OfflineCount));
        OnPropertyChanged(nameof(AverageResponseText));
        OnPropertyChanged(nameof(AvailabilityText));
        OnPropertyChanged(nameof(LastCheckedText));
        if (StatusFilter != "All statuses" || DeviceView.SortDescriptions.Count > 0) DeviceView.Refresh();
        OnPropertyChanged(nameof(HasNoVisibleDevices));
    }

    private void RefreshVisibleDevices()
    {
        DeviceView.Refresh();
        OnPropertyChanged(nameof(HasNoVisibleDevices));
    }

    private void EditSettings()
    {
        var edited = _dialogs.EditSettings(_config.Settings.Copy());
        if (edited is null) return;
        try
        {
            edited.Normalize();
            _config.Settings = edited;
            _history.SetRetentionDays(edited.HistoryRetentionDays);
            Save();
            _audio.SettingsChanged();
        }
        catch (Exception ex) { _dialogs.ShowError($"Could not save settings: {ex.Message}"); }
    }

    public void ToggleMute()
    {
        _config.IsMuted = !_config.IsMuted;
        _audio.SettingsChanged();
        Save();
        OnPropertyChanged(nameof(IsMuted));
        OnPropertyChanged(nameof(MuteText));
    }

    private void Save()
    {
        try { _store.Save(_config); }
        catch (Exception ex) { _dialogs.ShowError($"Could not save configuration: {ex.Message}"); }
    }

    public async ValueTask DisposeAsync()
    {
        _summaryTimer.Stop();
        await StopMonitoringAsync();
        _monitor.PingCompleted -= OnPingCompleted;
        await _monitor.DisposeAsync();
        _history.WriteFailed -= OnHistoryFailure;
        await _history.DisposeAsync();
        _audio.PlaybackFailed -= OnAudioFailure;
        await _audio.DisposeAsync();
    }

    private bool _historyFailureShown;
    private void OnHistoryFailure(string message)
    {
        if (_historyFailureShown) return;
        _historyFailureShown = true;
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        _ = dispatcher.BeginInvoke(() => _dialogs.ShowError($"Could not save monitoring history: {message}"));
    }

    private void OnAudioFailure(string message)
    {
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            _ = dispatcher.BeginInvoke(() => OnAudioFailure(message));
            return;
        }
        _dialogs.ShowError(message);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? property = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
