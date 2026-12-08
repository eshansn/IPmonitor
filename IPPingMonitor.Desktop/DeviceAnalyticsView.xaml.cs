using System.Globalization;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using IPPingMonitor.Core;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using Rectangle = System.Windows.Shapes.Rectangle;
using Path = System.Windows.Shapes.Path;
using UserControl = System.Windows.Controls.UserControl;

namespace IPPingMonitor.Desktop;

public partial class DeviceAnalyticsView : UserControl
{
    private readonly MainViewModel _main;
    private readonly DeviceViewModel _device;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _searchTimer;
    private HistorySnapshot? _snapshot;
    private HistorySummary? _summary;
    private bool _loading;
    private bool _reload;
    private bool _disposed;
    private bool _initialized;
    private DateTimeOffset _lastFullRefresh;
    private DateTimeOffset _customFrom;
    private DateTimeOffset _customTo;
    private DateTimeOffset? _lastStoredChecked;
    private DateTimeOffset? _lastStoredSuccess;
    private int _eventPage;
    private string _eventSort = "Time";
    private bool _eventDescending = true;
    private bool _eventsLoading;
    private bool _eventsReload;
    public event Action? BackRequested;

    private static readonly Brush Online = new SolidColorBrush(Color.FromRgb(52, 211, 153));
    private static readonly Brush Offline = new SolidColorBrush(Color.FromRgb(248, 113, 113));
    private static readonly Brush Unknown = new SolidColorBrush(Color.FromRgb(100, 116, 139));
    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(59, 130, 246));
    private static readonly Brush Border = new SolidColorBrush(Color.FromRgb(38, 52, 73));

    public DeviceAnalyticsView(MainViewModel main, DeviceViewModel device)
    {
        InitializeComponent();
        _main = main;
        _device = device;
        _customTo = DateTimeOffset.Now;
        _customFrom = _customTo.AddDays(-1);
        FromInput.Text = _customFrom.ToString("yyyy-MM-dd HH:mm");
        ToInput.Text = _customTo.ToString("yyyy-MM-dd HH:mm");
        RangeInput.ItemsSource = new[] { "Last hour", "Last 24 hours", "Last 7 days", "Last 30 days", "Last 90 days", "All time", "Custom range" };
        RangeInput.SelectedIndex = 1;
        ExportKind.ItemsSource = new[] { "Summary", "Events", "Pings" };
        ExportKind.SelectedIndex = 0;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) =>
        {
            if (!IsVisible) return;
            if (DateTimeOffset.UtcNow - _lastFullRefresh >= TimeSpan.FromSeconds(30)) _ = RefreshAsync();
            else UpdateActiveDurations();
        };
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); _eventPage = 0; _ = RefreshEventsAsync(); };
        _main.DeviceUpdated += OnDeviceUpdated;
        _initialized = true;
        Loaded += (_, _) => { _timer.Start(); _ = RefreshAsync(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _searchTimer.Stop();
        _main.DeviceUpdated -= OnDeviceUpdated;
    }

    private void OnDeviceUpdated(Guid id)
    {
        if (id == _device.Id && IsVisible) _ = RefreshAsync();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();

    private void Range_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized) return;
        _eventPage = 0;
        CustomInputs.Visibility = RangeInput.SelectedIndex == 6 ? Visibility.Visible : Visibility.Collapsed;
        _ = RefreshAsync();
    }

    private void ApplyCustom_Click(object sender, RoutedEventArgs e)
    {
        if (!TryLocalTime(FromInput.Text, out var from) || !TryLocalTime(ToInput.Text, out var to) || to <= from)
        {
            ShowError("Enter a valid start and end in yyyy-MM-dd HH:mm format. The end must follow the start.");
            return;
        }
        _customFrom = from;
        _customTo = to;
        _eventPage = 0;
        _ = RefreshAsync();
    }

    private static bool TryLocalTime(string text, out DateTimeOffset value)
    {
        if (DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var local))
        {
            value = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
            return true;
        }
        value = default;
        return false;
    }

    private void EventSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_initialized) return;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private async Task RefreshAsync()
    {
        if (_disposed || !_initialized) return;
        if (_loading) { _reload = true; return; }
        _loading = true;
        try
        {
            var to = DateTimeOffset.UtcNow;
            var from = RangeInput.SelectedIndex switch
            {
                0 => to.AddHours(-1),
                1 => to.AddDays(-1),
                2 => to.AddDays(-7),
                3 => to.AddDays(-30),
                4 => to.AddDays(-90),
                5 => await _main.History.FirstRecordedAtAsync(_device.Id) ?? to,
                6 => _customFrom,
                _ => to.AddDays(-1)
            };
            if (RangeInput.SelectedIndex == 6) to = _customTo < to ? _customTo : to;
            if (to <= from) from = to.AddSeconds(-1);
            var snapshot = await _main.History.ReadAsync(_device.Id, from, to, includeEvents: false);
            var latest = await _main.History.LatestPingTimesAsync(_device.Id);
            if (_disposed) return;
            _lastStoredChecked = latest.LastChecked;
            _lastStoredSuccess = latest.LastSuccess;
            _snapshot = snapshot;
            _summary = HistorySummary.Calculate(snapshot);
            _lastFullRefresh = DateTimeOffset.UtcNow;
            Render();
            await RefreshEventsAsync();
        }
        catch (Exception ex)
        {
            _lastFullRefresh = DateTimeOffset.UtcNow;
            if (!_disposed) RangeCaption.Text = $"History unavailable: {ex.Message}";
        }
        finally
        {
            _loading = false;
            if (_reload && !_disposed) { _reload = false; _ = RefreshAsync(); }
        }
    }

    private void Render()
    {
        if (_snapshot is null || _summary is null) return;
        TitleText.Text = _device.Name;
        TitleText.ToolTip = _device.Name;
        SubtitleText.Text = _device.Address + "  ·  Device analytics";
        RangeCaption.Text = $"{_snapshot.From.ToLocalTime():dd MMM yyyy HH:mm} – {_snapshot.To.ToLocalTime():dd MMM yyyy HH:mm}";
        RenderOverview();
        RenderMetrics();
        DrawDoughnut();
        DrawResponse();
        DrawTimeline();
        DrawBars(DailyCanvas, _summary.DailyUptime, true);
        DrawBars(FrequencyCanvas, _summary.OutageFrequency, false);
        FrequencyCaption.Text = (_snapshot.To - _snapshot.From) <= TimeSpan.FromDays(2) ? "Outages by hour"
            : (_snapshot.To - _snapshot.From) <= TimeSpan.FromDays(30) ? "Outages by day" : "Outages by week";
    }

    private async Task RefreshEventsAsync()
    {
        if (_disposed || _snapshot is null) return;
        if (_eventsLoading) { _eventsReload = true; return; }
        _eventsLoading = true;
        try
        {
            var snapshot = _snapshot;
            var pageNumber = _eventPage;
            var page = await _main.History.ReadEventPageAsync(_device.Id, snapshot.From, snapshot.To,
                EventSearch.Text.Trim(), _eventSort, _eventDescending, pageNumber);
            if (_disposed) return;
            if (_snapshot is null || _snapshot.From != snapshot.From || _eventPage != pageNumber)
            {
                _eventsReload = true;
                return;
            }
            EventsGrid.ItemsSource = page.Events.Select(entry => new EventRow(entry)).ToList();
            EventsEmpty.Visibility = page.Events.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EventsEmpty.Text = pageNumber == 0 ? "No events in this range." : "No more events on this page.";
            PreviousEventsButton.IsEnabled = pageNumber > 0;
            NextEventsButton.IsEnabled = page.HasMore;
            var first = pageNumber * 500 + (page.Events.Count > 0 ? 1 : 0);
            var last = pageNumber * 500 + page.Events.Count;
            EventCaption.Text = page.Events.Count == 0 ? "No matching events" :
                $"Showing events {first}–{last}{(page.HasMore ? " · More available" : "")} · Click a column to sort";
        }
        catch (Exception ex)
        {
            if (!_disposed) EventCaption.Text = $"Events unavailable: {ex.Message}";
        }
        finally
        {
            _eventsLoading = false;
            if (_eventsReload && !_disposed) { _eventsReload = false; _ = RefreshEventsAsync(); }
        }
    }

    private void PreviousEvents_Click(object sender, RoutedEventArgs e)
    {
        if (_eventPage == 0) return;
        _eventPage--;
        _ = RefreshEventsAsync();
    }

    private void NextEvents_Click(object sender, RoutedEventArgs e)
    {
        _eventPage++;
        _ = RefreshEventsAsync();
    }

    private void EventsGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var sort = e.Column.Header?.ToString() switch
        {
            "EVENT" => "Event", "FROM" => "From", "TO" => "To",
            "OUTAGE" => "Outage", "DETAILS" => "Details", _ => "Time"
        };
        _eventDescending = _eventSort == sort ? !_eventDescending : sort == "Time";
        _eventSort = sort;
        _eventPage = 0;
        foreach (var column in EventsGrid.Columns) column.SortDirection = null;
        e.Column.SortDirection = _eventDescending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        _ = RefreshEventsAsync();
    }

    private void UpdateActiveDurations()
    {
        RenderOverview();
        if (_snapshot is null || _summary is null || RangeInput.SelectedIndex == 6 || !_main.IsRunning || !_device.IsEnabled) return;
        _snapshot = _snapshot with { To = DateTimeOffset.UtcNow };
        _summary = HistorySummary.Calculate(_snapshot);
        RenderMetrics();
        DrawDoughnut();
        DrawTimeline();
        DrawBars(DailyCanvas, _summary.DailyUptime, true);
    }

    private void RenderMetrics()
    {
        if (_summary is null) return;
        MetricPanel.Children.Clear();
        foreach (var metric in _summary.Metrics) MetricPanel.Children.Add(StatCard(metric.Key, metric.Value, 178));
    }

    private void RenderOverview()
    {
        OverviewPanel.Children.Clear();
        var duration = _device.StatusSince is DateTimeOffset since && _main.IsRunning
            ? HistorySummary.Duration(DateTimeOffset.UtcNow - since) : "—";
        foreach (var item in new[]
        {
            ("DEVICE", _device.Name), ("IP ADDRESS", _device.Address),
            ("CONNECTION", _device.StatusText), ("LAST CHECKED", _lastStoredChecked?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? _device.LastCheckedText),
            ("LAST SUCCESS", _lastStoredSuccess?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? _device.LastSuccessText), ("RESPONSE", _device.ResponseText),
            ("CURRENT DURATION", duration), ("MONITORING", _main.IsRunning && _device.IsEnabled ? "Active" : "Paused")
        }) OverviewPanel.Children.Add(StatCard(item.Item1, item.Item2, 205));
    }

    private static Border StatCard(string label, string value, double width)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = label, FontSize = 10, Foreground = Unknown, FontWeight = FontWeights.Medium });
        var valueText = new TextBlock
        {
            Text = value, FontSize = value.Length > 15 ? 12 : 17,
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 7, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = value
        };
        if (label is not ("DEVICE" or "CONNECTION" or "MONITORING") &&
            System.Windows.Application.Current.TryFindResource("MonoFont") is FontFamily mono)
            valueText.FontFamily = mono;
        panel.Children.Add(valueText);
        return new Border
        {
            Width = width, MinHeight = 66, Background = new SolidColorBrush(Color.FromRgb(21, 31, 48)),
            BorderBrush = Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12), Margin = new Thickness(0, 0, 8, 8), Child = panel
        };
    }

    private void DrawDoughnut()
    {
        DoughnutCanvas.Children.Clear();
        if (_summary is null) return;
        var total = _summary.Online + _summary.Offline + _summary.Unknown;
        DoughnutPercent.Text = HistorySummary.Percent(_summary.UptimePercent);
        if (total <= TimeSpan.Zero) return;
        var online = _summary.Online.TotalMilliseconds / total.TotalMilliseconds;
        var offline = _summary.Offline.TotalMilliseconds / total.TotalMilliseconds;
        var unknown = _summary.Unknown.TotalMilliseconds / total.TotalMilliseconds;
        var start = 0.0;
        AddArc(start, online, Online, $"Online: {online * 100:0.##}% · {HistorySummary.Duration(_summary.Online)}");
        start += online;
        AddArc(start, offline, Offline, $"Offline: {offline * 100:0.##}% · {HistorySummary.Duration(_summary.Offline)}");
        start += offline;
        AddArc(start, unknown, Unknown, $"Unknown: {unknown * 100:0.##}% · {HistorySummary.Duration(_summary.Unknown)}");
        OnlineLegend.Text = $"●  Online  {HistorySummary.Duration(_summary.Online)}";
        OfflineLegend.Text = $"●  Offline  {HistorySummary.Duration(_summary.Offline)}";
        UnknownLegend.Text = $"●  Unknown  {HistorySummary.Duration(_summary.Unknown)}";
    }

    private void AddArc(double start, double fraction, Brush brush, string tooltip)
    {
        if (fraction <= 0) return;
        if (fraction >= 0.999999)
        {
            var ring = new Ellipse { Width = 156, Height = 156, Stroke = brush, StrokeThickness = 20, ToolTip = tooltip };
            Canvas.SetLeft(ring, 22); Canvas.SetTop(ring, 22);
            DoughnutCanvas.Children.Add(ring);
            return;
        }
        Point PointAt(double turn) => new(100 + 78 * Math.Cos(2 * Math.PI * turn - Math.PI / 2),
            100 + 78 * Math.Sin(2 * Math.PI * turn - Math.PI / 2));
        var figure = new PathFigure { StartPoint = PointAt(start), IsClosed = false };
        figure.Segments.Add(new ArcSegment(PointAt(start + fraction), new Size(78, 78), 0,
            fraction > 0.5, SweepDirection.Clockwise, true));
        DoughnutCanvas.Children.Add(new Path { Data = new PathGeometry([figure]), Stroke = brush,
            StrokeThickness = 20, ToolTip = tooltip });
    }

    private void DrawResponse()
    {
        ResponseCanvas.Children.Clear();
        if (_snapshot is null) return;
        var samples = _snapshot.ChartPings;
        var successful = samples.Where(p => p.Succeeded && p.LatencyMilliseconds.HasValue).ToArray();
        ResponseEmpty.Visibility = successful.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (successful.Length == 0) return;
        var width = Math.Max(100, ResponseCanvas.ActualWidth);
        var height = ResponseCanvas.Height;
        var left = 46.0;
        var plotWidth = width - left - 12;
        var plotHeight = height - 30;
        var max = Math.Max(1, successful.Max(p => p.LatencyMilliseconds!.Value));
        AddLine(ResponseCanvas, left, 0, left, plotHeight, Border, 1);
        AddLine(ResponseCanvas, left, plotHeight, width, plotHeight, Border, 1);
        AddLabel(ResponseCanvas, $"{max} ms", 0, 0);
        AddLabel(ResponseCanvas, "0", 20, plotHeight - 14);
        AddLabel(ResponseCanvas, _snapshot.From.ToLocalTime().ToString("dd MMM HH:mm"), left, plotHeight + 5);
        AddLabel(ResponseCanvas, _snapshot.To.ToLocalTime().ToString("dd MMM HH:mm"), Math.Max(left, width - 103), plotHeight + 5);
        Point? previous = null;
        foreach (var ping in samples)
        {
            if (!ping.Succeeded || ping.LatencyMilliseconds is null) { previous = null; continue; }
            var x = left + plotWidth * (ping.CheckedAt - _snapshot.From).TotalMilliseconds / (_snapshot.To - _snapshot.From).TotalMilliseconds;
            var y = 7 + (plotHeight - 14) * (1 - ping.LatencyMilliseconds.Value / (double)max);
            var point = new Point(x, y);
            if (previous is Point last) AddLine(ResponseCanvas, last.X, last.Y, x, y, Accent, 2);
            var dot = new Ellipse { Width = 7, Height = 7, Fill = Accent,
                ToolTip = $"{ping.CheckedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {ping.LatencyMilliseconds} ms" };
            Canvas.SetLeft(dot, x - 3.5); Canvas.SetTop(dot, y - 3.5); ResponseCanvas.Children.Add(dot);
            previous = point;
        }
    }

    private void DrawTimeline()
    {
        TimelineCanvas.Children.Clear();
        if (_snapshot is null || _summary is null) return;
        var width = Math.Max(100, TimelineCanvas.ActualWidth);
        var span = (_snapshot.To - _snapshot.From).TotalMilliseconds;
        foreach (var slice in _summary.Timeline)
        {
            var x = width * (slice.Start - _snapshot.From).TotalMilliseconds / span;
            var w = Math.Max(1, width * slice.Duration.TotalMilliseconds / span);
            var rectangle = new Rectangle
            {
                Width = w, Height = 32, Fill = slice.Status == DeviceStatus.Online ? Online :
                    slice.Status == DeviceStatus.Offline ? Offline : Unknown,
                ToolTip = $"{slice.Status?.ToString() ?? "Unknown / unmonitored"}\n{slice.Start.ToLocalTime():yyyy-MM-dd HH:mm:ss} – {slice.End.ToLocalTime():yyyy-MM-dd HH:mm:ss}\n{HistorySummary.Duration(slice.Duration)}"
            };
            Canvas.SetLeft(rectangle, x); Canvas.SetTop(rectangle, 8); TimelineCanvas.Children.Add(rectangle);
        }
        TimelineStart.Text = _snapshot.From.ToLocalTime().ToString("dd MMM yyyy HH:mm");
        TimelineEnd.Text = _snapshot.To.ToLocalTime().ToString("dd MMM yyyy HH:mm");
    }

    private static void DrawBars(Canvas canvas, IReadOnlyList<ChartBar> bars, bool percent)
    {
        canvas.Children.Clear();
        var width = Math.Max(100, canvas.ActualWidth);
        var height = canvas.Height;
        if (bars.Count == 0)
        {
            AddLabel(canvas, "No outages in this range.", 8, height / 2 - 10);
            return;
        }
        if (!percent && bars.All(b => b.Value == 0))
        {
            AddLabel(canvas, "No outages in this range.", 8, height / 2 - 10);
            return;
        }
        if (percent && bars.All(b => double.IsNaN(b.Value)))
        {
            AddLabel(canvas, "Insufficient monitored time in this range.", 8, height / 2 - 10);
            return;
        }
        var max = percent ? 100 : Math.Max(1, bars.Max(b => b.Value));
        var plotHeight = height - 28;
        var slot = width / bars.Count;
        for (var i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            var unknown = double.IsNaN(bar.Value);
            var h = unknown ? 5 : bar.Value <= 0 ? 1 : Math.Max(2, plotHeight * bar.Value / max);
            var rectangle = new Rectangle
            {
                Width = Math.Max(1, slot - Math.Min(6, slot * 0.2)), Height = h,
                Fill = unknown ? Unknown : bar.Value <= 0 ? Brushes.Transparent : percent ? Online : Offline, ToolTip = bar.Tooltip
            };
            Canvas.SetLeft(rectangle, i * slot + Math.Min(3, slot * 0.1));
            Canvas.SetTop(rectangle, plotHeight - h);
            canvas.Children.Add(rectangle);
            if (i == 0 || i == bars.Count - 1 || (slot > 55 && i % Math.Max(1, (int)(65 / slot)) == 0))
                AddLabel(canvas, bar.Label, i * slot, plotHeight + 5);
        }
    }

    private static void AddLine(Canvas canvas, double x1, double y1, double x2, double y2, Brush brush, double thickness)
        => canvas.Children.Add(new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = brush, StrokeThickness = thickness });

    private static void AddLabel(Canvas canvas, string text, double x, double y)
    {
        var label = new TextBlock { Text = text, FontSize = 10, Foreground = Unknown };
        Canvas.SetLeft(label, x); Canvas.SetTop(label, y); canvas.Children.Add(label);
    }

    private void Chart_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_snapshot is null) return;
        if (ReferenceEquals(sender, ResponseCanvas)) DrawResponse();
        else if (ReferenceEquals(sender, TimelineCanvas)) DrawTimeline();
        else if (ReferenceEquals(sender, DailyCanvas) && _summary is not null) DrawBars(DailyCanvas, _summary.DailyUptime, true);
        else if (ReferenceEquals(sender, FrequencyCanvas) && _summary is not null) DrawBars(FrequencyCanvas, _summary.OutageFrequency, false);
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null || _summary is null) return;
        var kind = ExportKind.SelectedItem as string ?? "Summary";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv", DefaultExt = ".csv", AddExtension = true,
            FileName = $"{SafeName(_device.Name)}-{kind.ToLowerInvariant()}-{DateTime.Now:yyyyMMdd}.csv"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            await _main.History.ExportAsync(_device.Id, _device.Name, _device.Address, _snapshot.From,
                _snapshot.To, kind, dialog.FileName, _summary);
        }
        catch (Exception ex) { ShowError($"Could not export history: {ex.Message}"); }
    }

    private static string SafeName(string name) => string.Concat(name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private void ShowError(string message)
        => AppDialog.Show(Window.GetWindow(this) ?? System.Windows.Application.Current.MainWindow, "Device analytics", message, DialogTone.Warning);

    private sealed class EventRow
    {
        public string Time { get; }
        public string Type { get; }
        public string PreviousStatus { get; }
        public string NewStatus { get; }
        public string Duration { get; }
        public string Reason { get; }
        public Brush StatusBrush { get; }
        public bool IsOffline { get; }
        public bool IsWarning { get; }

        public EventRow(HistoryEvent entry)
        {
            Time = entry.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            Type = entry.Type;
            PreviousStatus = entry.PreviousStatus;
            NewStatus = entry.NewStatus;
            Duration = entry.OutageDuration is TimeSpan duration ? HistorySummary.Duration(duration) : "—";
            Reason = entry.FailureReason ?? "—";
            IsOffline = entry.Type == "Connection lost";
            IsWarning = entry.Type is "Ping timeout" or "Monitoring error";
            StatusBrush = IsOffline ? Offline : IsWarning ? new SolidColorBrush(Color.FromRgb(251, 191, 36)) :
                entry.Type == "Connection restored" ? Online : Unknown;
        }
    }
}
