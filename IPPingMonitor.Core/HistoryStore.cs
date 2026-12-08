using System.Globalization;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace IPPingMonitor.Core;

public sealed record HistoryPeriod(DateTimeOffset Start, DateTimeOffset? End, DeviceStatus Status);
public sealed record HistoryPing(DateTimeOffset CheckedAt, bool Succeeded, long? LatencyMilliseconds, string? FailureReason);
public sealed record HistoryEvent(long Id, Guid DeviceId, string Address, string Type, DateTimeOffset At,
    string PreviousStatus, string NewStatus, TimeSpan? OutageDuration, string? FailureReason);
public sealed record HistoryEventPage(IReadOnlyList<HistoryEvent> Events, bool HasMore);
public sealed record PingStatistics(long Total, long Failed, long? Minimum, long? Maximum, double? Average);
public sealed record HistorySnapshot(DateTimeOffset From, DateTimeOffset To, IReadOnlyList<HistoryPeriod> Periods,
    IReadOnlyList<HistoryPing> ChartPings, IReadOnlyList<HistoryEvent> Events, PingStatistics Pings);

public sealed class HistoryStore : IAsyncDisposable
{
    private readonly string _path;
    private readonly Channel<WriteOperation> _writes = Channel.CreateUnbounded<WriteOperation>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _writer;
    private int _retentionDays;
    private DateTime _lastPrune = DateTime.MinValue;
    public event Action<string>? WriteFailed;

    private sealed record WriteOperation(Action<SqliteConnection> Action, TaskCompletionSource? Completion = null);

    public HistoryStore(string dataDirectory, int retentionDays = 90)
    {
        _path = Path.Combine(dataDirectory, "history.db");
        _retentionDays = ValidRetention(retentionDays);
        _writer = Task.Run(WriteLoopAsync);
    }

    public void SetRetentionDays(int days)
    {
        Interlocked.Exchange(ref _retentionDays, ValidRetention(days));
        Enqueue(Prune);
    }
    private static int ValidRetention(int days) => days is 30 or 90 or 180 or 365 ? days : 90;
    private static long Ms(DateTimeOffset value) => value.ToUnixTimeMilliseconds();
    private static DateTimeOffset Time(long value) => DateTimeOffset.FromUnixTimeMilliseconds(value);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true,
            DefaultTimeout = 10
        }.ToString());
        connection.Open();
        return connection;
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            SQLitePCL.Batteries_V2.Init();
            using var connection = Open();
            Execute(connection, "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;");
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS ping_results (
                    id INTEGER PRIMARY KEY, device_id TEXT NOT NULL, address TEXT NOT NULL,
                    checked_at_ms INTEGER NOT NULL, succeeded INTEGER NOT NULL,
                    latency_ms INTEGER, failure_reason TEXT);
                CREATE INDEX IF NOT EXISTS ix_ping_device_time ON ping_results(device_id, checked_at_ms);
                CREATE INDEX IF NOT EXISTS ix_ping_device_success_time ON ping_results(device_id, succeeded, checked_at_ms);
                CREATE INDEX IF NOT EXISTS ix_ping_retention ON ping_results(checked_at_ms);
                CREATE TABLE IF NOT EXISTS monitoring_events (
                    id INTEGER PRIMARY KEY, device_id TEXT NOT NULL, address TEXT NOT NULL,
                    event_type TEXT NOT NULL, at_ms INTEGER NOT NULL,
                    previous_status TEXT NOT NULL, new_status TEXT NOT NULL,
                    outage_duration_ms INTEGER, failure_reason TEXT);
                CREATE INDEX IF NOT EXISTS ix_event_device_time ON monitoring_events(device_id, at_ms);
                CREATE INDEX IF NOT EXISTS ix_event_retention ON monitoring_events(at_ms);
                CREATE TABLE IF NOT EXISTS status_periods (
                    id INTEGER PRIMARY KEY, device_id TEXT NOT NULL, address TEXT NOT NULL,
                    status TEXT NOT NULL CHECK(status IN ('Online','Offline')),
                    start_ms INTEGER NOT NULL, end_ms INTEGER);
                CREATE INDEX IF NOT EXISTS ix_period_device_time ON status_periods(device_id, start_ms, end_ms);
                CREATE INDEX IF NOT EXISTS ix_period_retention ON status_periods(end_ms);
                """);
            // A previous process may have exited unexpectedly. Its last ping is the last confirmed time.
            Execute(connection, """
                UPDATE status_periods SET end_ms = MAX(start_ms, COALESCE(
                    (SELECT MAX(p.checked_at_ms) FROM ping_results p
                     WHERE p.device_id = status_periods.device_id AND p.checked_at_ms >= status_periods.start_ms),
                    start_ms)) WHERE end_ms IS NULL;
                """);
            Prune(connection);
            _ready.SetResult();
            await foreach (var work in _writes.Reader.ReadAllAsync())
            {
                try
                {
                    work.Action(connection);
                    if (DateTime.UtcNow.Date > _lastPrune.Date) Prune(connection);
                    work.Completion?.TrySetResult();
                }
                catch (Exception ex)
                {
                    work.Completion?.TrySetException(ex);
                    WriteFailed?.Invoke(ex.Message);
                }
            }
        }
        catch (Exception ex)
        {
            _ready.TrySetException(ex);
            WriteFailed?.Invoke(ex.Message);
            while (_writes.Reader.TryRead(out var work)) work.Completion?.TrySetException(ex);
        }
    }

    private void Prune(SqliteConnection connection)
    {
        var cutoff = Ms(DateTimeOffset.UtcNow.AddDays(-Volatile.Read(ref _retentionDays)));
        using var transaction = connection.BeginTransaction();
        Execute(connection, "DELETE FROM ping_results WHERE checked_at_ms < $cutoff", ("$cutoff", cutoff));
        Execute(connection, "DELETE FROM monitoring_events WHERE at_ms < $cutoff", ("$cutoff", cutoff));
        Execute(connection, "DELETE FROM status_periods WHERE end_ms IS NOT NULL AND end_ms <= $cutoff", ("$cutoff", cutoff));
        Execute(connection, "UPDATE status_periods SET start_ms = $cutoff WHERE start_ms < $cutoff", ("$cutoff", cutoff));
        transaction.Commit();
        _lastPrune = DateTime.UtcNow;
    }

    private static void Execute(SqliteConnection connection, string sql, params (string Name, object? Value)[] args)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in args) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private void Enqueue(Action<SqliteConnection> action) => _writes.Writer.TryWrite(new(action));

    public void BeginMonitoring(DeviceConfig device, bool resumed, DateTimeOffset at)
    {
        Enqueue(connection =>
        {
            ClosePeriod(connection, device.Id, at);
            AddEvent(connection, device.Id, device.Address, resumed ? "Monitoring resumed" : "Monitoring started",
                at, resumed ? "Paused" : "Unknown", "Checking", null, null);
        });
    }

    public void PauseMonitoring(DeviceConfig device, DeviceStatus previous, DateTimeOffset at)
    {
        Enqueue(connection =>
        {
            ClosePeriod(connection, device.Id, at);
            AddEvent(connection, device.Id, device.Address, "Monitoring paused", at, previous.ToString(), "Paused", null, null);
        });
    }

    public void RecordPing(PingResult result, DeviceStatus previous, DeviceStatus current)
    {
        Enqueue(connection =>
        {
            using var transaction = connection.BeginTransaction();
            var id = result.DeviceId.ToString("N");
            Execute(connection, """
                INSERT INTO ping_results(device_id,address,checked_at_ms,succeeded,latency_ms,failure_reason)
                VALUES($id,$address,$at,$ok,$latency,$reason)
                """, ("$id", id), ("$address", result.Address), ("$at", Ms(result.CheckedAt)),
                ("$ok", result.Succeeded ? 1 : 0), ("$latency", result.ElapsedMilliseconds),
                ("$reason", result.FailureReason));
            if (result.TimedOut)
                AddEvent(connection, result.DeviceId, result.Address, "Ping timeout", result.CheckedAt,
                    previous.ToString(), current.ToString(), null, result.FailureReason);
            else if (!result.Succeeded && result.FailureReason is not null && result.FailureReason != "DestinationHostUnreachable")
                AddEvent(connection, result.DeviceId, result.Address, "Monitoring error", result.CheckedAt,
                    previous.ToString(), current.ToString(), null, result.FailureReason);

            if (current is DeviceStatus.Online or DeviceStatus.Offline && current != previous)
            {
                var outageStart = previous == DeviceStatus.Offline ? OpenPeriodStart(connection, result.DeviceId) : null;
                ClosePeriod(connection, result.DeviceId, result.CheckedAt);
                Execute(connection, "INSERT INTO status_periods(device_id,address,status,start_ms) VALUES($id,$address,$status,$at)",
                    ("$id", id), ("$address", result.Address), ("$status", current.ToString()), ("$at", Ms(result.CheckedAt)));
                if (current == DeviceStatus.Offline)
                    AddEvent(connection, result.DeviceId, result.Address, "Connection lost", result.CheckedAt,
                        previous.ToString(), "Offline", null, result.FailureReason);
                else if (previous == DeviceStatus.Offline)
                    AddEvent(connection, result.DeviceId, result.Address, "Connection restored", result.CheckedAt,
                        "Offline", "Online", outageStart is long start ? TimeSpan.FromMilliseconds(Math.Max(0, Ms(result.CheckedAt) - start)) : null, null);
            }
            transaction.Commit();
        });
    }

    private static long? OpenPeriodStart(SqliteConnection connection, Guid deviceId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT start_ms FROM status_periods WHERE device_id=$id AND end_ms IS NULL ORDER BY id DESC LIMIT 1";
        cmd.Parameters.AddWithValue("$id", deviceId.ToString("N"));
        return cmd.ExecuteScalar() is long value ? value : null;
    }

    private static void ClosePeriod(SqliteConnection connection, Guid deviceId, DateTimeOffset at)
        => Execute(connection, "UPDATE status_periods SET end_ms = MAX(start_ms,$at) WHERE device_id=$id AND end_ms IS NULL",
            ("$id", deviceId.ToString("N")), ("$at", Ms(at)));

    private static void AddEvent(SqliteConnection connection, Guid id, string address, string type, DateTimeOffset at,
        string previous, string next, TimeSpan? outage, string? reason)
        => Execute(connection, """
            INSERT INTO monitoring_events(device_id,address,event_type,at_ms,previous_status,new_status,outage_duration_ms,failure_reason)
            VALUES($id,$address,$type,$at,$previous,$next,$duration,$reason)
            """, ("$id", id.ToString("N")), ("$address", address), ("$type", type), ("$at", Ms(at)),
            ("$previous", previous), ("$next", next), ("$duration", outage is null ? null : (long)outage.Value.TotalMilliseconds),
            ("$reason", reason));

    public async Task FlushAsync()
    {
        await _ready.Task;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_writes.Writer.TryWrite(new(_ => { }, completion))) throw new ObjectDisposedException(nameof(HistoryStore));
        await completion.Task;
    }

    public async Task<HistorySnapshot> ReadAsync(Guid deviceId, DateTimeOffset from, DateTimeOffset to,
        string search = "", bool includeEvents = true)
    {
        await FlushAsync();
        return await Task.Run(() => Read(deviceId, from, to, search, includeEvents));
    }

    private HistorySnapshot Read(Guid deviceId, DateTimeOffset from, DateTimeOffset to, string search, bool includeEvents)
    {
        using var connection = Open();
        var id = deviceId.ToString("N");
        var periods = new List<HistoryPeriod>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT start_ms,end_ms,status FROM status_periods WHERE device_id=$id AND start_ms<$to AND (end_ms IS NULL OR end_ms>$from) ORDER BY start_ms";
            RangeParams(cmd, id, from, to);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) periods.Add(new(Time(reader.GetInt64(0)), reader.IsDBNull(1) ? null : Time(reader.GetInt64(1)),
                Enum.Parse<DeviceStatus>(reader.GetString(2))));
        }
        PingStatistics stats;
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*),COALESCE(SUM(CASE WHEN succeeded=0 THEN 1 ELSE 0 END),0),MIN(latency_ms),MAX(latency_ms),AVG(latency_ms) FROM ping_results WHERE device_id=$id AND checked_at_ms >= $from AND checked_at_ms < $to";
            RangeParams(cmd, id, from, to);
            using var reader = cmd.ExecuteReader();
            reader.Read();
            stats = new(reader.GetInt64(0), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3), reader.IsDBNull(4) ? null : reader.GetDouble(4));
        }
        var chartPings = new List<HistoryPing>();
        var bucket = Math.Max(1L, (Ms(to) - Ms(from)) / 240);
        using (var cmd = connection.CreateCommand())
        {
            // Each plotted point is an actual ping. Choose the highest latency in each bucket to retain spikes.
            cmd.CommandText = """
                WITH ranked AS (
                  SELECT checked_at_ms,latency_ms,failure_reason,succeeded,
                    ROW_NUMBER() OVER (PARTITION BY (checked_at_ms-$from)/$bucket,succeeded ORDER BY latency_ms DESC, checked_at_ms DESC) AS rank
                  FROM ping_results WHERE device_id=$id AND checked_at_ms >= $from AND checked_at_ms < $to)
                SELECT checked_at_ms,succeeded,latency_ms,failure_reason FROM ranked WHERE rank=1 ORDER BY checked_at_ms
                """;
            RangeParams(cmd, id, from, to);
            cmd.Parameters.AddWithValue("$bucket", bucket);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) chartPings.Add(new(Time(reader.GetInt64(0)), reader.GetInt64(1) != 0,
                reader.IsDBNull(2) ? null : reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
        }
        var events = new List<HistoryEvent>();
        if (includeEvents) using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT id,device_id,address,event_type,at_ms,previous_status,new_status,outage_duration_ms,failure_reason
                FROM monitoring_events WHERE device_id=$id AND at_ms >= $from AND at_ms < $to
                  AND ($search='' OR instr(lower(event_type),lower($search))>0
                    OR instr(lower(COALESCE(failure_reason,'')),lower($search))>0
                    OR instr(lower(address),lower($search))>0
                    OR instr(lower(previous_status),lower($search))>0
                    OR instr(lower(new_status),lower($search))>0)
                ORDER BY at_ms DESC,id DESC LIMIT 500
                """;
            RangeParams(cmd, id, from, to);
            cmd.Parameters.AddWithValue("$search", search);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) events.Add(ReadEvent(reader));
        }
        return new(from, to, periods, chartPings, events, stats);
    }

    private static HistoryEvent ReadEvent(SqliteDataReader r) => new(r.GetInt64(0), Guid.ParseExact(r.GetString(1), "N"),
        r.GetString(2), r.GetString(3), Time(r.GetInt64(4)), r.GetString(5), r.GetString(6),
        r.IsDBNull(7) ? null : TimeSpan.FromMilliseconds(r.GetInt64(7)), r.IsDBNull(8) ? null : r.GetString(8));

    public async Task<HistoryEventPage> ReadEventPageAsync(Guid deviceId, DateTimeOffset from, DateTimeOffset to,
        string search, string sortBy, bool descending, int page, int pageSize = 500)
    {
        await FlushAsync();
        return await Task.Run(() =>
        {
            using var connection = Open();
            using var cmd = connection.CreateCommand();
            var column = sortBy switch
            {
                "Event" => "event_type",
                "From" => "previous_status",
                "To" => "new_status",
                "Outage" => "outage_duration_ms",
                "Details" => "failure_reason",
                _ => "at_ms"
            };
            var order = descending ? "DESC" : "ASC";
            cmd.CommandText = $"""
                SELECT id,device_id,address,event_type,at_ms,previous_status,new_status,outage_duration_ms,failure_reason
                FROM monitoring_events WHERE device_id=$id AND at_ms >= $from AND at_ms < $to
                  AND ($search='' OR instr(lower(event_type),lower($search))>0
                    OR instr(lower(COALESCE(failure_reason,'')),lower($search))>0
                    OR instr(lower(address),lower($search))>0
                    OR instr(lower(previous_status),lower($search))>0
                    OR instr(lower(new_status),lower($search))>0)
                ORDER BY {column} {order},id DESC LIMIT $limit OFFSET $offset
                """;
            RangeParams(cmd, deviceId.ToString("N"), from, to);
            cmd.Parameters.AddWithValue("$search", search);
            cmd.Parameters.AddWithValue("$limit", pageSize + 1);
            cmd.Parameters.AddWithValue("$offset", checked(Math.Max(0, page) * pageSize));
            var rows = new List<HistoryEvent>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) rows.Add(ReadEvent(reader));
            var hasMore = rows.Count > pageSize;
            if (hasMore) rows.RemoveAt(rows.Count - 1);
            return new HistoryEventPage(rows, hasMore);
        });
    }

    private static void RangeParams(SqliteCommand cmd, string id, DateTimeOffset from, DateTimeOffset to)
    {
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$from", Ms(from));
        cmd.Parameters.AddWithValue("$to", Ms(to));
    }

    public async Task<DateTimeOffset?> FirstRecordedAtAsync(Guid deviceId)
    {
        await FlushAsync();
        return await Task.Run(() =>
        {
            using var connection = Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT MIN(at_ms) FROM (
                  SELECT MIN(checked_at_ms) at_ms FROM ping_results WHERE device_id=$id
                  UNION ALL SELECT MIN(at_ms) FROM monitoring_events WHERE device_id=$id
                  UNION ALL SELECT MIN(start_ms) FROM status_periods WHERE device_id=$id)
                """;
            cmd.Parameters.AddWithValue("$id", deviceId.ToString("N"));
            return cmd.ExecuteScalar() is long value ? Time(value) : (DateTimeOffset?)null;
        });
    }

    public async Task<(DateTimeOffset? LastChecked, DateTimeOffset? LastSuccess)> LatestPingTimesAsync(Guid deviceId)
    {
        await FlushAsync();
        return await Task.Run<(DateTimeOffset?, DateTimeOffset?)>(() =>
        {
            using var connection = Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT (SELECT checked_at_ms FROM ping_results WHERE device_id=$id ORDER BY checked_at_ms DESC LIMIT 1),
                       (SELECT checked_at_ms FROM ping_results WHERE device_id=$id AND succeeded=1 ORDER BY checked_at_ms DESC LIMIT 1)
                """;
            cmd.Parameters.AddWithValue("$id", deviceId.ToString("N"));
            using var reader = cmd.ExecuteReader();
            reader.Read();
            return (reader.IsDBNull(0) ? null : Time(reader.GetInt64(0)),
                reader.IsDBNull(1) ? null : Time(reader.GetInt64(1)));
        });
    }

    public async Task ExportAsync(Guid deviceId, string name, string address, DateTimeOffset from, DateTimeOffset to,
        string kind, string path, HistorySummary summary)
    {
        await FlushAsync();
        await Task.Run(() =>
        {
            using var connection = Open();
            using var writer = new StreamWriter(path, false, new System.Text.UTF8Encoding(true));
            writer.WriteLine("Device,IP address,Range start,Range end");
            writer.WriteLine(Csv(name, address, from.ToLocalTime().ToString("O"), to.ToLocalTime().ToString("O")));
            if (kind == "Summary")
            {
                writer.WriteLine("Metric,Value");
                foreach (var item in summary.Metrics) writer.WriteLine(Csv(item.Key, item.Value));
                return;
            }
            using var cmd = connection.CreateCommand();
            RangeParams(cmd, deviceId.ToString("N"), from, to);
            if (kind == "Pings")
            {
                writer.WriteLine("Timestamp,Device ID,IP address,Success,Latency (ms),Failure reason");
                cmd.CommandText = "SELECT checked_at_ms,address,succeeded,latency_ms,failure_reason FROM ping_results WHERE device_id=$id AND checked_at_ms >= $from AND checked_at_ms < $to ORDER BY checked_at_ms";
                using var r = cmd.ExecuteReader();
                while (r.Read()) writer.WriteLine(Csv(Time(r.GetInt64(0)).ToLocalTime().ToString("O"),
                    deviceId.ToString(), r.GetString(1), r.GetInt64(2) != 0 ? "Yes" : "No",
                    r.IsDBNull(3) ? "" : r.GetInt64(3).ToString(CultureInfo.InvariantCulture),
                    r.IsDBNull(4) ? "" : r.GetString(4)));
            }
            else
            {
                writer.WriteLine("Timestamp,Event,Previous status,New status,Outage duration,Failure reason,Device ID,IP address");
                cmd.CommandText = "SELECT id,device_id,address,event_type,at_ms,previous_status,new_status,outage_duration_ms,failure_reason FROM monitoring_events WHERE device_id=$id AND at_ms >= $from AND at_ms < $to ORDER BY at_ms";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var entry = ReadEvent(r);
                    writer.WriteLine(Csv(entry.At.ToLocalTime().ToString("O"), entry.Type, entry.PreviousStatus,
                        entry.NewStatus, entry.OutageDuration?.ToString() ?? "", entry.FailureReason ?? "",
                        entry.DeviceId.ToString(), entry.Address));
                }
            }
        });
    }

    private static string Csv(params string[] values) => string.Join(",", values.Select(value => "\"" + value.Replace("\"", "\"\"") + "\""));

    public async ValueTask DisposeAsync()
    {
        _writes.Writer.TryComplete();
        await _writer;
        SqliteConnection.ClearAllPools();
    }
}
