using System.Text;
using IPPingMonitor.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace IPPingMonitor.Desktop;

public sealed class AudioProblem(string message, Exception? inner = null) : Exception(message, inner);

public readonly record struct AudioPlaybackEvent(Guid? IncidentId, string Path, bool IsPreview);

public sealed class AudioService : IAsyncDisposable
{
    private sealed class Incident(CancellationTokenSource cancellation)
    {
        public CancellationTokenSource Cancellation { get; } = cancellation;
        public Task Task { get; set; } = Task.CompletedTask;
        public int ForcePlay;
    }

    private readonly ConfigStore _store;
    private readonly Func<MonitorSettings> _settings;
    private readonly Func<bool> _isMuted;
    private readonly Dictionary<Guid, Incident> _incidents = [];
    private readonly HashSet<Incident> _runningIncidents = [];
    private readonly Dictionary<string, DateTimeOffset> _reportedErrors = [];
    private readonly SemaphoreSlim _outputGate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _sync = new();
    private WaveOutEvent? _activeOutput;
    private AudioFileReader? _activeReader;
    private bool _activePreview;
    private bool _activeInterrupted;
    private bool _audioEnabled;
    private bool _disposed;

    public string LogPath => Path.Combine(_store.DataDirectory, "audio.log");
    public event Action<string>? PlaybackFailed;
    public event Action<AudioPlaybackEvent>? PlaybackStarted;
    public event Action<AudioPlaybackEvent>? PlaybackCompleted;

    public AudioService(ConfigStore store, Func<MonitorSettings> settings, Func<bool> isMuted)
    {
        _store = store;
        _settings = settings;
        _isMuted = isMuted;
        _audioEnabled = settings().SoundEnabled && !isMuted() && settings().VolumePercent > 0;
    }

    public void StartIncident(Guid deviceId)
    {
        lock (_sync)
        {
            if (_disposed || _incidents.ContainsKey(deviceId)) return;
            var incident = new Incident(CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token));
            _incidents.Add(deviceId, incident);
            _runningIncidents.Add(incident);
            incident.Task = Task.Run(() => RunIncidentAsync(deviceId, incident));
        }
    }

    public void StopIncident(Guid deviceId)
    {
        lock (_sync)
        {
            if (_incidents.Remove(deviceId, out var incident)) incident.Cancellation.Cancel();
        }
    }

    public void StopAllIncidents()
    {
        lock (_sync)
        {
            foreach (var incident in _incidents.Values) incident.Cancellation.Cancel();
            _incidents.Clear();
            if (_activeOutput is not null && !_activePreview) StopActiveOutputLocked();
        }
    }

    public void SettingsChanged()
    {
        var settings = _settings();
        lock (_sync)
        {
            var nowEnabled = settings.SoundEnabled && !_isMuted() && settings.VolumePercent > 0;
            if (nowEnabled && !_audioEnabled)
                foreach (var incident in _incidents.Values) Interlocked.Exchange(ref incident.ForcePlay, 1);
            _audioEnabled = nowEnabled;
            if (_activeOutput is not null && (_isMuted() || (!_activePreview && !settings.SoundEnabled)))
                StopActiveOutputLocked();
            else if (_activeReader is not null && !_activePreview)
                _activeReader.Volume = settings.VolumePercent / 100f;
        }
    }

    public void ValidateFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!File.Exists(path)) throw new AudioProblem($"Audio file not found: {path}");
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".wav", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
            throw new AudioProblem("Unsupported audio format. Select a WAV or MP3 file.");

        try
        {
            using var reader = new AudioFileReader(path);
            if (reader.TotalTime <= TimeSpan.Zero) throw new InvalidDataException("The audio file is empty.");
            var samples = new float[8192];
            var decoded = 0L;
            int count;
            while ((count = reader.Read(samples, 0, samples.Length)) > 0) decoded += count;
            if (decoded == 0) throw new InvalidDataException("The audio file contains no decodable samples.");
        }
        catch (Exception ex)
        {
            throw new AudioProblem($"The audio file could not be decoded and may be invalid or corrupted: {path}. {ex.Message}", ex);
        }
    }

    public async Task PreviewAsync(string path, bool recovery, int volumePercent, CancellationToken cancellationToken = default)
    {
        if (_isMuted()) throw new AudioProblem("The application is muted. Unmute it to preview sound.");
        if (volumePercent <= 0) throw new AudioProblem("Application volume is 0%. Increase it to preview sound.");
        try
        {
            ValidateFile(path);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
            await Task.Run(() => PlayOnceAsync(path, recovery, volumePercent, null, true, linked.Token), linked.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailure("Preview", path, ex);
            throw ex is AudioProblem ? ex : new AudioProblem($"Preview failed: {ex.Message}", ex);
        }
    }

    public Task PlayRecoveryAsync()
    {
        return Task.Run(async () =>
        {
            var settings = _settings().Copy();
            if (!settings.SoundEnabled || !settings.RecoverySoundEnabled || _isMuted() || settings.VolumePercent <= 0) return;
            try
            {
                ReportOutputWarning();
                await PlayOnceAsync(settings.RecoverySoundPath, true, settings.VolumePercent, null, false, _shutdown.Token);
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
            catch (Exception ex)
            {
                LogFailure("Recovery alert", settings.RecoverySoundPath, ex);
                PlaybackFailed?.Invoke($"Recovery sound failed: {ex.Message}\nSee {LogPath} for details.");
            }
        });
    }

    private async Task RunIncidentAsync(Guid id, Incident incident)
    {
        var token = incident.Cancellation.Token;
        var lastAttemptAt = DateTimeOffset.MinValue;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var settings = _settings().Copy();
                var now = DateTimeOffset.UtcNow;
                var repeat = settings.AlertRepeatSeconds;
                if (Interlocked.Exchange(ref incident.ForcePlay, 0) == 1 || lastAttemptAt == DateTimeOffset.MinValue ||
                    (repeat > 0 && now - lastAttemptAt >= TimeSpan.FromSeconds(repeat)))
                {
                    lastAttemptAt = now;
                    if (settings.SoundEnabled && !_isMuted() && settings.VolumePercent > 0)
                    {
                        try
                        {
                            ReportOutputWarning();
                            await PlayOnceAsync(settings.OfflineSoundPath, false, settings.VolumePercent, id, false, token);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                        catch (Exception ex) { ReportIncidentFailure(id, settings.OfflineSoundPath, ex); }
                    }
                }

                var remaining = repeat > 0 ? lastAttemptAt.AddSeconds(repeat) - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(1);
                var delay = remaining > TimeSpan.Zero ? TimeSpan.FromMilliseconds(Math.Min(1000, remaining.TotalMilliseconds)) : TimeSpan.FromMilliseconds(100);
                await Task.Delay(delay, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            lock (_sync)
            {
                if (_incidents.TryGetValue(id, out var current) && ReferenceEquals(current, incident))
                    _incidents.Remove(id);
                _runningIncidents.Remove(incident);
            }
            incident.Cancellation.Dispose();
        }
    }

    private async Task PlayOnceAsync(string path, bool recovery, int volumePercent, Guid? incidentId, bool preview, CancellationToken token)
    {
        await _outputGate.WaitAsync(token).ConfigureAwait(false);
        WaveOutEvent? output = null;
        AudioFileReader? reader = null;
        var playbackStarted = false;
        var stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!preview && (!_settings().SoundEnabled || _isMuted() || (recovery && !_settings().RecoverySoundEnabled))) return;
            if (volumePercent <= 0) throw new AudioProblem("Application volume is 0%. Increase it in Settings.");
            var effectivePath = string.IsNullOrWhiteSpace(path) ? EnsureDefaultWav(recovery) : path;
            if (!File.Exists(effectivePath)) throw new AudioProblem($"Audio file not found: {effectivePath}");
            var extension = Path.GetExtension(effectivePath);
            if (!extension.Equals(".wav", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
                throw new AudioProblem("Unsupported audio format. Select a WAV or MP3 file.");
            try { reader = new AudioFileReader(effectivePath) { Volume = volumePercent / 100f }; }
            catch (Exception ex) { throw new AudioProblem($"Invalid or corrupted audio file: {effectivePath}. {ex.Message}", ex); }
            if (WaveOut.DeviceCount < 1) throw new AudioProblem("No Windows audio output device is available.");
            output = new WaveOutEvent();
            output.PlaybackStopped += (_, args) => stopped.TrySetResult(args.Exception);
            try { output.Init(reader); }
            catch (Exception ex) { throw new AudioProblem($"Audio output device initialization failed: {ex.Message}", ex); }

            lock (_sync)
            {
                _activeOutput = output;
                _activeReader = reader;
                _activePreview = preview;
                _activeInterrupted = false;
            }
            using var registration = token.Register(() => { try { output.Stop(); } catch (ObjectDisposedException) { } });
            token.ThrowIfCancellationRequested();
            try { output.Play(); }
            catch (Exception ex) { throw new AudioProblem($"Audio playback could not start: {ex.Message}", ex); }
            playbackStarted = true;
            var playbackEvent = new AudioPlaybackEvent(incidentId, effectivePath, preview);
            PlaybackStarted?.Invoke(playbackEvent);
            if (token.IsCancellationRequested) output.Stop();
            var playbackError = await stopped.Task.WaitAsync(reader.TotalTime + TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (playbackError is not null)
                throw new AudioProblem($"Audio playback failed: {playbackError.Message}", playbackError);
            lock (_sync) { if (_activeInterrupted) return; }
            PlaybackCompleted?.Invoke(playbackEvent);
        }
        finally
        {
            if (output is not null)
            {
                if (playbackStarted && !stopped.Task.IsCompleted)
                {
                    try { output.Stop(); }
                    catch (Exception ex) { LogFailure("Stop", path, ex); }
                    try { await stopped.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
                    catch (TimeoutException ex) { LogFailure("Stop timeout", path, ex); }
                }
                lock (_sync)
                {
                    if (ReferenceEquals(_activeOutput, output))
                    {
                        _activeOutput = null;
                        _activeReader = null;
                        _activePreview = false;
                        _activeInterrupted = false;
                    }
                }
                output.Dispose();
            }
            reader?.Dispose();
            _outputGate.Release();
        }
    }

    private string EnsureDefaultWav(bool recovery)
    {
        Directory.CreateDirectory(_store.DataDirectory);
        var path = Path.Combine(_store.DataDirectory, recovery ? "default-recovery.wav" : "default-offline.wav");
        if (File.Exists(path)) return path;
        const int rate = 44100;
        var duration = recovery ? 0.25 : 0.45;
        var sampleCount = (int)(rate * duration);
        var data = new byte[sampleCount * 2];
        for (var i = 0; i < sampleCount; i++)
        {
            var frequency = recovery ? 880 : (i < sampleCount / 2 ? 780 : 580);
            var fade = Math.Min(1.0, Math.Min(i / 700.0, (sampleCount - i) / 700.0));
            var sample = (short)(Math.Sin(2 * Math.PI * frequency * i / rate) * 11000 * fade);
            data[i * 2] = (byte)sample;
            data[i * 2 + 1] = (byte)(sample >> 8);
        }
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + data.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
        writer.Write((short)1); writer.Write((short)1); writer.Write(rate);
        writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(data.Length); writer.Write(data);
        return path;
    }

    public string? GetOutputWarning()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (device.AudioEndpointVolume.Mute) return "Windows output is muted. Unmute the output device to hear alerts.";
            if (device.AudioEndpointVolume.MasterVolumeLevelScalar <= 0.001f)
                return "Windows output volume is 0%. Increase it to hear alerts.";
        }
        catch (Exception ex)
        {
            LogFailure("Check Windows output volume", "", ex);
            return $"Windows output volume could not be checked: {ex.Message}";
        }
        return null;
    }

    private void ReportIncidentFailure(Guid id, string path, Exception ex)
    {
        var key = $"{path}:{ex.GetType().FullName}:{ex.Message}";
        lock (_sync)
        {
            if (_reportedErrors.TryGetValue(key, out var last) && DateTimeOffset.UtcNow - last < TimeSpan.FromMinutes(1)) return;
            _reportedErrors[key] = DateTimeOffset.UtcNow;
        }
        LogFailure($"Offline alert for {id}", path, ex);
        var outputWarning = GetOutputWarning();
        PlaybackFailed?.Invoke($"Audio alert failed: {ex.Message}"
            + (outputWarning is null ? "" : $"\n{outputWarning}")
            + $"\nSee {LogPath} for details.");
    }

    private void ReportOutputWarning()
    {
        var warning = GetOutputWarning();
        if (warning is null || warning.StartsWith("Windows output volume could not", StringComparison.Ordinal)) return;
        var key = $"output:{warning}";
        lock (_sync)
        {
            if (_reportedErrors.TryGetValue(key, out var last) && DateTimeOffset.UtcNow - last < TimeSpan.FromMinutes(1)) return;
            _reportedErrors[key] = DateTimeOffset.UtcNow;
        }
        LogFailure("Windows output warning", "", new InvalidOperationException(warning));
        PlaybackFailed?.Invoke($"Audio alerts may be silent. {warning}\nSee {LogPath} for details.");
    }

    public void LogFailure(string operation, string path, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(_store.DataDirectory);
            File.AppendAllText(LogPath, $"[{DateTimeOffset.Now:O}] {operation}; path='{path}'\n{ex}\n");
        }
        catch (Exception) { /* Logging must not crash monitoring; the original error is still shown. */ }
    }

    private void StopActiveOutputLocked()
    {
        try
        {
            if (_activeOutput is null) return;
            _activeInterrupted = true;
            _activeOutput.Stop();
        }
        catch (Exception ex) { LogFailure("Stop active playback", "", ex); }
    }

    public async ValueTask DisposeAsync()
    {
        Task[] tasks;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            tasks = _runningIncidents.Select(i => i.Task).ToArray();
        }
        StopAllIncidents();
        _shutdown.Cancel();
        await Task.WhenAll(tasks).ConfigureAwait(false);
        await _outputGate.WaitAsync().ConfigureAwait(false);
        _outputGate.Release();
        _shutdown.Dispose();
        _outputGate.Dispose();
    }
}
