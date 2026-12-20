using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using Microsoft.Win32;

namespace NeVZapret.Engine;

/// <summary>
/// Автозапуск интерфейса NeVZapret через Планировщик заданий с наивысшими правами.
/// Запись в ключе Run для приложения с requireAdministrator Windows молча пропускает
/// (UAC на входе в систему недоступен), поэтому нужна именно задача планировщика.
/// Движок winws.exe этим не запускается.
/// </summary>
public static class StartupManager
{
    private const string TaskName = "NeVZapret";
    private const string LegacyRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsEnabled() => RunSchtasks("/Query", "/TN", TaskName).ExitCode == 0;

    public static void SetEnabled(bool enabled)
    {
        RemoveLegacyRunValue(); // миграция с v1.1

        if (!enabled)
        {
            RunSchtasks("/Delete", "/TN", TaskName, "/F"); // если задачи нет — код ≠ 0, это нормально
            return;
        }

        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            throw new InvalidOperationException("Не удалось определить путь к исполняемому файлу NeVZapret.");

        var result = RunSchtasks("/Create", "/TN", TaskName,
            "/TR", $"\"{executable}\" --minimized",
            "/SC", "ONLOGON", "/RL", "HIGHEST", "/F");
        if (result.ExitCode != 0)
            throw new InvalidOperationException("Не удалось создать задачу автозапуска: " + result.Output);
    }

    private static void RemoveLegacyRunValue()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKey, writable: true);
            key?.DeleteValue(TaskName, throwOnMissingValue: false);
        }
        catch { /* не критично */ }
    }

    private static (int ExitCode, string Output) RunSchtasks(params string[] args)
    {
        var psi = new ProcessStartInfo("schtasks.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        try
        {
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            if (!p.WaitForExit(10000)) { try { p.Kill(); } catch { } return (-1, "schtasks не ответил за 10 секунд."); }
            return (p.ExitCode, output.Trim());
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }
}
