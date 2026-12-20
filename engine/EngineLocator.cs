using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NeVZapret.Models;

namespace NeVZapret.Engine;

/// <summary>
/// Находит движок в корне Windows bundle Zapret, включая структуру
/// zapret-discord-youtube 2.x: bin\winws2.exe.
/// </summary>
public static class EngineLocator
{
    private static readonly string[] ExecutableNames = { "winws2.exe", "winws.exe" };
    private static readonly string[] PreferredFolders =
    {
        "bin", "zapret-winws", "zapret", "Zapret", "win"
    };

    private const int MaxDirectoriesVisited = 500;
    private const int MaxDepth = 5;

    public static EngineDetection Inspect(string? selectedPath)
    {
        if (string.IsNullOrWhiteSpace(selectedPath))
            return Empty("Папка Zapret не выбрана.");

        string full;
        try { full = Path.GetFullPath(selectedPath); }
        catch { return Empty("Путь к папке указан некорректно."); }
        if (!Directory.Exists(full)) return Empty("Указанная папка не существует.", full);

        var exe = FindExecutable(full);
        if (exe is null)
            return Empty("Не найден winws2.exe или winws.exe. Проверьте, что выбран корень распакованного Windows bundle либо его папка bin.", full);

        var exeDir = Path.GetDirectoryName(exe)!;
        var searchDirs = new[]
        {
            exeDir, full, Path.Combine(full, "bin"),
            Path.Combine(full, "zapret-winws"),
            Path.GetFullPath(Path.Combine(exeDir, ".."))
        }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        bool Has(string file) => searchDirs.Any(d => File.Exists(Path.Combine(d, file)));
        var hasCygwin = Has("cygwin1.dll");
        var hasDll = Has("WinDivert.dll");
        var has64 = Has("WinDivert64.sys");
        var has32 = Has("WinDivert32.sys");
        var hasDriver = has64 || has32;

        var missing = new List<string>();
        if (!hasCygwin) missing.Add("cygwin1.dll");
        if (!hasDll) missing.Add("WinDivert.dll");
        if (!hasDriver) missing.Add("WinDivert64.sys / WinDivert32.sys");

        var executableName = Path.GetFileName(exe);
        var message = missing.Count == 0
            ? $"{executableName} найден; cygwin1.dll, WinDivert.dll и файл драйвера обнаружены. Фактическая загрузка драйвера проверяется отдельно."
            : $"{executableName} найден. Не обнаружены: " + string.Join(", ", missing) + ".";

        return new(exe, full, hasCygwin, hasDll, hasDriver, message);
    }

    private static string? FindExecutable(string root)
    {
        // Сначала проверяем стандартные каталоги и оба поддерживаемых имени.
        foreach (var folder in PreferredFolders)
            foreach (var name in ExecutableNames)
            {
                var candidate = Path.Combine(root, folder, name);
                if (File.Exists(candidate)) return candidate;
            }

        foreach (var name in ExecutableNames)
        {
            var direct = Path.Combine(root, name);
            if (File.Exists(direct)) return direct;
        }

        // Ограниченный поиск в ширину; недоступные каталоги пропускаются.
        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((root, 0));
        var visited = 0;
        while (queue.Count > 0 && visited < MaxDirectoriesVisited)
        {
            var (current, depth) = queue.Dequeue();
            visited++;
            try
            {
                if (depth > 0)
                    foreach (var name in ExecutableNames)
                    {
                        var candidate = Path.Combine(current, name);
                        if (File.Exists(candidate)) return candidate;
                    }

                if (depth >= MaxDepth) continue;
                foreach (var directory in Directory.EnumerateDirectories(current))
                {
                    var name = Path.GetFileName(directory);
                    if (name.StartsWith('.') || name.StartsWith('$') ||
                        name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)) continue;
                    queue.Enqueue((directory, depth + 1));
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }
        return null;
    }

    private static EngineDetection Empty(string message, string? path = null) =>
        new(null, path, false, false, false, message);
}
