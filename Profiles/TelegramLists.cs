using System;
using System.IO;
using System.Linq;

namespace NeVZapret.Profiles;

/// <summary>
/// Добавляет Telegram в списки пака Zapret 2 (в паке Discord/YouTube Telegram не покрыт).
/// Дописывает только отсутствующие строки, помечая блок маркером. Ничего не запускает.
/// </summary>
public static class TelegramLists
{
    private const string Marker = "# NeVZapret: Telegram";
    private static readonly string[] Domains =
    {
        "telegram.org", "t.me", "telegram.me", "telegra.ph", "web.telegram.org", "core.telegram.org",
        "api.telegram.org", "telesco.pe", "cdn-telegram.org", "tdesktop.com"
    };
    private static readonly string[] Ranges =
    {
        "91.108.4.0/22", "91.108.8.0/22", "91.108.12.0/22", "91.108.16.0/22", "91.108.20.0/22",
        "91.108.56.0/22", "109.239.140.0/24", "149.154.160.0/20", "185.76.151.0/24", "95.161.64.0/20"
    };

    public static string Ensure(string? bundleDirectory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(bundleDirectory)) return "Списки Telegram: папка пака не определена.";
            var lists = Path.Combine(bundleDirectory, "lists");
            if (!Directory.Exists(lists)) return "Списки Telegram: папка lists не найдена, пропуск.";
            var a = Append(Path.Combine(lists, "list-general-user.txt"), Domains, "# Never leave this file empty\r\ndomain.example.abc\r\n");
            var b = Append(Path.Combine(lists, "ipset-all.txt"), Ranges, "203.0.113.113/32\r\n");
            return $"Списки Telegram: домены {(a ? "добавлены" : "уже есть")}, диапазоны {(b ? "добавлены" : "уже есть")}.";
        }
        catch (Exception ex) { return "Списки Telegram: " + ex.Message; }
    }

    private static bool Append(string file, string[] lines, string defaultContent)
    {
        var text = File.Exists(file) ? File.ReadAllText(file) : defaultContent;
        if (text.Contains(Marker, StringComparison.Ordinal)) return false;
        if (!text.EndsWith('\n')) text += "\r\n";
        text += Marker + "\r\n" + string.Join("\r\n", lines) + "\r\n";
        File.WriteAllText(file, text);
        return true;
    }
}
