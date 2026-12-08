using IPPingMonitor.Core;
using IPPingMonitor.Desktop;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

var state = new MonitorState();
var t0 = DateTimeOffset.UtcNow;
var initiallyUnreachable = new MonitorState();
Check(initiallyUnreachable.Record(false, null, t0, 3) == StatusChange.None, "Initial failure must not alert.");
Check(initiallyUnreachable.Record(false, null, t0.AddSeconds(5), 3) == StatusChange.None, "Second initial failure must not alert.");
Check(initiallyUnreachable.Record(false, null, t0.AddSeconds(10), 3) == StatusChange.BecameOffline,
    "An initially unreachable device must alert when its failure threshold is reached.");
Check(initiallyUnreachable.Status == DeviceStatus.Offline, "Initial failures must still show Offline.");
Check(initiallyUnreachable.Record(false, null, t0.AddSeconds(15), 3) == StatusChange.None,
    "Continuing initial outage must not create another transition.");
Check(initiallyUnreachable.Record(true, 7, t0.AddSeconds(20), 3) == StatusChange.Recovered,
    "Initial outage should recover on success.");
Check(initiallyUnreachable.Record(false, null, t0.AddSeconds(25), 1) == StatusChange.BecameOffline,
    "A device that has been Online must alert when it goes Offline.");
Check(state.Record(true, 12, t0, 3) == StatusChange.None, "First success should establish online status.");
Check(state.Status == DeviceStatus.Online && state.LastSuccessfulResponse == t0 && state.ResponseMilliseconds == 12,
    "Success details were not recorded.");
Check(state.Record(false, null, t0.AddSeconds(5), 3) == StatusChange.None, "One failure should not take a device offline.");
Check(state.Record(false, null, t0.AddSeconds(10), 3) == StatusChange.None, "Two failures should not take a device offline.");
Check(state.Status == DeviceStatus.Online, "Status changed before the threshold.");
Check(state.Record(false, null, t0.AddSeconds(15), 3) == StatusChange.BecameOffline, "Third failure must enter offline once.");
Check(state.Record(false, null, t0.AddSeconds(20), 3) == StatusChange.None, "Further failures must not repeat the transition.");
Check(state.LastSuccessfulResponse == t0 && state.ResponseMilliseconds is null, "Last success or failed latency is wrong.");
Check(state.Record(true, 8, t0.AddSeconds(25), 3) == StatusChange.Recovered, "A successful ping must recover immediately.");
Check(state.Status == DeviceStatus.Online && state.ConsecutiveFailures == 0, "Recovery did not reset state.");
var gatedRecovery = new MonitorState();
gatedRecovery.Record(false, null, t0, 1, 2);
Check(gatedRecovery.Record(true, 5, t0.AddSeconds(1), 1, 2) == StatusChange.None &&
      gatedRecovery.Status == DeviceStatus.Offline, "One success must not recover when the threshold is two.");
Check(gatedRecovery.Record(false, null, t0.AddSeconds(2), 1, 2) == StatusChange.None,
    "A failure during recovery must not repeat the outage event.");
gatedRecovery.Record(true, 5, t0.AddSeconds(3), 1, 2);
Check(gatedRecovery.Record(true, 4, t0.AddSeconds(4), 1, 2) == StatusChange.Recovered,
    "The configured recovery threshold must restore service once.");
state.Reset(false);
Check(state.Status == DeviceStatus.Paused && state.ConsecutiveFailures == 0, "Disabling did not pause the device.");

var displayDevice = new DeviceViewModel(new DeviceConfig { Name = "Display", Address = "192.0.2.10" }, () => { });
displayDevice.Record(new PingResult(displayDevice.Id, displayDevice.Address, false, null, t0), 3);
Check(displayDevice.IsWarning && displayDevice.StatusText == "Warning" && !displayDevice.IsOffline,
    "A device with a recent failure should show a warning before it becomes offline.");
displayDevice.Record(new PingResult(displayDevice.Id, displayDevice.Address, false, null, t0.AddSeconds(1)), 3);
displayDevice.Record(new PingResult(displayDevice.Id, displayDevice.Address, false, null, t0.AddSeconds(2)), 3);
Check(displayDevice.IsOffline && !displayDevice.IsWarning && displayDevice.StatusText == "Offline",
    "The offline row state should follow the monitoring threshold.");
displayDevice.Record(new PingResult(displayDevice.Id, displayDevice.Address, true, 4, t0.AddSeconds(3)), 3);
Check(!displayDevice.IsOffline && !displayDevice.IsWarning && displayDevice.StatusText == "Online",
    "The row state should recover on the next successful ping.");

var loopback = await new SystemPingProbe().PingAsync("127.0.0.1", 1000, CancellationToken.None);
Check(loopback.Succeeded && loopback.ElapsedMilliseconds.HasValue, "The Windows ping probe did not reach loopback.");

var testDirectory = Path.Combine(AppContext.BaseDirectory, "test-data-" + Guid.NewGuid().ToString("N"));
try
{
    var store = new ConfigStore(testDirectory);
    var config = new AppConfig
    {
        Devices = [new DeviceConfig { Name = "Router", Address = "192.0.2.1", IsEnabled = false }],
        Settings = new MonitorSettings { IntervalSeconds = 7, FailureThreshold = 4, RecoveryThreshold = 2,
            HistoryRetentionDays = 180, AlertRepeatSeconds = 120 },
        IsMuted = true
    };
    store.Save(config);
    var loaded = store.Load();
    Check(loaded.Devices.Count == 1 && loaded.Devices[0].Name == "Router" && !loaded.Devices[0].IsEnabled,
        "Device configuration did not round trip.");
    Check(loaded.Settings.IntervalSeconds == 7 && loaded.Settings.FailureThreshold == 4
          && loaded.Settings.RecoveryThreshold == 2 && loaded.Settings.HistoryRetentionDays == 180
          && loaded.Settings.AlertRepeatSeconds == 120 && loaded.IsMuted, "Settings did not round trip.");

    var textPath = Path.Combine(testDirectory, "ips.txt");
    File.WriteAllText(textPath, "192.0.2.1\nOffice router,192.0.2.2\n192.0.2.2\n2001:db8::1\nnot an IP\n");
    var textImport = IpFileImporter.Import(textPath, ["192.0.2.1"]);
    Check(textImport.Devices.Count == 2 && textImport.Devices[0].Name == "Office router" &&
          textImport.Devices[1].Address == "2001:db8::1" && textImport.DuplicateCount == 2 &&
          textImport.InvalidCount == 1, "Text import did not parse names, IPv6, or skipped rows correctly.");

    var csvPath = Path.Combine(testDirectory, "ips.csv");
    File.WriteAllText(csvPath, "Name,IP address\n\"Main, office\",198.51.100.4\n198.51.100.5,Branch\n");
    var csvImport = IpFileImporter.Import(csvPath, []);
    Check(csvImport.Devices.Count == 2 && csvImport.Devices[0].Name == "Main, office" &&
          csvImport.Devices[1].Name == "Branch" && csvImport.InvalidCount == 0,
          "CSV import did not handle headers, quotes, or either column order.");

    var wordPath = Path.Combine(testDirectory, "ips.docx");
    using (var archive = System.IO.Compression.ZipFile.Open(wordPath, System.IO.Compression.ZipArchiveMode.Create))
    using (var writer = new StreamWriter(archive.CreateEntry("word/document.xml").Open()))
        writer.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" +
                     "<w:p><w:r><w:t>203.0.113.8</w:t></w:r></w:p>" +
                     "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>Server</w:t></w:r></w:p></w:tc>" +
                     "<w:tc><w:p><w:r><w:t>203.0.113.9</w:t></w:r></w:p></w:tc></w:tr></w:tbl>" +
                     "</w:body></w:document>");
    var wordImport = IpFileImporter.Import(wordPath, []);
    Check(wordImport.Devices.Count == 2 && wordImport.Devices[1].Name == "Server" &&
          wordImport.Devices[1].Address == "203.0.113.9", "Word paragraph or table import failed.");
}
finally
{
    if (Directory.Exists(testDirectory)) Directory.Delete(testDirectory, recursive: true);
}

var device = new DeviceConfig { Address = "192.0.2.1" };
var probe = new DelayedProbe(TimeSpan.FromMilliseconds(650));
await using (var monitor = new PingMonitor(() => [device], () => new MonitorSettings { IntervalSeconds = 1 }, probe))
{
    var completed = 0;
    monitor.PingCompleted += _ => Interlocked.Increment(ref completed);
    monitor.Start();
    await Task.Delay(2350);
    await monitor.StopAsync();
    Check(completed >= 2, "Continuous monitoring did not repeat.");
    Check(probe.MaxActive == 1, "Ping cycles overlapped for one IP.");
    var stoppedCount = completed;
    await Task.Delay(150);
    Check(completed == stoppedCount, "Ping completed after monitoring stopped.");
}

var manyDevices = Enumerable.Range(1, 24).Select(i => new DeviceConfig { Address = $"192.0.2.{i}" }).ToArray();
var boundedProbe = new DelayedProbe(TimeSpan.FromSeconds(2));
await using (var monitor = new PingMonitor(() => manyDevices, () => new MonitorSettings { IntervalSeconds = 1 }, boundedProbe))
{
    monitor.Start();
    await Task.Delay(200);
    Check(boundedProbe.MaxActive <= 16, "Concurrent ping limit was exceeded.");
    await monitor.StopAsync();
}

Console.WriteLine("All monitoring and storage tests passed.");
await HistoryTests.RunAsync();
await UiSmokeTests.RunAsync();
await AudioTests.RunAsync();

sealed class DelayedProbe(TimeSpan delay) : IPingProbe
{
    private int _active;
    private int _maxActive;
    public int MaxActive => _maxActive;

    public async Task<(bool Succeeded, long? ElapsedMilliseconds)> PingAsync(
        string address, int timeoutMilliseconds, CancellationToken cancellationToken)
    {
        var active = Interlocked.Increment(ref _active);
        while (true)
        {
            var previous = _maxActive;
            if (active <= previous || Interlocked.CompareExchange(ref _maxActive, active, previous) == previous) break;
        }
        try
        {
            await Task.Delay(delay, cancellationToken);
            return (true, (long)delay.TotalMilliseconds);
        }
        finally { Interlocked.Decrement(ref _active); }
    }
}
