using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace NeVZapret.Profiles;

/// <summary>Imports the winws command from a Flowseal-style .bat profile without executing the batch file.</summary>
public static class BatchProfileImporter
{
    public static string ExtractArguments(string batchPath)
    {
        if (!File.Exists(batchPath)) throw new FileNotFoundException("Файл профиля не найден.", batchPath);
        var text = File.ReadAllText(batchPath);
        if (text.IndexOf('\0') >= 0) throw new InvalidDataException("Выбранный файл не похож на текстовый BAT-профиль.");

        // Join Windows batch continuation lines before parsing commands.
        text = Regex.Replace(text.Replace("\r\n", "\n"), @"\^[ \t]*\n", " ");
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(text,
            "(?im)^\\s*set\\s+(?:\"(?<name>[A-Za-z_][A-Za-z0-9_]*)=(?<quoted>[^\"]*)\"|(?<name2>[A-Za-z_][A-Za-z0-9_]*)=(?<plain>[^\r\n]*))\\s*$"))
        {
            var name = m.Groups["name"].Success ? m.Groups["name"].Value : m.Groups["name2"].Value;
            var value = m.Groups["quoted"].Success ? m.Groups["quoted"].Value : m.Groups["plain"].Value.Trim();
            variables[name] = value;
        }

        var commandLine = text.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => Regex.IsMatch(line, @"(?:winws2|winws)\.exe", RegexOptions.IgnoreCase));
        if (string.IsNullOrWhiteSpace(commandLine))
            throw new InvalidDataException("В выбранном BAT-файле не найдена команда запуска winws.exe или winws2.exe.");

        var exe = Regex.Match(commandLine, @"(?:winws2|winws)\.exe", RegexOptions.IgnoreCase);
        var args = commandLine[(exe.Index + exe.Length)..].Trim();
        args = Regex.Replace(args, @"\s+\^\s*$", " ");

        // Resolve variables defined in the same BAT file; keep known NeVZapret tokens for its path expander.
        for (var pass = 0; pass < 8; pass++)
        {
            var changed = false;
            args = Regex.Replace(args, @"%(?<name>[A-Za-z_][A-Za-z0-9_]*)%", m =>
            {
                var name = m.Groups["name"].Value;
                if (variables.TryGetValue(name, out var value)) { changed = true; return value; }
                return m.Value;
            }, RegexOptions.IgnoreCase);
            if (!changed) break;
        }

        args = args.Trim();
        if (args.Length == 0) throw new InvalidDataException("Команда winws найдена, но параметры запуска отсутствуют.");
        return args;
    }
}
