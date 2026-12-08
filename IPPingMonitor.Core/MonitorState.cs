namespace IPPingMonitor.Core;

public enum DeviceStatus { Checking, Online, Offline, Paused }
public enum StatusChange { None, BecameOffline, Recovered }

public sealed class MonitorState
{
    public DeviceStatus Status { get; private set; } = DeviceStatus.Checking;
    public int ConsecutiveFailures { get; private set; }
    public int ConsecutiveSuccesses { get; private set; }
    public long? ResponseMilliseconds { get; private set; }
    public DateTimeOffset? LastChecked { get; private set; }
    public DateTimeOffset? LastSuccessfulResponse { get; private set; }
    public DateTimeOffset? StatusSince { get; private set; }

    public StatusChange Record(bool succeeded, long? elapsedMilliseconds, DateTimeOffset checkedAt, int failureThreshold, int recoveryThreshold = 1)
    {
        LastChecked = checkedAt;
        if (succeeded)
        {
            var recovered = Status == DeviceStatus.Offline;
            ConsecutiveSuccesses++;
            ConsecutiveFailures = 0;
            ResponseMilliseconds = elapsedMilliseconds;
            LastSuccessfulResponse = checkedAt;
            if (recovered && ConsecutiveSuccesses < Math.Max(1, recoveryThreshold)) return StatusChange.None;
            Status = DeviceStatus.Online;
            if (recovered || StatusSince is null) StatusSince = checkedAt;
            return recovered ? StatusChange.Recovered : StatusChange.None;
        }

        ResponseMilliseconds = null;
        ConsecutiveSuccesses = 0;
        ConsecutiveFailures++;
        if (ConsecutiveFailures < Math.Max(1, failureThreshold) || Status == DeviceStatus.Offline)
            return StatusChange.None;

        Status = DeviceStatus.Offline;
        StatusSince = checkedAt;
        return StatusChange.BecameOffline;
    }

    public void Reset(bool enabled)
    {
        Status = enabled ? DeviceStatus.Checking : DeviceStatus.Paused;
        ConsecutiveFailures = 0;
        ConsecutiveSuccesses = 0;
        ResponseMilliseconds = null;
        StatusSince = null;
    }
}
