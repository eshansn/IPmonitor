using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using IPPingMonitor.Core;
using Forms = System.Windows.Forms;

namespace IPPingMonitor.Desktop;

public partial class MainWindow : Window, IMonitorDialogs
{
    private readonly MainViewModel _viewModel;
    private readonly AudioService _audio;
    private readonly Forms.NotifyIcon _tray;
    private readonly System.Drawing.Icon _appIcon;
    private bool _exiting;
    private bool _initialStartDone;
    private DeviceAnalyticsView? _analytics;

    public MainWindow()
    {
        InitializeComponent();
        WindowFrameTheme.Apply(this);
        var store = new ConfigStore();
        AppConfig config;
        try { config = store.Load(); }
        catch (Exception ex)
        {
            AppDialog.Show(this, "Configuration not loaded",
                $"Could not load saved configuration: {ex.Message}\nThe app will start with an empty list.", DialogTone.Warning);
            config = new AppConfig();
        }
        _audio = new AudioService(store, () => config.Settings, () => config.IsMuted);
        _viewModel = new MainViewModel(store, config, this, _audio);
        _viewModel.AnalyticsRequested += OpenAnalytics;
        DataContext = _viewModel;

        var menu = new Forms.ContextMenuStrip
        {
            BackColor = System.Drawing.Color.FromArgb(21, 31, 48),
            ForeColor = System.Drawing.Color.FromArgb(241, 245, 249),
            ShowImageMargin = false,
            Padding = new System.Windows.Forms.Padding(4),
            Renderer = new DarkTrayRenderer()
        };
        menu.Items.Add("Open", null, (_, _) => Dispatcher.Invoke(Restore));
        menu.Items.Add("Mute / Unmute", null, (_, _) => Dispatcher.Invoke(_viewModel.ToggleMute));
        menu.Items.Add("Exit", null, (_, _) => Dispatcher.Invoke(() => _ = ExitAsync()));
        using var iconStream = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/IPPingMonitor;component/Assets/monitor.ico")).Stream;
        using var loadedIcon = new System.Drawing.Icon(iconStream);
        _appIcon = (System.Drawing.Icon)loadedIcon.Clone();
        _tray = new Forms.NotifyIcon
        {
            Text = "IP Ping Monitor",
            Icon = _appIcon,
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.DoubleClick += (_, _) => Dispatcher.Invoke(Restore);
        Loaded += (_, _) =>
        {
            if (_initialStartDone) return;
            _initialStartDone = true;
            _viewModel.StartMonitoring();
        };
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) Hide(); };
        Closing += OnClosing;
    }

    private void Restore()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void DevicesGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element is not null && element is not DataGridRow)
            element = VisualTreeHelper.GetParent(element);
        if (element is DataGridRow row)
        {
            row.IsSelected = true;
            row.Focus();
        }
    }

    private void DevicesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element is not null && element is not DataGridRow && element is not System.Windows.Controls.CheckBox)
            element = VisualTreeHelper.GetParent(element);
        if (element is DataGridRow row && row.Item is DeviceViewModel device)
        {
            _viewModel.SelectedDevice = device;
            OpenAnalytics(device);
            e.Handled = true;
        }
    }

    private void OpenAnalytics(DeviceViewModel device)
    {
        CloseAnalytics();
        _analytics = new DeviceAnalyticsView(_viewModel, device);
        _analytics.BackRequested += CloseAnalytics;
        AnalyticsHost.Content = _analytics;
        AnalyticsHost.Visibility = Visibility.Visible;
        DashboardRoot.Visibility = Visibility.Collapsed;
    }

    private void CloseAnalytics()
    {
        if (_analytics is not null)
        {
            _analytics.BackRequested -= CloseAnalytics;
            _analytics.Dispose();
            _analytics = null;
        }
        AnalyticsHost.Content = null;
        AnalyticsHost.Visibility = Visibility.Collapsed;
        DashboardRoot.Visibility = Visibility.Visible;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        e.Cancel = true;
        Hide();
    }

    private async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        CloseAnalytics();
        _viewModel.AnalyticsRequested -= OpenAnalytics;
        await _viewModel.DisposeAsync();
        _tray.Visible = false;
        _tray.ContextMenuStrip?.Dispose();
        _tray.Dispose();
        _appIcon.Dispose();
        Close();
        System.Windows.Application.Current.Shutdown();
    }

    public DeviceConfig? EditDevice(DeviceConfig? existing)
    {
        var dialog = new DeviceWindow(existing) { Owner = this };
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    public string? ChooseImportFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import IP addresses",
            Filter = "IP lists (*.txt;*.csv;*.docx)|*.txt;*.csv;*.docx|Text files (*.txt)|*.txt|CSV files (*.csv)|*.csv|Word documents (*.docx)|*.docx",
            CheckFileExists = true
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    public void ShowImportResult(IpImportResult result)
    {
        AppDialog.Show(this, "IP import complete",
            $"Added {result.Devices.Count} IPs.\nSkipped {result.DuplicateCount} duplicates and {result.InvalidCount} invalid lines.",
            DialogTone.Info);
    }

    public MonitorSettings? EditSettings(MonitorSettings current)
    {
        var dialog = new SettingsWindow(current, _audio) { Owner = this };
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    public bool ConfirmRemoval(string name) => AppDialog.ConfirmRemoval(this,
        "Remove IP", $"Remove {name} from monitoring?");

    public void ShowError(string message) => AppDialog.Show(this, "IP Monitor", message, DialogTone.Error);
}

internal sealed class DarkTrayRenderer : Forms.ToolStripProfessionalRenderer
{
    private static readonly System.Drawing.Color Surface = System.Drawing.Color.FromArgb(21, 31, 48);
    private static readonly System.Drawing.Color Hover = System.Drawing.Color.FromArgb(28, 42, 63);
    private static readonly System.Drawing.Color Border = System.Drawing.Color.FromArgb(38, 52, 73);

    protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
    {
        using var brush = new System.Drawing.SolidBrush(Surface);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
    {
        using var brush = new System.Drawing.SolidBrush(e.Item.Selected ? Hover : Surface);
        e.Graphics.FillRectangle(brush, new System.Drawing.Rectangle(System.Drawing.Point.Empty, e.Item.Size));
    }

    protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
    {
        using var pen = new System.Drawing.Pen(Border);
        var bounds = new System.Drawing.Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        e.Graphics.DrawRectangle(pen, bounds);
    }
}
