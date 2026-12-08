using System.Text.Json;

namespace IPPingMonitor.Core;

public sealed class AppConfig
{
    public List<DeviceConfig> Devices { get; set; } = [];
    public MonitorSettings Settings { get; set; } = new();
    public bool IsMuted { get; set; }
}

public sealed class DeviceConfig
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public bool IsEnabled { get; set; } = true;
}

public sealed class MonitorSettings
{
    public int IntervalSeconds { get; set; } = 5;
    public int TimeoutMilliseconds { get; set; } = 1000;
    public int FailureThreshold { get; set; } = 3;
    public int RecoveryThreshold { get; set; } = 1;
    public int HistoryRetentionDays { get; set; } = 90;
    public bool SoundEnabled { get; set; } = true;
    public string OfflineSoundPath { get; set; } = "";
    public string RecoverySoundPath { get; set; } = "";
    public bool RecoverySoundEnabled { get; set; }
    public int AlertRepeatSeconds { get; set; }
    public int VolumePercent { get; set; } = 100;

    public MonitorSettings Copy() => (MonitorSettings)MemberwiseClone();

    public void Normalize()
    {
        IntervalSeconds = Math.Clamp(IntervalSeconds, 1, 3600);
        TimeoutMilliseconds = Math.Clamp(TimeoutMilliseconds, 100, 60000);
        FailureThreshold = Math.Clamp(FailureThreshold, 1, 20);
        RecoveryThreshold = Math.Clamp(RecoveryThreshold, 1, 20);
        if (HistoryRetentionDays is not (30 or 90 or 180 or 365)) HistoryRetentionDays = 90;
        AlertRepeatSeconds = Math.Clamp(AlertRepeatSeconds, 0, 86400);
        VolumePercent = Math.Clamp(VolumePercent, 0, 100);
        OfflineSoundPath ??= "";
        RecoverySoundPath ??= "";
    }
}

public sealed class ConfigStore
{
    public string DataDirectory { get; }
    public string ConfigPath => Path.Combine(DataDirectory, "config.json");

    public ConfigStore(string? dataDirectory = null)
    {
        DataDirectory = dataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IP Ping Monitor");
    }

    public AppConfig Load()
    {
        if (!File.Exists(ConfigPath)) return new AppConfig();
        var config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath)) ?? new AppConfig();
        config.Devices ??= [];
        config.Settings ??= new MonitorSettings();
        config.Settings.Normalize();
        config.Devices = config.Devices.Where(d => d is not null).ToList();
        foreach (var device in config.Devices.Where(d => d.Id == Guid.Empty)) device.Id = Guid.NewGuid();
        return config;
    }

    public void Save(AppConfig config)
    {
        Directory.CreateDirectory(DataDirectory);
        var temporaryPath = ConfigPath + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(config,
                new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporaryPath, ConfigPath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

}
