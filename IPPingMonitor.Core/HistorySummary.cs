namespace IPPingMonitor.Core;

public sealed record AvailabilitySlice(DateTimeOffset Start, DateTimeOffset End, DeviceStatus? Status)
{
    public TimeSpan Duration => End - Start;
}

public sealed record ChartBar(string Label, double Value, string Tooltip);

public sealed class HistorySummary
{
    public TimeSpan Online { get; init; }
    public TimeSpan Offline { get; init; }
    public TimeSpan Unknown { get; init; }
    public double? UptimePercent { get; init; }
    public double? DowntimePercent => UptimePercent is double value ? 100 - value : null;
    public double? PingFailurePercent { get; init; }
    public int Outages { get; init; }
    public TimeSpan LongestOutage { get; init; }
    public TimeSpan? MeanTimeToRecovery { get; init; }
    public PingStatistics Pings { get; init; } = new(0, 0, null, null, null);
    public IReadOnlyList<AvailabilitySlice> Timeline { get; init; } = [];
    public IReadOnlyList<ChartBar> DailyUptime { get; init; } = [];
    public IReadOnlyList<ChartBar> OutageFrequency { get; init; } = [];
    public bool HasConfirmedTime => Online + Offline > TimeSpan.Zero;

    public IReadOnlyDictionary<string, string> Metrics => new Dictionary<string, string>
    {
        ["Uptime"] = Percent(UptimePercent),
        ["Downtime"] = Percent(DowntimePercent),
        ["Total uptime"] = HasConfirmedTime ? Duration(Online) : "Insufficient data",
        ["Total downtime"] = HasConfirmedTime ? Duration(Offline) : "Insufficient data",
        ["Unmonitored / unknown"] = Duration(Unknown),
        ["Outages"] = HasConfirmedTime ? Outages.ToString() : "Insufficient data",
        ["Average response"] = Pings.Average is double average ? $"{average:0.#} ms" : "Insufficient data",
        ["Minimum response"] = Pings.Minimum is long minimum ? $"{minimum} ms" : "Insufficient data",
        ["Maximum response"] = Pings.Maximum is long maximum ? $"{maximum} ms" : "Insufficient data",
        ["Packet loss (ping failures)"] = Percent(PingFailurePercent),
        ["Longest outage"] = HasConfirmedTime ? Duration(LongestOutage) : "Insufficient data",
        ["MTTR"] = MeanTimeToRecovery is TimeSpan recovery ? Duration(recovery) : "Insufficient data"
    };

    public static string Percent(double? value) => value is double number ? $"{number:0.##}%" : "Insufficient data";
    public static string Duration(TimeSpan value)
    {
        if (value.TotalDays >= 1) return $"{(int)value.TotalDays}d {value.Hours}h {value.Minutes}m";
        if (value.TotalHours >= 1) return $"{(int)value.TotalHours}h {value.Minutes}m";
        if (value.TotalMinutes >= 1) return $"{(int)value.TotalMinutes}m {value.Seconds}s";
        return $"{Math.Max(0, (int)value.TotalSeconds)}s";
    }

    public static HistorySummary Calculate(HistorySnapshot snapshot)
    {
        var from = snapshot.From;
        var to = snapshot.To;
        if (to <= from) throw new ArgumentException("End of range must follow start.");
        var known = snapshot.Periods
            .Select(p => new AvailabilitySlice(p.Start > from ? p.Start : from,
                (p.End ?? to) < to ? p.End!.Value : to, p.Status))
            .Where(p => p.End > p.Start).OrderBy(p => p.Start).ToList();
        var timeline = new List<AvailabilitySlice>();
        var cursor = from;
        foreach (var segment in known)
        {
            if (segment.Start > cursor) timeline.Add(new(cursor, segment.Start, null));
            var start = segment.Start > cursor ? segment.Start : cursor;
            if (segment.End > start) timeline.Add(new(start, segment.End, segment.Status));
            if (segment.End > cursor) cursor = segment.End;
        }
        if (cursor < to) timeline.Add(new(cursor, to, null));
        var online = TimeSpan.FromTicks(timeline.Where(s => s.Status == DeviceStatus.Online).Sum(s => s.Duration.Ticks));
        var offline = TimeSpan.FromTicks(timeline.Where(s => s.Status == DeviceStatus.Offline).Sum(s => s.Duration.Ticks));
        var unknown = to - from - online - offline;
        var outages = timeline.Where(s => s.Status == DeviceStatus.Offline).ToArray();
        var completed = outages.Where(s => snapshot.Periods.Any(p => p.Status == DeviceStatus.Offline && p.End is not null &&
            p.End.Value <= to && p.End.Value >= s.End && p.Start <= s.Start)).ToArray();
        var confirmed = online + offline;
        return new HistorySummary
        {
            Online = online,
            Offline = offline,
            Unknown = unknown,
            UptimePercent = confirmed > TimeSpan.Zero ? 100 * online.TotalMilliseconds / confirmed.TotalMilliseconds : null,
            PingFailurePercent = snapshot.Pings.Total > 0 ? 100.0 * snapshot.Pings.Failed / snapshot.Pings.Total : null,
            Outages = outages.Length,
            LongestOutage = outages.Select(s => s.Duration).DefaultIfEmpty().Max(),
            MeanTimeToRecovery = completed.Length > 0 ? TimeSpan.FromTicks((long)completed.Average(s => s.Duration.Ticks)) : null,
            Pings = snapshot.Pings,
            Timeline = timeline,
            DailyUptime = BuildDaily(timeline, from, to),
            OutageFrequency = BuildFrequency(outages, from, to)
        };
    }

    private static IReadOnlyList<ChartBar> BuildDaily(IReadOnlyList<AvailabilitySlice> timeline, DateTimeOffset from, DateTimeOffset to)
    {
        var result = new List<ChartBar>();
        var day = from.ToLocalTime().Date;
        var last = to.ToLocalTime().Date;
        while (day <= last)
        {
            var start = new DateTimeOffset(day, TimeZoneInfo.Local.GetUtcOffset(day));
            var end = new DateTimeOffset(day.AddDays(1), TimeZoneInfo.Local.GetUtcOffset(day.AddDays(1)));
            var online = timeline.Where(s => s.Status == DeviceStatus.Online)
                .Sum(s => Math.Max(0, (Math.Min(s.End.UtcTicks, end.UtcTicks) - Math.Max(s.Start.UtcTicks, start.UtcTicks)) / (double)TimeSpan.TicksPerSecond));
            var offline = timeline.Where(s => s.Status == DeviceStatus.Offline)
                .Sum(s => Math.Max(0, (Math.Min(s.End.UtcTicks, end.UtcTicks) - Math.Max(s.Start.UtcTicks, start.UtcTicks)) / (double)TimeSpan.TicksPerSecond));
            var value = online + offline > 0 ? 100 * online / (online + offline) : double.NaN;
            result.Add(new(day.ToString("dd MMM"), value, double.IsNaN(value) ? $"{day:dd MMM yyyy}: Insufficient data" : $"{day:dd MMM yyyy}: {value:0.##}% uptime"));
            day = day.AddDays(1);
        }
        return result;
    }

    private static IReadOnlyList<ChartBar> BuildFrequency(IReadOnlyList<AvailabilitySlice> outages, DateTimeOffset from, DateTimeOffset to)
    {
        var span = to - from;
        var unit = span <= TimeSpan.FromDays(2) ? "hour" : span <= TimeSpan.FromDays(30) ? "day" : "week";
        DateTime Bucket(DateTimeOffset value)
        {
            var local = value.ToLocalTime();
            if (unit == "hour") return new DateTime(local.Year, local.Month, local.Day, local.Hour, 0, 0);
            if (unit == "day") return local.Date;
            return local.Date.AddDays(-(((int)local.DayOfWeek + 6) % 7));
        }
        var counts = outages.GroupBy(s => Bucket(s.Start)).ToDictionary(group => group.Key, group => group.Count());
        var result = new List<ChartBar>();
        var bucket = Bucket(from);
        var last = Bucket(to.AddTicks(-1));
        while (bucket <= last)
        {
            counts.TryGetValue(bucket, out var count);
            result.Add(new(unit == "hour" ? bucket.ToString("dd MMM HH:mm") : bucket.ToString("dd MMM"),
                count, $"{count} outage(s) intersecting {bucket:dd MMM yyyy HH:mm}"));
            bucket = unit == "hour" ? bucket.AddHours(1) : unit == "day" ? bucket.AddDays(1) : bucket.AddDays(7);
        }
        return result;
    }
}
