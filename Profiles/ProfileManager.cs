using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;

namespace NeVZapret.Profiles;

public sealed class ProfileManager
{
    private readonly string _filePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NeVZapret", "profiles.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public ProfileStore Store { get; private set; } = new();

    public ProfileStore Load()
    {
        try
        {
            if (File.Exists(_filePath))
                Store = JsonSerializer.Deserialize<ProfileStore>(File.ReadAllText(_filePath)) ?? new();
        }
        catch
        {
            Store = new();
        }

        Store.Profiles ??= new();
        return Store;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        var temp = _filePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(Store, JsonOptions));
        File.Move(temp, _filePath, overwrite: true);
    }

    public void Upsert(LaunchProfile profile)
    {
        var existing = Store.Profiles.FirstOrDefault(p =>
            string.Equals(p.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
        if (existing is null) Store.Profiles.Add(profile);
        else
        {
            existing.BundlePath = profile.BundlePath;
            existing.Arguments = profile.Arguments;
        }
        Store.LastProfileName = profile.Name;
        Store.LastBundlePath = profile.BundlePath;
        Save();
    }

    public void Delete(string name)
    {
        Store.Profiles.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(Store.LastProfileName, name, StringComparison.OrdinalIgnoreCase))
            Store.LastProfileName = Store.Profiles.FirstOrDefault()?.Name;
        Save();
    }

    public void RememberLastState(string bundlePath, string? profileName)
    {
        Store.LastBundlePath = bundlePath;
        Store.LastProfileName = profileName;
        Save();
    }
}
