using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using NeVZapret.Engine;
using NeVZapret.Models;

namespace NeVZapret.Diagnostics;

public enum EngineIssueSeverity { Information, Warning, Error }

public sealed record EngineIssue(
    EngineIssueSeverity Severity,
    string Code,
    string Title,
    string Explanation,
    string SuggestedAction);

/// <summary>Converts known Windows/process failures into actionable, non-speculative guidance.</summary>
public static class EngineErrorAnalyzer
{
    public static EngineIssue AnalyzeException(Exception exception)
    {
        if (exception is Win32Exception win32)
        {
            return win32.NativeErrorCode switch
            {
                2 or 3 => Issue("WIN32_PATH_NOT_FOUND", "Не найден файл или путь",
                    "Windows не смогла найти исполняемый файл или один из указанных путей.",
                    "Повторно выберите корневую папку Windows Bundle Zapret и проверьте расположение winws2.exe или winws.exe."),
                5 => Issue("WIN32_ACCESS_DENIED", "Доступ запрещён",
                    "Windows отказала в доступе к операции запуска или системному ресурсу.",
                    "Проверьте права администратора, защитное ПО и журнал Windows. Не отключайте защиту целиком."),
                126 => Issue("WIN32_MODULE_NOT_FOUND", "Не найдена зависимость",
                    "Windows не смогла загрузить один из необходимых модулей.",
                    "Проверьте комплектность Windows Bundle: cygwin1.dll, WinDivert.dll и соответствие разрядности."),
                193 => Issue("WIN32_BAD_EXE_FORMAT", "Неподходящий формат EXE",
                    "Файл winws2.exe или winws.exe повреждён либо имеет неподдерживаемый формат.",
                    "Заново распакуйте официальный Windows Bundle в отдельную папку и выберите его заново."),
                577 => Issue("WIN32_INVALID_IMAGE_HASH", "Windows заблокировала драйвер",
                    "Проверка подписи или целостности драйвера завершилась отказом.",
                    "Используйте доверенную совместимую сборку. Проверьте Безопасность Windows и журнал Code Integrity."),
                1223 => Issue("UAC_CANCELLED", "Запуск отменён пользователем",
                    "В запросе контроля учётных записей Windows было выбрано «Нет» или окно закрыто.",
                    "Если запуск ожидаемый, повторите его и подтвердите запрос UAC."),
                _ => Issue("WIN32_" + win32.NativeErrorCode, "Ошибка Windows при запуске",
                    $"Windows вернула код {win32.NativeErrorCode}: {win32.Message}",
                    "Сохраните код ошибки и проверьте системный журнал Windows. Не меняйте параметры безопасности наугад.")
            };
        }

        if (exception is FileNotFoundException)
            return Issue("FILE_NOT_FOUND", "Не найден winws2.exe или winws.exe", exception.Message,
                "Выберите папку распакованного Windows Bundle Zapret, содержащую winws2.exe или winws.exe.");
        if (exception is UnauthorizedAccessException)
            return Issue("ACCESS_DENIED", "Недостаточно прав", exception.Message,
                "Проверьте права доступа к папке и запуск приложения. Не запускайте неизвестные файлы от администратора.");
        if (exception is InvalidOperationException)
            return Issue("INVALID_CONFIGURATION", "Проверьте настройки запуска", exception.Message,
                "Проверьте выбранный профиль и аргументы. Используйте параметры только из доверенной конфигурации.");

        return Issue("UNEXPECTED_" + exception.GetType().Name.ToUpperInvariant(), "Непредвиденная ошибка",
            exception.Message, "Сохраните журнал NeVZapret и передайте его для анализа.");
    }

    public static EngineIssue AnalyzeExitCode(int exitCode)
    {
        if (exitCode == 0)
            return new(EngineIssueSeverity.Information, "EXIT_0", "Движок завершился без кода ошибки",
                "Процесс winws2.exe или winws.exe завершился с кодом 0. Это не подтверждает, что фильтрация трафика работала всё время.",
                "Если вы не останавливали движок, проверьте выбранный профиль и журнал запуска.");

        return Issue("WINWS_EXIT_" + exitCode, "Движок завершился с ошибкой",
            $"winws2.exe или winws.exe завершился с кодом {exitCode}. Сам по себе код не позволяет надёжно определить причину.",
            "Проверьте синтаксис аргументов, комплектность Windows Bundle, права доступа и события Code Integrity. Сверьте параметры с документацией используемой версии Zapret.");
    }

    public static IReadOnlyList<EngineIssue> AnalyzeDetection(EngineDetection? detection, string arguments)
    {
        var issues = new List<EngineIssue>();
        if (detection?.ExecutablePath is null)
            issues.Add(Issue("ENGINE_NOT_FOUND", "Не найден движок",
                detection?.Message ?? "Папка Zapret ещё не выбрана.",
                "Выберите корневую папку Windows Bundle. Сначала проверяются bin и стандартные каталоги, затем ограниченный резервный поиск."));
        else
        {
            if (!detection.HasCygwinDll)
                issues.Add(Issue("CYGWIN_MISSING", "Отсутствует cygwin1.dll",
                    "Не найдена библиотека cygwin1.dll в каталогах, проверяемых приложением.",
                    "Проверьте, что извлечён весь Windows Bundle и библиотека находится рядом с winws2.exe или winws.exe или в ожидаемом каталоге."));
            if (!detection.HasWinDivertDll || !detection.HasWinDivertDriver)
                issues.Add(Issue("WINDIVERT_FILES_MISSING", "Комплект WinDivert неполный",
                    $"WinDivert.dll: {(detection.HasWinDivertDll ? "найдена" : "не найдена")}; файлы драйвера: {(detection.HasWinDivertDriver ? "найдены" : "не найдены")}.",
                    "Проверьте целостность и совместимость Windows Bundle. Наличие файлов не означает, что драйвер загружен."));
        }

        if (string.IsNullOrWhiteSpace(arguments))
            issues.Add(Issue("ARGS_EMPTY", "Не заданы аргументы запуска",
                "Поле аргументов пустое.",
                "Выберите сохранённый профиль или добавьте проверенные аргументы для вашей версии Zapret."));
        else if (!arguments.Contains("--ipset", StringComparison.OrdinalIgnoreCase))
            issues.Add(new(EngineIssueSeverity.Information, "ARGS_NO_IPSET", "В аргументах нет --ipset",
                "Telegram Desktop общается по MTProto без SNI в TLS, поэтому фильтр только по --hostlist может не затрагивать его трафик. Это предположение, а не гарантия: зависит от вашей сети и версии Zapret.",
                "Если цель — Telegram Desktop, добавьте блок с --ipset и диапазонами Telegram (шаблон: Templates\\telegram-ipset.txt и telegram-profile-example.txt). Для остальных профилей это сообщение можно игнорировать."));

        return issues;
    }

    private static EngineIssue Issue(string code, string title, string explanation, string action) =>
        new(EngineIssueSeverity.Error, code, title, explanation, action);
}
