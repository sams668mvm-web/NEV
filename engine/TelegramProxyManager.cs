using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace NeVZapret.Engine;

/// <summary>
/// Управление локальным MTProto-прокси tg-ws-proxy (Flowseal, MIT): TgWsProxy_windows.exe лежит в папке tg-ws-proxy рядом с приложением.
/// Прокси запускается БЕЗ прав администратора (даже если NeVZapret работает от администратора).
/// Секрет прокси создаёт и хранит сама программа (config.json); NeVZapret только читает его для ссылки tg://proxy.
/// </summary>
public static class TelegramProxyManager
{
    public const string ProcessName = "TgWsProxy_windows";
    /// <summary>SHA-256 проверенного файла TgWsProxy_windows.exe.</summary>
    public const string KnownSha256 = "859575ced24c65fadfa189bef8c75611f3f0a149633e553320434625fa84d67a";

    public static string Folder => Path.Combine(AppContext.BaseDirectory, "tg-ws-proxy");
    public static string ExePath => Path.Combine(Folder, "TgWsProxy_windows.exe");
    public static bool IsAvailable => File.Exists(ExePath);

    public static bool IsRunning
    {
        get
        {
            var list = Process.GetProcessesByName(ProcessName);
            try { return list.Length > 0; }
            finally { foreach (var p in list) p.Dispose(); }
        }
    }

    private static string[] ConfigCandidates => new[]
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TgWsProxy", "config.json"),
        Path.Combine(Folder, "TgWsProxy_data", "config.json")
    };

    /// <summary>Читает host/port/secret из config.json программы. Секрет наружу не логируется.</summary>
    public static (string Host, int Port, string Secret)? ReadConfig()
    {
        foreach (var file in ConfigCandidates.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                var host = root.TryGetProperty("host", out var h) ? h.GetString() : null;
                var port = root.TryGetProperty("port", out var p) && p.TryGetInt32(out var pi) ? pi : 1443;
                var secret = root.TryGetProperty("secret", out var s) ? s.GetString() : null;
                if (string.IsNullOrWhiteSpace(secret)) continue;
                return (string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host!, port, secret!);
            }
            catch { }
        }
        return null;
    }

    public static int Port => ReadConfig()?.Port ?? 1443;

    public static bool IsPortOpen()
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync("127.0.0.1", Port);
            return task.Wait(700) && client.Connected;
        }
        catch { return false; }
    }

    public static string? TryGetLink()
    {
        var c = ReadConfig();
        return c is null ? null : $"tg://proxy?server={c.Value.Host}&port={c.Value.Port}&secret=dd{c.Value.Secret}";
    }

    /// <summary>Запускает прокси. Возвращает текст ошибки или null.</summary>
    public static string? Start(Action<string> log)
    {
        if (!IsAvailable) return "Файл прокси не найден: " + ExePath;
        if (IsRunning) return null;
        try
        {
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ExePath))).ToLowerInvariant();
            if (hash != KnownSha256)
                log("Прокси Telegram: файл отличается от проверенного (SHA-256 " + hash + "). Убедитесь, что он скачан с официальной страницы Flowseal/tg-ws-proxy.");
        }
        catch (Exception ex) { log("Прокси Telegram: не удалось проверить файл: " + ex.Message); }

        // Первый способ: запуск с обычными правами пользователя (через runas /trustlevel).
        try
        {
            var psi = new ProcessStartInfo("runas.exe")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Folder,
                Arguments = "/trustlevel:0x20000 \"\\\"" + ExePath + "\\\"\""
            };
            using var launcher = Process.Start(psi);
            for (var i = 0; i < 20; i++) { if (IsRunning) { log("Прокси Telegram запущен (обычные права пользователя)."); return null; } Task.Delay(250).Wait(); }
        }
        catch (Exception ex) { log("Прокси Telegram: запуск с обычными правами не удался: " + ex.Message); }

        // Запасной способ: обычный запуск (унаследует права администратора).
        try
        {
            Process.Start(new ProcessStartInfo(ExePath) { UseShellExecute = false, WorkingDirectory = Folder })?.Dispose();
            log("Прокси Telegram запущен (с правами приложения; предупреждение: не понижены права).");
            return null;
        }
        catch (Exception ex) { return "Не удалось запустить прокси: " + ex.Message; }
    }

    public static void Stop()
    {
        foreach (var p in Process.GetProcessesByName(ProcessName))
        {
            try { p.Kill(); p.WaitForExit(3000); } catch { }
            p.Dispose();
        }
    }

    /// <summary>Открывает ссылку в Telegram от имени обычного пользователя (через explorer), а не администратора.</summary>
    public static void OpenInTelegram(string link)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + link + "\"") { UseShellExecute = false })?.Dispose();
    }
}
