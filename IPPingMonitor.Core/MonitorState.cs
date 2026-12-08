namespace IPPingMonitor.Core;

public enum DeviceStatus { Checking, Online, Offline, Paused }
public enum StatusChange { None, BecameOffline, Recovered }

public sealed class MonitorState
{
    public DeviceStatus Status { get; private set; } = DeviceStatus.Checking;
    public int ConsecutiveFailures { get; private set; }
    public long? ResponseMilliseconds { get; private set; }
    public DateTimeOffset? LastChecked { get; private set; }
    public DateTimeOffset? LastSuccessfulResponse { get; private set; }

    public StatusChange Record(bool succeeded, long? elapsedMilliseconds, DateTimeOffset checkedAt, int failureThreshold)
    {
        LastChecked = checkedAt;
        if (succeeded)
        {
            var recovered = Status == DeviceStatus.Offline;
            Status = DeviceStatus.Online;
            ConsecutiveFailures = 0;
            ResponseMilliseconds = elapsedMilliseconds;
            LastSuccessfulResponse = checkedAt;
            return recovered ? StatusChange.Recovered : StatusChange.None;
        }

        ResponseMilliseconds = null;
        ConsecutiveFailures++;
        if (ConsecutiveFailures < Math.Max(1, failureThreshold) || Status == DeviceStatus.Offline)
            return StatusChange.None;

        Status = DeviceStatus.Offline;
        return StatusChange.BecameOffline;
    }

    public void Reset(bool enabled)
    {
        Status = enabled ? DeviceStatus.Checking : DeviceStatus.Paused;
        ConsecutiveFailures = 0;
        ResponseMilliseconds = null;
    }
}
