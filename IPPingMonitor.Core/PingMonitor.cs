using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;

namespace IPPingMonitor.Core;

public readonly record struct PingResult(Guid DeviceId, string Address, bool Succeeded, long? ElapsedMilliseconds, DateTimeOffset CheckedAt);

public interface IPingProbe
{
    Task<(bool Succeeded, long? ElapsedMilliseconds)> PingAsync(string address, int timeoutMilliseconds, CancellationToken cancellationToken);
}

public sealed class SystemPingProbe : IPingProbe
{
    public async Task<(bool Succeeded, long? ElapsedMilliseconds)> PingAsync(string address, int timeoutMilliseconds, CancellationToken cancellationToken)
    {
        if (!IPAddress.TryParse(address, out var ip)) return (false, null);
        using var ping = new Ping();
        try
        {
            var reply = await ping.SendPingAsync(ip, timeoutMilliseconds).WaitAsync(cancellationToken);
            return reply.Status == IPStatus.Success ? (true, reply.RoundtripTime) : (false, null);
        }
        catch (PingException) { return (false, null); }
        catch (System.Net.Sockets.SocketException) { return (false, null); }
    }
}

public sealed class PingMonitor : IAsyncDisposable
{
    private readonly Func<IReadOnlyList<DeviceConfig>> _devices;
    private readonly Func<MonitorSettings> _settings;
    private readonly IPingProbe _probe;
    private readonly SemaphoreSlim _concurrency = new(16);
    private CancellationTokenSource? _cancellation;
    private Task? _runTask;

    public event Action<PingResult>? PingCompleted;
    public bool IsRunning => _runTask is { IsCompleted: false };

    public PingMonitor(Func<IReadOnlyList<DeviceConfig>> devices, Func<MonitorSettings> settings, IPingProbe? probe = null)
    {
        _devices = devices;
        _settings = settings;
        _probe = probe ?? new SystemPingProbe();
    }

    public void Start()
    {
        if (IsRunning) return;
        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();
        _runTask = RunAsync(_cancellation.Token);
    }

    public async Task StopAsync()
    {
        if (_cancellation is null) return;
        _cancellation.Cancel();
        if (_runTask is not null)
        {
            try { await _runTask; }
            catch (OperationCanceledException) { }
        }
        _cancellation.Dispose();
        _cancellation = null;
        _runTask = null;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var cycle = Stopwatch.StartNew();
            var settings = _settings().Copy();
            settings.Normalize();
            var devices = _devices().Where(d => d.IsEnabled).ToArray();
            await Task.WhenAll(devices.Select(d => CheckAsync(d, settings.TimeoutMilliseconds, cancellationToken)));
            var delay = TimeSpan.FromSeconds(settings.IntervalSeconds) - cycle.Elapsed;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellationToken);
        }
    }

    private async Task CheckAsync(DeviceConfig device, int timeout, CancellationToken cancellationToken)
    {
        await _concurrency.WaitAsync(cancellationToken);
        var address = device.Address;
        try
        {
            (bool succeeded, long? elapsed) response;
            try { response = await _probe.PingAsync(address, timeout, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
            catch (Exception) { response = (false, null); }
            if (!cancellationToken.IsCancellationRequested)
                PingCompleted?.Invoke(new PingResult(device.Id, address, response.succeeded, response.elapsed, DateTimeOffset.Now));
        }
        finally { _concurrency.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _concurrency.Dispose();
    }
}
