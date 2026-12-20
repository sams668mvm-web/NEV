using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace NeVZapret.Profiles;

public sealed class LaunchProfile
{
    public string Name { get; set; } = "Основной";
    public string BundlePath { get; set; } = "";
    public string Arguments { get; set; } = "";
}

public sealed class ProfileStore
{
    public string? LastProfileName { get; set; }
    public string LastBundlePath { get; set; } = "";
    public bool TelegramProxyAutoStart { get; set; } = true;
    public List<LaunchProfile> Profiles { get; set; } = new();
}
