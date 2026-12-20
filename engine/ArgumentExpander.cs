using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace NeVZapret.Engine;

/// <summary>Expands Flowseal/Zapret BAT tokens for direct winws execution.</summary>
public static class ArgumentExpander
{
    public static string Expand(string raw, string exePath, string? bundleDirectory, out IReadOnlyList<string> unresolved)
    {
        unresolved = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(raw)) return "";

        var exeDir = Path.GetDirectoryName(Path.GetFullPath(exePath))!;
        var root = string.IsNullOrWhiteSpace(bundleDirectory) ? exeDir : Path.GetFullPath(bundleDirectory!);
        var sep = Path.DirectorySeparatorChar.ToString();
        var s = raw.Replace("\r\n", "\n");
        s = Regex.Replace(s, @"\^[ \t]*\n", " ");
        s = s.Replace('\n', ' ').Replace('\t', ' ');

        var exeMatch = Regex.Match(s, @"(?:winws2|winws)\.exe", RegexOptions.IgnoreCase);
        var firstOption = s.IndexOf("--", StringComparison.Ordinal);
        if (exeMatch.Success && (firstOption < 0 || exeMatch.Index < firstOption))
            s = s[(exeMatch.Index + exeMatch.Length)..].TrimStart('"', ' ');

        var bin = WithSeparator(exeDir);
        var lists = FindDirectory("lists", exeDir, root);
        var lua = FindLuaDirectory(exeDir, root);
        s = Replace(s, "%BIN%", bin);
        s = Replace(s, "%LISTS%", lists is null ? Path.Combine(root, "lists") + sep : WithSeparator(lists));
        if (lua is not null) s = Replace(s, "%LUA%", WithSeparator(lua));
        s = Replace(s, "%~dp0", WithSeparator(root));

        // Flowseal variables declared in BAT are resolved by the importer/discovery layer.
        // Unknown variables remain visible and block launch instead of being guessed.
        s = Environment.ExpandEnvironmentVariables(s);
        unresolved = Regex.Matches(s, @"%[A-Za-z_][A-Za-z0-9_]*%")
            .Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return Regex.Replace(s, @"\s{2,}", " ").Trim();
    }

    private static string Replace(string input, string token, string value) =>
        Regex.Replace(input, Regex.Escape(token), _ => value, RegexOptions.IgnoreCase);

    private static string WithSeparator(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
        + Path.DirectorySeparatorChar;

    private static string? FindDirectory(string name, string exeDir, string root)
    {
        var candidates = new[]
        {
            Path.Combine(root, name), Path.Combine(exeDir, name),
            Path.GetFullPath(Path.Combine(exeDir, "..", name)),
            Path.GetFullPath(Path.Combine(exeDir, "..", "..", name))
        };
        return candidates.FirstOrDefault(Directory.Exists);
    }

    private static string? FindLuaDirectory(string exeDir, string root)
    {
        var candidates = new[]
        {
            Path.Combine(root, "lua"), Path.Combine(root, "bin", "lua"),
            Path.Combine(exeDir, "lua"),
            Path.GetFullPath(Path.Combine(exeDir, "..", "lua")),
            Path.GetFullPath(Path.Combine(exeDir, "..", "..", "lua")),
            Path.Combine(root, "utils", "lua")
        };
        foreach (var dir in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Directory.Exists(dir) &&
                File.Exists(Path.Combine(dir, "wssize-compensate.lua")) &&
                File.Exists(Path.Combine(dir, "wssize-retry.lua")))
                return dir;
        }
        return null;
    }
}
