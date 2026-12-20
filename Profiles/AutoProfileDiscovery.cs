using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NeVZapret.Engine;

namespace NeVZapret.Profiles;

public sealed record AutoProfileCandidate(string Name, string FilePath, string Arguments, int Score);
public sealed record AutoProfileSearchResult(AutoProfileCandidate? Best, int BatchFilesFound, int ProfilesParsed, int ProfilesRejected, string Details, IReadOnlyList<AutoProfileCandidate>? All = null);

/// <summary>Searches the selected Zapret root recursively. BAT files are read, never executed.</summary>
public static class AutoProfileDiscovery
{
    private const int MaxDirectories = 3000;
    private const int MaxDepth = 10;
    private const int MaxReasonsShown = 8;
    private static readonly TimeSpan TimeBudget = TimeSpan.FromSeconds(5);
    private const long MaxBatchFileSize = 1024 * 1024;
    private static readonly string[] ExcludedNameParts =
        { "install", "uninstall", "service", "blockcheck", "reset", "update", "ipset", "task", "kill", "stop", "remove", "delete" };
    private static readonly string[] ExcludedDirectories =
        { ".git", ".vs", "packages", "obj", "$RECYCLE.BIN", "System Volume Information" };
    private static readonly Regex SetRegex =
        new(@"^[\s(]*set\s+(?:""?)([A-Za-z_][A-Za-z0-9_]*)=(.*)$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex ContinuationRegex = new(@"\^\s*\r?\n", RegexOptions.Compiled);

    public static AutoProfileSearchResult Search(string selectedRoot, string executablePath, string? bundleDirectory)
    {
        if (string.IsNullOrWhiteSpace(selectedRoot) || !Directory.Exists(selectedRoot))
            return new(null, 0, 0, 0, "Выбранная корневая папка недоступна.");

        var root = Path.GetFullPath(selectedRoot);
        var queue = new Queue<(string Path, int Depth)>();
        var candidates = new List<AutoProfileCandidate>();
        var reasons = new List<string>();
        var clock = Stopwatch.StartNew();
        queue.Enqueue((root, 0));
        var visited = 0; var found = 0; var parsed = 0; var rejected = 0; var errors = 0; var timedOut = false;

        void Reject(string file, string reason)
        {
            rejected++;
            if (reasons.Count < MaxReasonsShown) reasons.Add($" • {Path.GetFileName(file)}: {reason}");
        }

        while (queue.Count > 0 && visited < MaxDirectories)
        {
            if (clock.Elapsed > TimeBudget) { timedOut = true; break; }
            var (directory, depth) = queue.Dequeue();
            visited++;
            try
            {
                foreach (var file in Directory.EnumerateFiles(directory, "*.bat", SearchOption.TopDirectoryOnly))
                {
                    found++;
                    try
                    {
                        var info = new FileInfo(file);
                        var name = Path.GetFileNameWithoutExtension(file);
                        if (info.Length == 0 || info.Length > MaxBatchFileSize) { Reject(file, "пустой или слишком большой файл"); continue; }
                        var bad = ExcludedNameParts.FirstOrDefault(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));
                        if (bad is not null) { Reject(file, $"служебный файл (в имени «{bad}»)"); continue; }

                        var raw = ExtractWinwsArguments(file);
                        if (string.IsNullOrWhiteSpace(raw)) raw = BatchProfileImporter.ExtractArguments(file);
                        if (string.IsNullOrWhiteSpace(raw)) { Reject(file, "не найдена команда winws.exe / winws2.exe"); continue; }

                        var batDirectory = Path.GetDirectoryName(Path.GetFullPath(file))!;
                        var expanded = ArgumentExpander.Expand(raw, executablePath, batDirectory, out var unresolved);

                        // Fallback: variables defined inside the BAT itself (set "NAME=value").
                        if (unresolved.Count > 0)
                        {
                            var vars = ReadSetVariables(file, root);
                            for (var pass = 0; pass < 3 && unresolved.Count > 0 && vars.Count > 0; pass++)
                            {
                                var substituted = raw;
                                var changed = false;
                                foreach (var u in unresolved)
                                {
                                    var key = u.Trim('%');
                                    if (!vars.TryGetValue(key, out var value)) continue;
                                    var next = Regex.Replace(substituted, "%" + Regex.Escape(key) + "%",
                                        value.Replace("$", "$$"), RegexOptions.IgnoreCase);
                                    if (next != substituted) { substituted = next; changed = true; }
                                }
                                if (!changed) break;
                                raw = substituted;
                                expanded = ArgumentExpander.Expand(raw, executablePath, batDirectory, out unresolved);
                            }
                        }

                        if (unresolved.Count > 0) { Reject(file, "неизвестные переменные: " + string.Join(", ", unresolved.Take(4))); continue; }
                        if (string.IsNullOrWhiteSpace(expanded)) { Reject(file, "после подстановки аргументы пусты"); continue; }
                        if (!expanded.Contains("--wf-", StringComparison.OrdinalIgnoreCase)) { Reject(file, "нет параметров --wf-* (не профиль обхода)"); continue; }

                        parsed++;
                        candidates.Add(new(name, file, expanded, Score(name)));
                    }
                    catch (Exception ex) { Reject(file, "ошибка чтения: " + ex.Message); }
                }

                if (depth >= MaxDepth) continue;
                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    var childName = Path.GetFileName(child);
                    if (ExcludedDirectories.Contains(childName, StringComparer.OrdinalIgnoreCase) ||
                        childName.StartsWith(".", StringComparison.Ordinal)) continue;
                    queue.Enqueue((child, depth + 1));
                }
            }
            catch (UnauthorizedAccessException) { errors++; }
            catch (IOException) { errors++; }
        }

        var best = candidates.OrderByDescending(c => c.Score)
            .ThenBy(c => c.FilePath, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        if (best is not null) EnsureUserLists(Path.GetDirectoryName(Path.GetFullPath(best.FilePath))!);
        var limit = timedOut ? " Поиск остановлен по таймауту (5 с)." : queue.Count > 0 ? " Достигнут лимит обхода каталогов." : "";
        var details = $"Корень: {root}. Каталогов проверено: {visited}. BAT найдено: {found}. " +
            $"Профилей распознано: {parsed}. Пропущено: {rejected}. Ошибок доступа: {errors}." +
            (best is null ? " Подходящий профиль не распознан." : $" Выбран: {Path.GetFileName(best.FilePath)}.") + limit;
        if (reasons.Count > 0) details += "\nПричины пропуска:\n" + string.Join("\n", reasons);
        var ordered = candidates.OrderByDescending(c => c.Score).ThenBy(c => c.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
        return new(best, found, parsed, rejected, details, ordered);
    }

    public static AutoProfileCandidate? FindBest(string root, string executablePath, string bundleDirectory) =>
        Search(root, executablePath, bundleDirectory).Best;

    /// <summary>Creates the *-user.txt lists that service.bat (load_user_lists) would create; the engine fails without them.</summary>
    private static void EnsureUserLists(string directory)
    {
        try
        {
            var lists = Path.Combine(directory, "lists");
            if (!Directory.Exists(lists)) return;
            void Make(string name, string content)
            {
                var f = Path.Combine(lists, name);
                if (!File.Exists(f)) File.WriteAllText(f, content);
            }
            Make("ipset-exclude-user.txt", "203.0.113.113/32\r\n");
            Make("list-general-user.txt", "# Never leave this file empty\r\ndomain.example.abc\r\n");
            Make("list-exclude-user.txt", "domain.example.abc\r\n");
        }
        catch { }
    }

    private static readonly Regex WinwsExeRegex = new(@"winws2?\.exe""?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Reads the winws command exactly like service.bat does: starts at the "start ... winws2.exe" line,
    /// joins "^" continuation lines and ignores blank lines (as "for /f" does). The BAT is not executed.
    /// </summary>
    private static string? ExtractWinwsArguments(string file)
    {
        try
        {
            var parts = new List<string>();
            var capturing = false;
            foreach (var rawLine in File.ReadAllLines(file))
            {
                var line = rawLine.Trim();
                if (line.Length == 0) continue;
                if (!capturing)
                {
                    if (!line.StartsWith("start ", StringComparison.OrdinalIgnoreCase)) continue;
                    var m = WinwsExeRegex.Match(line);
                    if (!m.Success) continue;
                    line = line[(m.Index + m.Length)..].Trim();
                    capturing = true;
                }
                var more = line.EndsWith('^');
                if (more) line = line[..^1].TrimEnd();
                if (line.Length > 0) parts.Add(line);
                if (!more) break;
            }
            return capturing && parts.Count > 0 ? string.Join(" ", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Variables that zapret2 packs set at run time through "call service.bat load_youtube_ws".
    /// The BAT is never executed, so the same defaults are reproduced here (mode from utils\youtube_ws.enabled, default ws-disorder).
    /// </summary>
    private static Dictionary<string, string> BuiltinVariables(string file, string root)
    {
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Game filter disabled = port 12 (same defaults as service.bat).
            ["GameFilter"] = "12", ["GameFilterTCP"] = "12", ["GameFilterUDP"] = "12",
        };
        // Game Filter: service.bat использует 12 как заглушку, если фильтр выключен.
        var gameTcp = "12";
        var gameUdp = "12";
        try
        {
            foreach (var dir in new[] { Path.GetDirectoryName(Path.GetFullPath(file))!, root })
            {
                var gameFile = Path.Combine(dir, "utils", "game_filter.enabled");
                if (!File.Exists(gameFile)) continue;
                var config = File.ReadAllText(gameFile);
                var gm = Regex.Match(config, @"^\s*mode\s*=\s*(all|tcp|udp|disabled)\s*$",
                    RegexOptions.IgnoreCase | RegexOptions.Multiline);
                var gameMode = gm.Success ? gm.Groups[1].Value.ToLowerInvariant() : "disabled";
                var tcpMatch = Regex.Match(config, @"^\s*tcp\s*=\s*([0-9,\- ]+)\s*$",
                    RegexOptions.IgnoreCase | RegexOptions.Multiline);
                var udpMatch = Regex.Match(config, @"^\s*udp\s*=\s*([0-9,\- ]+)\s*$",
                    RegexOptions.IgnoreCase | RegexOptions.Multiline);
                var tcp = tcpMatch.Success ? tcpMatch.Groups[1].Value.Trim() : "1024-65535";
                var udp = udpMatch.Success ? udpMatch.Groups[1].Value.Trim() : "1024-65535";
                bool ValidPorts(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .All(part =>
                    {
                        var p = part.Trim().Split('-', StringSplitOptions.TrimEntries);
                        return p.Length == 1
                            ? int.TryParse(p[0], out var n) && n >= 1 && n <= 65535
                            : p.Length == 2 && int.TryParse(p[0], out var a) && int.TryParse(p[1], out var b)
                              && a >= 1 && b <= 65535 && a <= b;
                    });
                if (!ValidPorts(tcp)) tcp = "1024-65535";
                if (!ValidPorts(udp)) udp = "1024-65535";
                if (gameMode == "all") { gameTcp = tcp; gameUdp = udp; }
                else if (gameMode == "tcp") gameTcp = tcp;
                else if (gameMode == "udp") gameUdp = udp;
                break;
            }
        }
        catch { gameTcp = "12"; gameUdp = "12"; }
        vars["GameFilter"] = gameTcp == "12" && gameUdp == "12" ? "12" : gameTcp;
        vars["GameFilterTCP"] = gameTcp;
        vars["GameFilterUDP"] = gameUdp;

        var mode = "ws-disorder";
        try
        {
            foreach (var dir in new[] { Path.GetDirectoryName(Path.GetFullPath(file))!, root })
            {
                var f = Path.Combine(dir, "utils", "youtube_ws.enabled");
                if (!File.Exists(f)) continue;
                var m = Regex.Match(File.ReadAllText(f), @"^\s*mode=([a-z][a-z0-9-]*)\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                if (m.Success) mode = m.Groups[1].Value.ToLowerInvariant();
                break;
            }
        }
        catch { }

        if (mode == "disabled")
        {
            vars["YoutubeWSOptions"] = "";
            vars["YoutubeWSProfile"] = "";
            return vars;
        }

        var actions = mode switch
        {
            "ws-fake" => "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero",
            "ws-disorder2" => "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero",
            _ => "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero",
        };
        var options = "--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"%LUA%wssize-compensate.lua\" --lua-init=@\"%LUA%wssize-retry.lua\"";
        if (mode == "ws-fake") options += " --blob=gz:0x00000000";
        vars["YoutubeWSOptions"] = options;
        vars["YoutubeWSProfile"] = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 " +
            "--lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 " +
            "--payload=tls_client_hello " + actions + " --new";
        return vars;
    }

    private static Dictionary<string, string> ReadSetVariables(string file, string root)
    {
        var result = BuiltinVariables(file, root);
        try
        {
            // Join "^" line continuations so multi-line set values are read whole.
            var text = ContinuationRegex.Replace(File.ReadAllText(file), " ");
            foreach (Match m in SetRegex.Matches(text))
            {
                var key = m.Groups[1].Value;
                var value = m.Groups[2].Value.Trim().TrimEnd(')').Trim();
                if (value.EndsWith('"')) value = value[..^1];
                value = value.Trim();
                result[key] = value;
            }
        }
        catch { }
        return result;
    }

    private static int Score(string name)
    {
        var s = name.ToLowerInvariant();
        var score = 0;
        if (s.Contains("general")) score += 100;
        if (s.Contains("alt")) score += 25;
        if (s.Contains("recommended") || s.Contains("default")) score += 15;
        if (s.Contains("discord")) score += 5;
        if (s.Contains("youtube")) score += 2;
        return score;
    }
}
