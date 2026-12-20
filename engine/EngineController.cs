using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Text;

namespace NeVZapret.Engine;

/// <summary>
/// Запускает и останавливает процесс Zapret. Приложение уже работает от администратора
/// (app.manifest), поэтому процесс запускается напрямую, без runas: так работают
/// Kill/HasExited/ExitCode, и можно перехватывать вывод winws в журнал.
/// </summary>
public sealed class EngineController : IDisposable
{
    private Process? _process;
    private readonly StringBuilder _output = new();
    private volatile bool _stopRequested;
    private volatile bool _starting;
    private int _loggedLines;

    public bool IsRunning
    {
        get
        {
            try { return _process is { HasExited: false }; }
            catch { return false; }
        }
    }

    public int? ProcessId
    {
        get
        {
            try { return IsRunning ? _process!.Id : null; }
            catch { return null; }
        }
    }

    public event Action<string>? Log;

    /// <summary>Код выхода и признак «остановлено самим приложением». Не вызывается, если процесс упал во время запуска (StartAsync бросит исключение).</summary>
    public event Action<int, bool>? ProcessExited;

    public async Task StartAsync(string executable, string workingDirectory, string arguments)
    {
        if (IsRunning) throw new InvalidOperationException("Движок уже запущен.");
        if (!File.Exists(executable)) throw new FileNotFoundException("Исполняемый файл движка не найден.", executable);
        if (string.IsNullOrWhiteSpace(arguments))
            throw new InvalidOperationException("Не заданы аргументы запуска. Выберите или укажите параметры из проверенного профиля Zapret.");

        // Чужой winws (например, запущенный из .bat) держит те же дескрипторы WinDivert.
        var foreign = Process.GetProcessesByName("winws")
            .Concat(Process.GetProcessesByName("winws2"))
            .GroupBy(p => p.Id).Select(g => g.First()).ToArray();
        if (foreign.Length > 0)
        {
            var pids = string.Join(", ", foreign.Select(p => p.Id));
            foreach (var p in foreign) p.Dispose();
            throw new InvalidOperationException($"Уже запущен другой процесс Zapret (процесс Zapret / winws2.exe, PID {pids}). Закройте его и повторите.");
        }

        _process?.Dispose();
        _process = null;
        lock (_output) _output.Clear();
        _loggedLines = 0;
        _stopRequested = false;
        _starting = true;

        var psi = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        var exitedDuringStart = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => Capture(e.Data);
        process.ErrorDataReceived += (_, e) => Capture(e.Data);
        process.Exited += (_, _) =>
        {
            try { process.WaitForExit(); } catch { /* дождаться сброса буферов вывода */ }
            int code;
            try { code = process.ExitCode; }
            catch { code = int.MinValue; }

            Log?.Invoke(code == int.MinValue
                ? "Процесс процесс Zapret завершился; код выхода получить не удалось."
                : $"Процесс процесс Zapret завершился с кодом {code}.");

            if (_starting) { exitedDuringStart.TrySetResult(true); return; }
            ProcessExited?.Invoke(code == int.MinValue ? -1 : code, _stopRequested);
        };

        try
        {
            if (!process.Start()) throw new InvalidOperationException("Windows не запустила процесс Zapret.");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _process = process;
            Log?.Invoke($"Запущен процесс Zapret (PID {process.Id}). Ожидается подтверждение фактической работы драйвера.");

            // winws при неверных аргументах / отсутствующем драйвере завершается в первые секунды.
            var first = await Task.WhenAny(exitedDuringStart.Task, Task.Delay(1500));
            if (first == exitedDuringStart.Task)
            {
                string tail;
                lock (_output) tail = _output.ToString().Trim();
                throw new InvalidOperationException("процесс Zapret завершился сразу после запуска." +
                    (tail.Length > 0 ? Environment.NewLine + "Вывод движка:" + Environment.NewLine + Tail(tail, 800) : " Вывода нет: проверьте аргументы и комплектность bundle."));
            }
        }
        catch
        {
            _process = null;
            process.Dispose();
            throw;
        }
        finally
        {
            _starting = false;
        }
    }

    public void Stop()
    {
        var process = _process;
        if (process is null) return;
        try
        {
            if (process.HasExited) return;
            _stopRequested = true;
            process.Kill(entireProcessTree: true);
            if (!process.WaitForExit(5000))
                Log?.Invoke("Процесс ещё завершает работу; проверьте состояние в диспетчере задач.");
            else
                Log?.Invoke("Процесс процесс Zapret остановлен.");
        }
        catch (Exception ex) { Log?.Invoke("Ошибка остановки: " + ex.Message); }
    }

    private void Capture(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_output)
        {
            if (_output.Length < 8000) _output.AppendLine(line);
            if (_loggedLines >= 200) return;
            _loggedLines++;
        }
        Log?.Invoke("winws: " + line);
    }

    private static string Tail(string s, int n) => s.Length <= n ? s : "…" + s[^n..];

    public void Dispose()
    {
        Stop();
        _process?.Dispose();
        _process = null;
    }
}
