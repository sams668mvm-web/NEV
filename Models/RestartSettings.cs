using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;

namespace NeVZapret.Models;

public sealed class RestartSettings
{
    public bool AutoRestartEnabled { get; set; } = false;
    public int MaxAttempts { get; set; } = 3;
    public int DelaySeconds { get; set; } = 10;
}

public sealed class RestartSettingsManager
{
    private readonly string _path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeVZapret", "settings.json");
    public RestartSettings Settings { get; private set; } = new();
    public RestartSettings Load()
    {
        try { if (File.Exists(_path)) Settings = JsonSerializer.Deserialize<RestartSettings>(File.ReadAllText(_path)) ?? new(); } catch { Settings = new(); }
        Settings.MaxAttempts = Math.Clamp(Settings.MaxAttempts, 1, 5);
        Settings.DelaySeconds = Math.Clamp(Settings.DelaySeconds, 5, 60);
        return Settings;
    }
    public void Save(RestartSettings settings)
    {
        settings.MaxAttempts = Math.Clamp(settings.MaxAttempts, 1, 5);
        settings.DelaySeconds = Math.Clamp(settings.DelaySeconds, 5, 60);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, _path, true);
        Settings = settings;
    }
}
