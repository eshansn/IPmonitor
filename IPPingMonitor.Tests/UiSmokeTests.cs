using System.Threading;
using System.Windows;
using IPPingMonitor.Core;
using IPPingMonitor.Desktop;

internal static class UiSmokeTests
{
    public static async Task RunAsync()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ip-monitor-ui-test-" + Guid.NewGuid().ToString("N"));
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/IPPingMonitor;component/Theme.xaml")
                });
                var config = new AppConfig
                {
                    Devices = [new DeviceConfig { Name = "UI test", Address = "127.0.0.1" }]
                };
                var store = new ConfigStore(folder);
                var audio = new AudioService(store, () => config.Settings, () => config.IsMuted);
                var main = new MainViewModel(store, config, new TestDialogs(), audio);
                var view = new DeviceAnalyticsView(main, main.Devices[0]);
                foreach (var width in new[] { 840.0, 1440.0 })
                {
                    view.Measure(new Size(width, 700));
                    view.Arrange(new Rect(0, 0, width, 700));
                    if (view.ActualWidth < width - 1) throw new Exception("Analytics view did not fill the available width.");
                }
                view.Dispose();
                main.DisposeAsync().AsTask().GetAwaiter().GetResult();
                app.Shutdown();
                completion.SetResult();
            }
            catch (Exception ex) { completion.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task; }
        finally
        {
            thread.Join();
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class TestDialogs : IMonitorDialogs
    {
        public DeviceConfig? EditDevice(DeviceConfig? existing) => null;
        public string? ChooseImportFile() => null;
        public void ShowImportResult(IpImportResult result) { }
        public MonitorSettings? EditSettings(MonitorSettings current) => null;
        public bool ConfirmRemoval(string name) => false;
        public void ShowError(string message) => throw new Exception(message);
    }
}
