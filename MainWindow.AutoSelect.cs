using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NeVZapret.Diagnostics;
using NeVZapret.Profiles;

namespace NeVZapret;

public partial class MainWindow
{
    private CancellationTokenSource? _autoSelectCts;

    /// <summary>
    /// Zapret 2 ищет blob-файлы (bin\tls_clienthello_*.bin) относительно рабочей папки, поэтому она должна быть корнем пака
    /// (где лежат bin и lua), а не папкой bin. Так же запускает service.bat.
    /// </summary>
    private static string WorkingDirectoryFor(string exe)
    {
        var exeDir = Path.GetDirectoryName(exe)!;
        var parent = Directory.GetParent(exeDir)?.FullName;
        if (parent is not null && Directory.Exists(Path.Combine(parent, "lua"))) return parent;
        if (Directory.Exists(Path.Combine(exeDir, "lua"))) return exeDir;
        return exeDir;
    }

    /// <summary>Перебирает найденные .bat-профили: запускает движок, проверяет YouTube и Discord, останавливается на первом рабочем.</summary>
    private async void AutoSelectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_autoSelectCts is not null) { _autoSelectCts.Cancel(); return; }

        var folder = FolderPathBox.Text;
        if (_detection?.ExecutablePath is null || string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            MessageBox.Show("Сначала выберите папку Zapret.", "NeVZapret", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_engine.IsRunning)
        {
            if (MessageBox.Show("Для подбора движок будет остановлен и несколько раз перезапущен. Продолжить?",
                    "Подбор профиля", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _engine.Stop();
            await Task.Delay(1000);
        }

        var exe = _detection.ExecutablePath;
        var search = AutoProfileDiscovery.Search(folder, exe, folder);
        var candidates = search.All ?? Array.Empty<AutoProfileCandidate>();
        if (candidates.Count == 0)
        {
            MessageBox.Show(search.Details, "Подбор профиля", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var previousArgs = ArgumentsBox.Text;
        AddLog(TelegramLists.Ensure(_detection.BundleDirectory));
        NeVZapret.Engine.TcpTimestamps.EnsureEnabled(AddLog);

        _autoSelectCts = new CancellationTokenSource();
        var token = _autoSelectCts.Token;
        AutoSelectButton.Content = "Остановить подбор";
        StartStopButton.IsEnabled = false;

        AutoProfileCandidate? found = null;
        var tested = 0;
        try
        {
            foreach (var candidate in candidates)
            {
                if (token.IsCancellationRequested) break;
                tested++;
                var name = Path.GetFileName(candidate.FilePath);
                StatusText.Text = $"Подбор профиля {tested}/{candidates.Count}";
                DetailText.Text = name;
                ArgumentsBox.Text = candidate.Arguments;
                var working = false;
                try
                {
                    _lastExecutable = exe;
                    _lastWorkingDirectory = WorkingDirectoryFor(exe);
                    _lastArguments = candidate.Arguments;
                    await _engine.StartAsync(exe, _lastWorkingDirectory, candidate.Arguments);
                    await Task.Delay(2000, token);

                    var youtube = ConnectivityProbe.HttpsReachableAsync("https://www.youtube.com/", 8, token);
                    var thumbs = ConnectivityProbe.HttpsReachableAsync("https://i.ytimg.com/", 8, token);
                    var discord = ConnectivityProbe.HttpsReachableAsync("https://discord.com/", 8, token);
                    var yt = await youtube && await thumbs;
                    var dc = await discord;
                    AddLog($"Подбор {tested}/{candidates.Count} «{name}»: YouTube {(yt ? "да" : "нет")}, Discord {(dc ? "да" : "нет")}.");
                    working = yt;
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { AddLog($"Подбор {tested}/{candidates.Count} «{name}»: ошибка запуска: {ex.Message}"); }

                if (working) { found = candidate; break; }
                _engine.Stop();
                await Task.Delay(1000);
            }

            if (found is not null)
            {
                ArgumentsBox.Text = found.Arguments;
                AddLog($"Подбор завершён: выбран профиль «{Path.GetFileName(found.FilePath)}». Движок оставлен запущенным.");
                try
                {
                    var tg = await TelegramConnectivityChecker.CheckAsync(token);
                    AddLog("Telegram: " + tg.Details);
                }
                catch { }
                MessageBox.Show($"Рабочий профиль найден: {Path.GetFileName(found.FilePath)}\n\nДвижок запущен с этим профилем. Нажмите «Сохранить профиль», чтобы запомнить его.",
                    "Подбор профиля", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                if (_engine.IsRunning) _engine.Stop();
                ArgumentsBox.Text = previousArgs;
                MessageBox.Show(token.IsCancellationRequested
                        ? "Подбор остановлен."
                        : $"Ни один из {tested} профилей не открыл YouTube. Проверьте DNS и попробуйте режим YouTube WS в utils\\youtube_ws.enabled или другой провайдерский DNS.",
                    "Подбор профиля", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        finally
        {
            _autoSelectCts?.Dispose();
            _autoSelectCts = null;
            AutoSelectButton.Content = "Подобрать автоматически";
            StartStopButton.IsEnabled = true;
            RefreshState();
        }
    }
}
