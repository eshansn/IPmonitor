using IPPingMonitor.Core;

internal static class HistoryTests
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    public static async Task RunAsync()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ip-monitor-history-test-" + Guid.NewGuid().ToString("N"));
        var device = new DeviceConfig { Name = "Router", Address = "192.0.2.1" };
        var other = new DeviceConfig { Name = "Other", Address = "192.0.2.2" };
        var start = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeMilliseconds());
        try
        {
            await using (var history = new HistoryStore(folder, 30))
            {
                history.BeginMonitoring(device, false, start);
                history.BeginMonitoring(other, false, start);
                history.RecordPing(new PingResult(device.Id, device.Address, true, 12, start.AddMinutes(1)),
                    DeviceStatus.Checking, DeviceStatus.Online);
                history.RecordPing(new PingResult(other.Id, other.Address, true, 4, start.AddMinutes(1)),
                    DeviceStatus.Checking, DeviceStatus.Online);
                history.RecordPing(new PingResult(device.Id, device.Address, false, null, start.AddMinutes(2), true, "TimedOut"),
                    DeviceStatus.Online, DeviceStatus.Online);
                history.RecordPing(new PingResult(device.Id, device.Address, false, null, start.AddMinutes(3), true, "TimedOut"),
                    DeviceStatus.Online, DeviceStatus.Online);
                history.RecordPing(new PingResult(device.Id, device.Address, false, null, start.AddMinutes(4), true, "TimedOut"),
                    DeviceStatus.Online, DeviceStatus.Offline);
                history.RecordPing(new PingResult(device.Id, device.Address, false, null, start.AddMinutes(5), true, "TimedOut"),
                    DeviceStatus.Offline, DeviceStatus.Offline);
                history.RecordPing(new PingResult(device.Id, device.Address, true, 8, start.AddMinutes(6)),
                    DeviceStatus.Offline, DeviceStatus.Online);
                history.PauseMonitoring(device, DeviceStatus.Online, start.AddMinutes(7));
                history.BeginMonitoring(device, true, start.AddMinutes(8));
                history.RecordPing(new PingResult(device.Id, device.Address, true, 10, start.AddMinutes(9)),
                    DeviceStatus.Checking, DeviceStatus.Online);
                var snapshot = await history.ReadAsync(device.Id, start, start.AddMinutes(10));
                Check(await history.FirstRecordedAtAsync(device.Id) == start,
                    "All-time history must begin with the first monitoring event.");
                var latest = await history.LatestPingTimesAsync(device.Id);
                Check(latest.LastChecked == start.AddMinutes(9) && latest.LastSuccess == start.AddMinutes(9),
                    "Overview times must come from persisted ping history.");
                var summary = HistorySummary.Calculate(snapshot);
                Check(snapshot.Pings.Total == 7 && snapshot.Pings.Failed == 4, "Ping counts must include every attempt.");
                Check(summary.Outages == 1 && summary.Online == TimeSpan.FromMinutes(5) &&
                    summary.Offline == TimeSpan.FromMinutes(2),
                    $"Confirmed duration calculations are wrong: online={summary.Online}, offline={summary.Offline}, outages={summary.Outages}, periods={snapshot.Periods.Count}.");
                Check(summary.Unknown == TimeSpan.FromMinutes(3), "Checking and paused gaps must remain unknown.");
                Check(Math.Abs(summary.UptimePercent!.Value - 500.0 / 7) < 0.01, "Time-based uptime is wrong.");
                Check(Math.Abs(summary.PingFailurePercent!.Value - 400.0 / 7) < 0.01, "Ping failures must be separate from downtime.");
                Check(summary.LongestOutage == TimeSpan.FromMinutes(2) &&
                    summary.MeanTimeToRecovery == TimeSpan.FromMinutes(2), "Outage recovery durations are wrong.");
                Check(snapshot.Events.Count(e => e.Type == "Connection lost") == 1 &&
                    snapshot.Events.Count(e => e.Type == "Connection restored") == 1 &&
                    snapshot.Events.Count(e => e.Type == "Ping timeout") == 4, "State events or timeout events are wrong.");
                var firstPage = await history.ReadEventPageAsync(device.Id, start, start.AddMinutes(10),
                    "Connection", "Event", false, 0, 1);
                var secondPage = await history.ReadEventPageAsync(device.Id, start, start.AddMinutes(10),
                    "Connection", "Event", false, 1, 1);
                Check(firstPage.HasMore && firstPage.Events.Count == 1 && secondPage.Events.Count == 1 &&
                    firstPage.Events[0].Type == "Connection lost" && secondPage.Events[0].Type == "Connection restored",
                    "Event paging, search, or database sorting is wrong.");
                var narrow = await history.ReadAsync(device.Id, start.AddMinutes(4), start.AddMinutes(6));
                Check(HistorySummary.Calculate(narrow).Offline == TimeSpan.FromMinutes(2), "Date range clipping is wrong.");
                var otherSnapshot = await history.ReadAsync(other.Id, start, start.AddMinutes(10));
                Check(otherSnapshot.Pings.Total == 1, "Devices must have isolated history.");
                var empty = HistorySummary.Calculate(await history.ReadAsync(Guid.NewGuid(), start, start.AddMinutes(10)));
                Check(empty.UptimePercent is null && empty.PingFailurePercent is null &&
                    empty.Metrics["Uptime"] == "Insufficient data", "Empty history must not invent statistics.");
                var active = new DeviceConfig { Name = "Active outage", Address = "192.0.2.3" };
                history.BeginMonitoring(active, false, start);
                history.RecordPing(new PingResult(active.Id, active.Address, false, null, start.AddMinutes(1)),
                    DeviceStatus.Checking, DeviceStatus.Offline);
                var activeAtThree = HistorySummary.Calculate(await history.ReadAsync(active.Id, start, start.AddMinutes(3)));
                var activeAtFour = HistorySummary.Calculate(await history.ReadAsync(active.Id, start, start.AddMinutes(4)));
                Check(activeAtThree.Offline == TimeSpan.FromMinutes(2) && activeAtFour.Offline == TimeSpan.FromMinutes(3),
                    "An active outage must keep accumulating downtime.");
                foreach (var kind in new[] { "Summary", "Events", "Pings" })
                {
                    var path = Path.Combine(folder, kind + ".csv");
                    await history.ExportAsync(device.Id, device.Name, device.Address, start, start.AddMinutes(10), kind, path, summary);
                    Check(File.ReadAllText(path).Contains(device.Address) && new FileInfo(path).Length > 80,
                        kind + " CSV must contain real device data.");
                }
                var aged = new DeviceConfig { Address = "192.0.2.4" };
                var oldTime = DateTimeOffset.UtcNow.AddDays(-40);
                history.RecordPing(new PingResult(aged.Id, aged.Address, true, 20, oldTime),
                    DeviceStatus.Checking, DeviceStatus.Online);
                history.SetRetentionDays(30);
                var agedSnapshot = await history.ReadAsync(aged.Id, oldTime.AddDays(-1), DateTimeOffset.UtcNow);
                Check(agedSnapshot.Pings.Total == 0, "Changing retention must promptly prune old pings.");
            }
            await using (var reopened = new HistoryStore(folder))
            {
                var snapshot = await reopened.ReadAsync(device.Id, start, start.AddMinutes(10));
                Check(snapshot.Pings.Total == 7, "Ping history must survive restart.");
                Check(snapshot.Periods.All(p => p.End is not null), "Restart must close open periods at their last ping.");
                Check(HistorySummary.Calculate(snapshot).Unknown >= TimeSpan.FromMinutes(4),
                    "Time after an unexpected shutdown must remain unknown.");
            }
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
