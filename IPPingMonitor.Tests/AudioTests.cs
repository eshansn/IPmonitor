using IPPingMonitor.Core;
using IPPingMonitor.Desktop;
using NAudio.Wave;

internal static class AudioTests
{
    public static async Task RunAsync()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "audio-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var wav = Path.Combine(directory, "alert.wav");
            var longWav = Path.Combine(directory, "long-alert.wav");
            var mp3 = Path.Combine(directory, "alert.mp3");
            CreateWav(wav);
            CreateWav(longWav, 2);
            using (var reader = new WaveFileReader(wav))
                MediaFoundationEncoder.EncodeToMp3(reader, mp3);

            var settings = new MonitorSettings
            {
                OfflineSoundPath = wav,
                RecoverySoundPath = mp3,
                RecoverySoundEnabled = true,
                AlertRepeatSeconds = 1,
                VolumePercent = 70
            };
            var muted = false;
            var store = new ConfigStore(directory);
            await using var audio = new AudioService(store, () => settings, () => muted);
            audio.ValidateFile(wav);
            audio.ValidateFile(mp3);
            CheckFailure(() => audio.ValidateFile(Path.Combine(directory, "missing.wav")), "not found");
            var unsupported = Path.Combine(directory, "unsupported.txt");
            File.WriteAllText(unsupported, "not audio");
            CheckFailure(() => audio.ValidateFile(unsupported), "Unsupported");
            var corrupt = Path.Combine(directory, "corrupt.wav");
            File.WriteAllBytes(corrupt, [0x52, 0x49, 0x46, 0x46]);
            CheckFailure(() => audio.ValidateFile(corrupt), "could not be decoded");

            var saved = new AppConfig { Settings = settings };
            store.Save(saved);
            var loaded = store.Load();
            Check(loaded.Settings.OfflineSoundPath == wav && loaded.Settings.RecoverySoundPath == mp3
                  && loaded.Settings.VolumePercent == 70, "Audio paths or volume did not persist.");
            Check(File.Exists(wav) && File.Exists(mp3), "Original audio files were changed or removed.");

            Console.WriteLine($"Windows audio output devices: {WaveOut.DeviceCount}");
            var outputWarning = audio.GetOutputWarning();
            if (outputWarning is not null) Console.WriteLine($"Windows output warning: {outputWarning}");
            if (WaveOut.DeviceCount < 1)
            {
                Console.WriteLine("Real playback checks could not run: no Windows audio output device is available.");
                return;
            }

            var started = new List<AudioPlaybackEvent>();
            var completed = new List<AudioPlaybackEvent>();
            var failures = new List<string>();
            var active = 0;
            var maximumActive = 0;
            var sync = new object();
            audio.PlaybackStarted += item =>
            {
                lock (sync)
                {
                    started.Add(item);
                    active++;
                    maximumActive = Math.Max(maximumActive, active);
                }
            };
            audio.PlaybackCompleted += item =>
            {
                lock (sync)
                {
                    completed.Add(item);
                    active--;
                }
            };
            audio.PlaybackFailed += message => { lock (sync) failures.Add(message); };

            await audio.PreviewAsync(wav, false, 70);
            await audio.PreviewAsync(mp3, false, 70);
            Check(Count(completed, sync, e => e.IsPreview && e.Path == wav) == 1, "WAV preview did not complete.");
            Check(Count(completed, sync, e => e.IsPreview && e.Path == mp3) == 1, "MP3 preview did not complete.");
            await audio.PlayRecoveryAsync();
            Check(Count(completed, sync, e => !e.IsPreview && e.IncidentId is null && e.Path == mp3) == 1,
                "MP3 recovery sound did not complete.");

            var first = Guid.NewGuid();
            audio.StartIncident(first);
            await WaitForAsync(() => Count(completed, sync, e => e.IncidentId == first) >= 2, TimeSpan.FromSeconds(5));
            if (outputWarning?.Contains("muted", StringComparison.OrdinalIgnoreCase) == true)
                Check(CountFailure(failures, sync, "muted") > 0, "Muted Windows output was not reported during an alert.");
            audio.StopIncident(first);
            var firstCount = Count(started, sync, e => e.IncidentId == first);
            await Task.Delay(1300);
            Check(Count(started, sync, e => e.IncidentId == first) == firstCount, "Repeats continued after recovery.");

            settings.OfflineSoundPath = longWav;
            settings.AlertRepeatSeconds = 0;
            var interruptedIncident = Guid.NewGuid();
            audio.StartIncident(interruptedIncident);
            await WaitForAsync(() => Count(started, sync, e => e.IncidentId == interruptedIncident) >= 1,
                TimeSpan.FromSeconds(2));
            await Task.Delay(100);
            audio.StopIncident(interruptedIncident);
            await audio.PlayRecoveryAsync();
            Check(Count(completed, sync, e => e.IncidentId == interruptedIncident) == 0,
                "An offline sound continued after its incident recovered.");
            settings.OfflineSoundPath = wav;
            settings.AlertRepeatSeconds = 1;

            muted = true;
            audio.SettingsChanged();
            var mutedIncident = Guid.NewGuid();
            audio.StartIncident(mutedIncident);
            await Task.Delay(1250);
            Check(Count(started, sync, e => e.IncidentId == mutedIncident) == 0, "Muted alert played.");
            audio.StopIncident(mutedIncident);
            muted = false;
            audio.SettingsChanged();
            settings.AlertRepeatSeconds = 0;
            muted = true;
            audio.SettingsChanged();
            var resumedIncident = Guid.NewGuid();
            audio.StartIncident(resumedIncident);
            await Task.Delay(250);
            muted = false;
            audio.SettingsChanged();
            await WaitForAsync(() => Count(completed, sync, e => e.IncidentId == resumedIncident) >= 1,
                TimeSpan.FromSeconds(3));
            audio.StopIncident(resumedIncident);
            settings.AlertRepeatSeconds = 1;
            settings.SoundEnabled = false;
            var disabledIncident = Guid.NewGuid();
            audio.StartIncident(disabledIncident);
            await Task.Delay(1100);
            Check(Count(started, sync, e => e.IncidentId == disabledIncident) == 0, "Sound-disabled alert played.");
            audio.StopIncident(disabledIncident);
            settings.SoundEnabled = true;
            settings.VolumePercent = 0;
            var silentIncident = Guid.NewGuid();
            audio.StartIncident(silentIncident);
            await Task.Delay(1100);
            Check(Count(started, sync, e => e.IncidentId == silentIncident) == 0, "Zero-volume alert played.");
            audio.StopIncident(silentIncident);
            settings.VolumePercent = 70;
            var unmutedIncident = Guid.NewGuid();
            audio.StartIncident(unmutedIncident);
            await WaitForAsync(() => Count(completed, sync, e => e.IncidentId == unmutedIncident) >= 1, TimeSpan.FromSeconds(3));
            audio.StopIncident(unmutedIncident);

            settings.OfflineSoundPath = wav;
            var changedFileIncident = Guid.NewGuid();
            audio.StartIncident(changedFileIncident);
            await WaitForAsync(() => Count(completed, sync, e => e.IncidentId == changedFileIncident && e.Path == wav) >= 1,
                TimeSpan.FromSeconds(3));
            settings.OfflineSoundPath = mp3;
            audio.SettingsChanged();
            await WaitForAsync(() => Count(completed, sync, e => e.IncidentId == changedFileIncident && e.Path == mp3) >= 1,
                TimeSpan.FromSeconds(4));
            audio.StopIncident(changedFileIncident);

            settings.OfflineSoundPath = wav;
            settings.AlertRepeatSeconds = 0;
            lock (sync) { active = 0; maximumActive = 0; }
            var second = Guid.NewGuid();
            var third = Guid.NewGuid();
            audio.StartIncident(second);
            audio.StartIncident(third);
            await WaitForAsync(() => Count(completed, sync, e => e.IncidentId == second) >= 1
                && Count(completed, sync, e => e.IncidentId == third) >= 1, TimeSpan.FromSeconds(4));
            audio.StopIncident(second);
            audio.StopIncident(third);
            Check(maximumActive <= 1, "Multiple alerts overlapped at the audio output.");

            settings.OfflineSoundPath = Path.Combine(directory, "deleted.wav");
            var missingIncident = Guid.NewGuid();
            audio.StartIncident(missingIncident);
            await WaitForAsync(() => { lock (sync) return failures.Any(x => x.Contains("file not found", StringComparison.OrdinalIgnoreCase)); },
                TimeSpan.FromSeconds(3));
            audio.StopIncident(missingIncident);
            Check(File.Exists(audio.LogPath) && File.ReadAllText(audio.LogPath).Contains("Audio file not found", StringComparison.OrdinalIgnoreCase),
                "The missing-file exception was not logged.");

            Console.WriteLine("Real WAV/MP3 playback, repeats, mute, recovery cancellation, file changes, and multiple incidents passed.");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static int Count(List<AudioPlaybackEvent> items, object sync, Func<AudioPlaybackEvent, bool> predicate)
    {
        lock (sync) return items.Count(predicate);
    }

    private static int CountFailure(List<string> items, object sync, string text)
    {
        lock (sync) return items.Count(x => x.Contains(text, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline) throw new Exception("Timed out waiting for actual audio playback.");
            await Task.Delay(50);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void CheckFailure(Action action, string expectedText)
    {
        try { action(); }
        catch (AudioProblem ex) when (ex.Message.Contains(expectedText, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new Exception($"Expected audio validation failure containing '{expectedText}'.");
    }

    private static void CreateWav(string path, double seconds = 0.5)
    {
        const int sampleRate = 44100;
        const int channels = 2;
        using var writer = new WaveFileWriter(path, new WaveFormat(sampleRate, 16, channels));
        var sampleCount = (int)(sampleRate * seconds);
        var samples = new byte[sampleCount * channels * 2];
        for (var i = 0; i < sampleCount; i++)
        {
            var value = (short)(Math.Sin(2 * Math.PI * 660 * i / sampleRate) * 8000);
            for (var channel = 0; channel < channels; channel++)
            {
                var offset = (i * channels + channel) * 2;
                samples[offset] = (byte)value;
                samples[offset + 1] = (byte)(value >> 8);
            }
        }
        writer.Write(samples, 0, samples.Length);
    }
}
