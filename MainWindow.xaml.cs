using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NeVZapret.Engine;
using NeVZapret.Diagnostics;
using System.Windows.Threading;
using NeVZapret.Models;
using NeVZapret.Profiles;

namespace NeVZapret;

public partial class MainWindow : Window
{
    private static readonly object LogLock = new();

    private readonly EngineController _engine = new();
    private readonly ProfileManager _profiles = new();
    private readonly RestartSettingsManager _restartSettings = new();
    private string? _lastExecutable;
    private string? _lastWorkingDirectory;
    private string _lastArguments = "";
    private int _restartAttempts;
    private bool _restartInProgress;
    private EngineDetection? _detection;
    private bool _changingProfile;
    private readonly DispatcherTimer _monitorTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private bool _telegramCheckRunning;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        // Окно не больше видимой области экрана.
        {
            var wa = SystemParameters.WorkArea;
            if (Width > wa.Width - 16) Width = Math.Max(MinWidth, wa.Width - 16);
            if (Height > wa.Height - 16) Height = Math.Max(MinHeight, wa.Height - 16);
        }
        InitializeTray();
        _engine.Log += AddLog;
        _engine.ProcessExited += Engine_ProcessExited;
        _restartSettings.Load();
        _monitorTimer.Tick += MonitorTimer_Tick;
        _monitorTimer.Start();
        LoadProfiles();
        InitTgProxy();
        RefreshState();
        AddLog("NeVZapret v1.7.1 готов.");
    }

    /// <summary>Вызывается при выходе из Windows: иначе скрытие окна в трей блокирует завершение сеанса.</summary>
    public void PrepareForSessionEnd() => _allowClose = true;

    private void Engine_ProcessExited(int exitCode, bool requestedByUser)
    {
        Dispatcher.BeginInvoke(async () =>
        {
            if (_autoSelectCts is not null) return; // идёт подбор профиля
            RefreshState();
            MonitorCheck.Text = "Движок остановлен";

            if (requestedByUser)
            {
                AddLog("Движок остановлен пользователем.");
                return;
            }

            var issue = EngineErrorAnalyzer.AnalyzeExitCode(exitCode);
            AddLog($"Анализ завершения [{issue.Code}]: {issue.Title}. {issue.Explanation} Рекомендация: {issue.SuggestedAction}");
            if (exitCode == 0) return;

            if (_restartSettings.Settings.AutoRestartEnabled)
                await TryRecoverEngineAsync();
            else
                MessageBox.Show($"{issue.Title}\n\n{issue.Explanation}\n\nЧто проверить: {issue.SuggestedAction}",
                    "Диагностика NeVZapret", MessageBoxButton.OK, MessageBoxImage.Warning);
        });
    }

    private async Task TryRecoverEngineAsync()
    {
        if (_autoSelectCts is not null) return; // идёт подбор профиля
        if (_restartInProgress || string.IsNullOrWhiteSpace(_lastExecutable) || string.IsNullOrWhiteSpace(_lastWorkingDirectory)) return;
        var settings = _restartSettings.Settings;
        _restartInProgress = true;
        try
        {
            while (_restartAttempts < settings.MaxAttempts)
            {
                _restartAttempts++;
                var attempt = _restartAttempts;
                AddLog($"Повторный запуск {attempt}/{settings.MaxAttempts} запланирован через {settings.DelaySeconds} сек.");
                _trayIcon?.ShowBalloonTip(2500, "NeVZapret",
                    $"Движок завершился с ошибкой. Повторный запуск {attempt}/{settings.MaxAttempts} через {settings.DelaySeconds} сек.",
                    System.Windows.Forms.ToolTipIcon.Warning);

                await Task.Delay(TimeSpan.FromSeconds(settings.DelaySeconds));
                if (_engine.IsRunning) return; // пользователь уже запустил движок сам

                try
                {
                    await _engine.StartAsync(_lastExecutable!, _lastWorkingDirectory!, _lastArguments);
                    AddLog("Движок повторно запущен. Для следующего сбоя счётчик попыток продолжит действовать до ручного запуска.");
                    return;
                }
                catch (Exception ex)
                {
                    var issue = EngineErrorAnalyzer.AnalyzeException(ex);
                    AddLog($"Попытка {attempt} не удалась [{issue.Code}]: {ex.Message}");
                }
            }

            AddLog($"Автовосстановление остановлено: достигнут лимит {settings.MaxAttempts} попыток.");
            MessageBox.Show("Движок завершился с ошибкой. Лимит автоматических повторных запусков исчерпан.", "NeVZapret", MessageBoxButton.OK, MessageBoxImage.Warning);
            _restartAttempts = 0;
        }
        finally { _restartInProgress = false; RefreshState(); }
    }

    private void RestartSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var current = _restartSettings.Settings;
        var dialog = new Window { Title = "Восстановление движка", Width = 430, Height = 270, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, ResizeMode = ResizeMode.NoResize, Background = System.Windows.Media.Brushes.DarkSlateGray };
        var panel = new StackPanel { Margin = new Thickness(18) };
        var enabled = new CheckBox { Content = "Разрешить восстановление после аварийного завершения", IsChecked = current.AutoRestartEnabled, Foreground = System.Windows.Media.Brushes.White, Margin = new Thickness(0,0,0,16) };
        panel.Children.Add(enabled);
        panel.Children.Add(new TextBlock { Text = "Максимум попыток (1–5)", Foreground = System.Windows.Media.Brushes.White });
        var attempts = new ComboBox { ItemsSource = Enumerable.Range(1,5).ToList(), SelectedItem = current.MaxAttempts, Margin = new Thickness(0,4,0,12) }; panel.Children.Add(attempts);
        panel.Children.Add(new TextBlock { Text = "Задержка перед повтором (5–60 секунд)", Foreground = System.Windows.Media.Brushes.White });
        var delay = new ComboBox { ItemsSource = new[] {5,10,15,20,30,45,60}, SelectedItem = new[] {5,10,15,20,30,45,60}.Contains(current.DelaySeconds) ? current.DelaySeconds : 10, Margin = new Thickness(0,4,0,12) }; panel.Children.Add(delay);
        panel.Children.Add(new TextBlock { Text = "Приложение уже работает с правами администратора, поэтому повторный запуск выполняется автоматически, без запроса UAC. Ручная остановка восстановление не запускает.", TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.LightGray, Margin = new Thickness(0,0,0,12) });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var save = new Button { Content = "Сохранить", IsDefault = true, MinWidth = 90 }; var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 80, Margin = new Thickness(8,0,0,0) };
        save.Click += (_, _) => dialog.DialogResult = true; buttons.Children.Add(save); buttons.Children.Add(cancel); panel.Children.Add(buttons); dialog.Content = panel;
        if (dialog.ShowDialog() == true)
        {
            _restartSettings.Save(new RestartSettings { AutoRestartEnabled = enabled.IsChecked == true, MaxAttempts = (int)(attempts.SelectedItem ?? 3), DelaySeconds = (int)(delay.SelectedItem ?? 10) });
            _restartAttempts = 0;
            AddLog($"Настройки восстановления сохранены: {(enabled.IsChecked == true ? "включено" : "выключено")}, лимит {_restartSettings.Settings.MaxAttempts}, задержка {_restartSettings.Settings.DelaySeconds} сек.");
        }
    }

    private static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/nevzapret.ico"));
            if (info is not null)
            {
                using var stream = info.Stream;
                return new System.Drawing.Icon(stream);
            }
        }
        catch { /* запасной вариант ниже */ }
        return System.Drawing.SystemIcons.Application;
    }

    private void InitializeTray()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        var openItem = new System.Windows.Forms.ToolStripMenuItem("Открыть NeVZapret");
        openItem.Click += (_, _) => RestoreFromTray();
        var startupItem = new System.Windows.Forms.ToolStripMenuItem("Запускать NeVZapret вместе с Windows")
        { CheckOnClick = true, Checked = StartupManager.IsEnabled() };
        startupItem.CheckedChanged += (_, _) =>
        {
            try { StartupManager.SetEnabled(startupItem.Checked); AddLog(startupItem.Checked ? "Автозапуск приложения включён (планировщик заданий)." : "Автозапуск приложения отключён."); }
            catch (Exception ex) { AddLog("Не удалось изменить автозапуск: " + ex.Message); MessageBox.Show(ex.Message, "NeVZapret"); }
        };
        var exitItem = new System.Windows.Forms.ToolStripMenuItem("Выход");
        exitItem.Click += (_, _) => { _allowClose = true; _trayIcon?.Dispose(); Close(); };
        menu.Items.Add(openItem); menu.Items.Add(startupItem); menu.Items.Add(new System.Windows.Forms.ToolStripSeparator()); menu.Items.Add(exitItem);
        _trayIcon = new System.Windows.Forms.NotifyIcon { Icon = LoadTrayIcon(), Text = "NeVZapret", ContextMenuStrip = menu, Visible = true };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void RestoreFromTray()
    {
        Show(); WindowState = WindowState.Normal; Activate();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Minimized) Hide();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true; Hide();
            _trayIcon?.ShowBalloonTip(1800, "NeVZapret", "Приложение свёрнуто в системный трей. Для выхода используйте меню значка.", System.Windows.Forms.ToolTipIcon.Info);
            return;
        }
        base.OnClosing(e);
    }

    private void LoadProfiles()
    {
        var store = _profiles.Load();
        FolderPathBox.Text = string.IsNullOrWhiteSpace(store.LastBundlePath) ? "Папка не выбрана" : store.LastBundlePath;

        // Встроенный движок: папка engine рядом с приложением, если сохранённой папки нет.
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "engine");
            if (Directory.Exists(bundled) && (FolderPathBox.Text == "Папка не выбрана" || !Directory.Exists(FolderPathBox.Text)))
            {
                FolderPathBox.Text = bundled;
                _profiles.Store.LastBundlePath = bundled;
            }
        }
        _changingProfile = true;
        ProfileCombo.ItemsSource = null;
        ProfileCombo.ItemsSource = store.Profiles.Select(p => p.Name).OrderBy(n => n).ToList();
        if (!string.IsNullOrWhiteSpace(store.LastProfileName)) ProfileCombo.SelectedItem = store.LastProfileName;
        _changingProfile = false;

        var selected = store.Profiles.FirstOrDefault(p => p.Name == (string?)ProfileCombo.SelectedItem);
        if (selected is not null) ArgumentsBox.Text = selected.Arguments;
        if (FolderPathBox.Text != "Папка не выбрана") InspectFolder();
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Выберите папку Windows bundle Zapret" };
        if (dialog.ShowDialog() == true)
        {
            FolderPathBox.Text = dialog.FolderName;
            _profiles.Store.LastBundlePath = dialog.FolderName;
            _profiles.Save();
            InspectFolder();
        }
    }

    private void InspectButton_Click(object sender, RoutedEventArgs e) => InspectFolder();

    private void InspectFolder()
    {
        _detection = EngineLocator.Inspect(FolderPathBox.Text == "Папка не выбрана" ? null : FolderPathBox.Text);
        ExeCheck.Text = _detection.ExecutablePath is null ? "Не найден" : "Найден";
        CygwinCheck.Text = _detection.HasCygwinDll ? "Найден" : "Не обнаружен";
        DllCheck.Text = _detection.HasWinDivertDll ? "Найден" : "Не обнаружен";
        DriverCheck.Text = _detection.HasWinDivertDriver ? "Файл драйвера найден" : "Файл драйвера не обнаружен";
        DetailText.Text = _detection.Message;

        var (state, details) = WinDivertProbe.CheckDevice();
        DeviceCheck.Text = state == WinDivertDeviceState.Available ? "Доступно" : "Не загружено (до запуска это нормально)";
        MonitorCheck.Text = state == WinDivertDeviceState.Available ? "Устройство отвечает" : "Ожидает запуска движка";
        AddLog(_detection.Message);
        AddLog("Проверка устройства WinDivert: " + details);
        UpdateBatProfileStatus(autoFill: true);
        RefreshState();
    }

    private int _autoProfileIndex = -1;

    private void AutoFindProfileButton_Click(object sender, RoutedEventArgs e)
    {
        UpdateBatProfileStatus(autoFill: true, showMessage: true, force: true);
    }

    private void UpdateBatProfileStatus(bool autoFill, bool showMessage = false, bool force = false)
    {
        var selectedRoot = FolderPathBox.Text;
        if (string.IsNullOrWhiteSpace(selectedRoot) || selectedRoot == "Папка не выбрана" ||
            !Directory.Exists(selectedRoot) || string.IsNullOrWhiteSpace(_detection?.ExecutablePath))
        {
            BatProfileCheck.Text = "Не выполнено: выберите корневую папку Zapret";
            return;
        }

        var result = AutoProfileDiscovery.Search(selectedRoot, _detection!.ExecutablePath!, selectedRoot);
        BatProfileCheck.Text = $"Найдено BAT: {result.BatchFilesFound}; распознано профилей: {result.ProfilesParsed}";
        AddLog("Поиск BAT-профилей: " + result.Details);

        if (!autoFill || (!force && !string.IsNullOrWhiteSpace(ArgumentsBox.Text))) return;
        if (result.Best is null)
        {
            if (showMessage)
                MessageBox.Show(result.Details + "\n\nПроверьте, что BAT-файл содержит команду winws.exe или winws2.exe.",
                    "Автопоиск BAT-профиля", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Each click on the button (force) switches to the next found profile, so every pack variant can be tried.
        var pick = result.Best;
        if (force && result.All is { Count: > 1 })
        {
            _autoProfileIndex = (_autoProfileIndex + 1) % result.All.Count;
            pick = result.All[_autoProfileIndex];
            if (showMessage)
                MessageBox.Show($"Профиль {_autoProfileIndex + 1} из {result.All.Count}: {Path.GetFileName(pick.FilePath)}\n\nПараметры запуска заполнены. Перезапустите движок и проверьте сайт. Нажмите «Автопоиск .bat» ещё раз, чтобы перейти к следующему профилю.",
                    "Профиль выбран", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else if (showMessage)
            MessageBox.Show($"Найден профиль: {Path.GetFileName(pick.FilePath)}\n\nПараметры запуска заполнены. Проверьте их перед запуском.",
                "Профиль найден", MessageBoxButton.OK, MessageBoxImage.Information);

        ArgumentsBox.Text = pick.Arguments;
        AddLog($"Загружен профиль «{Path.GetFileName(pick.FilePath)}». BAT-файл не запускался.");
    }

    private void ProfileCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_changingProfile || ProfileCombo.SelectedItem is not string name) return;
        var profile = _profiles.Store.Profiles.FirstOrDefault(p => p.Name == name);
        if (profile is null) return;
        ArgumentsBox.Text = profile.Arguments;
        if (!string.IsNullOrWhiteSpace(profile.BundlePath)) FolderPathBox.Text = profile.BundlePath;
        _profiles.RememberLastState(FolderPathBox.Text == "Папка не выбрана" ? "" : FolderPathBox.Text, name);
        InspectFolder();
    }

    private void ImportBatchButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите BAT-профиль Zapret (например, general (ALT).bat)",
            Filter = "BAT-профили (*.bat)|*.bat|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            ArgumentsBox.Text = BatchProfileImporter.ExtractArguments(dialog.FileName);
            var suggestedName = Path.GetFileNameWithoutExtension(dialog.FileName);
            AddLog($"Параметры импортированы из «{Path.GetFileName(dialog.FileName)}». BAT-файл не запускался; импортированные параметры проверьте перед стартом.");
            MessageBox.Show($"Параметры запуска извлечены из профиля «{suggestedName}».\n\nСохраните их как профиль NeVZapret. Сам BAT-файл приложение не запускало.",
                "Импорт профиля", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AddLog("Ошибка импорта BAT-профиля: " + ex.Message);
            MessageBox.Show(ex.Message, "Не удалось импортировать профиль", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SaveProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var current = ProfileCombo.SelectedItem as string;
        var name = PromptProfileName(current);
        if (string.IsNullOrWhiteSpace(name)) return;
        var profile = new LaunchProfile
        {
            Name = name.Trim(),
            BundlePath = FolderPathBox.Text == "Папка не выбрана" ? "" : FolderPathBox.Text,
            Arguments = ArgumentsBox.Text.Trim()
        };
        _profiles.Upsert(profile);
        _changingProfile = true;
        ProfileCombo.ItemsSource = _profiles.Store.Profiles.Select(p => p.Name).OrderBy(n => n).ToList();
        ProfileCombo.SelectedItem = profile.Name;
        _changingProfile = false;
        AddLog($"Профиль «{profile.Name}» сохранён.");
    }

    private string? PromptProfileName(string? current)
    {
        var dialog = new Window
        {
            Title = "Сохранение профиля", Width = 380, Height = 155,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this, ResizeMode = ResizeMode.NoResize, Background = System.Windows.Media.Brushes.DarkSlateGray
        };
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = "Название профиля", Margin = new Thickness(0, 0, 0, 8), Foreground = System.Windows.Media.Brushes.White });
        var input = new TextBox { Text = current ?? "Основной" };
        panel.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var ok = new Button { Content = "Сохранить", IsDefault = true, MinWidth = 90 };
        var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 80 };
        ok.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(ok); buttons.Children.Add(cancel); panel.Children.Add(buttons);
        dialog.Content = panel;
        return dialog.ShowDialog() == true ? input.Text : null;
    }

    private void DeleteProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileCombo.SelectedItem is not string name) return;
        if (MessageBox.Show($"Удалить профиль «{name}»?", "NeVZapret", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _profiles.Delete(name);
        LoadProfiles();
        AddLog($"Профиль «{name}» удалён.");
    }

    private async void StartStopButton_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.IsRunning)
        {
            _restartAttempts = 0;
            _engine.Stop();
            if (_tgProxyStartedByApp) { TelegramProxyManager.Stop(); _tgProxyStartedByApp = false; }
            RefreshState();
            return;
        }

        try
        {
            if (_detection?.ExecutablePath is null)
            {
                MessageBox.Show("Сначала выберите папку, где находится winws2.exe или winws.exe.", "NeVZapret", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Аргументы из .bat: подставляем %BIN%, %LISTS%, %GameFilter% и т.п. (winws запускается без cmd.exe).
            var expanded = ArgumentExpander.Expand(ArgumentsBox.Text, _detection.ExecutablePath, _detection.BundleDirectory, out var unresolved);
            if (unresolved.Count > 0)
            {
                MessageBox.Show("В аргументах остались переменные, которые приложение не смогло подставить:\n\n" +
                    string.Join(", ", unresolved) + "\n\nЗамените их вручную на реальные значения. Запуск отменён.",
                    "NeVZapret", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var answer = MessageBox.Show(
                $"NeVZapret запустит от имени администратора:\n{_detection.ExecutablePath}\n\nАргументы ({expanded.Length} симв.) берутся из поля «Параметры запуска». Убедитесь, что они получены из доверенного источника. Продолжить?",
                "Подтверждение запуска", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;

            _restartAttempts = 0;
            _lastExecutable = _detection.ExecutablePath;
            _lastWorkingDirectory = Path.GetDirectoryName(_detection.ExecutablePath)!;
            _lastArguments = expanded;
            AddLog("Аргументы запуска: " + expanded);
            AddLog(TelegramLists.Ensure(_detection.BundleDirectory));
            TcpTimestamps.EnsureEnabled(AddLog);
            await _engine.StartAsync(_lastExecutable, _lastWorkingDirectory, _lastArguments);
            if (_profiles.Store.TelegramProxyAutoStart && TelegramProxyManager.IsAvailable && !TelegramProxyManager.IsRunning)
            {
                _tgProxyStartedByApp = true;
                _ = StartTgProxyAsync();
            }
            _profiles.RememberLastState(FolderPathBox.Text == "Папка не выбрана" ? "" : FolderPathBox.Text, ProfileCombo.SelectedItem as string);
        }
        catch (Exception ex)
        {
            var issue = EngineErrorAnalyzer.AnalyzeException(ex);
            AddLog($"Ошибка запуска [{issue.Code}]: {issue.Title}. {ex.Message} Рекомендация: {issue.SuggestedAction}");
            MessageBox.Show($"{issue.Title}\n\n{ex.Message}\n\nЧто проверить: {issue.SuggestedAction}",
                "Диагностика NeVZapret", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        RefreshState();
    }


    private void DiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        var items = StartupDiagnostics.Run(_detection, ArgumentsBox.Text, _engine.IsRunning);
        var issues = EngineErrorAnalyzer.AnalyzeDetection(_detection, ArgumentsBox.Text);
        var report = string.Join(Environment.NewLine + Environment.NewLine,
            items.Select(x => $"{(x.Passed ? "[OK]" : "[!] ")} {x.Name}{Environment.NewLine}{x.Details}"));
        if (issues.Count > 0)
            report += Environment.NewLine + Environment.NewLine + "РЕКОМЕНДАЦИИ" + Environment.NewLine +
                string.Join(Environment.NewLine + Environment.NewLine,
                    issues.Select(x => $"{x.Title} [{x.Code}]\n{x.Explanation}\nДействие: {x.SuggestedAction}"));
        else
            report += Environment.NewLine + Environment.NewLine + "Явных проблем комплектности и пустых аргументов не обнаружено. Это не является подтверждением успешной работы фильтрации.";
        AddLog($"Выполнена диагностика запуска. Найдено рекомендаций: {issues.Count}.");
        foreach (var item in items) AddLog($"Диагностика — {item.Name}: {item.Details}");
        MessageBox.Show(report, "Диагностика NeVZapret", MessageBoxButton.OK,
            items.All(x => x.Passed) ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private async void TelegramButton_Click(object sender, RoutedEventArgs e)
    {
        if (_telegramCheckRunning) return;
        _telegramCheckRunning = true;
        TelegramCheck.Text = "Проверка DNS, TCP и HTTPS…";
        try
        {
            var result = await TelegramConnectivityChecker.CheckAsync();
            TelegramCheck.Text =
                result.TlsOk && result.DcReachable > 0 ? $"HTTPS отвечает, DC: {result.DcReachable}/{result.DcTotal}"
                : result.TlsOk ? "HTTPS отвечает, дата-центры недоступны"
                : result.TcpConnected ? "TCP есть, TLS не проходит (похоже на DPI)"
                : result.DnsResolved ? "TCP недоступен"
                : "DNS недоступен";
            AddLog("Проверка Telegram API: " + result.Details.Replace(Environment.NewLine, " | "));
            MessageBox.Show(result.Details + Environment.NewLine + Environment.NewLine +
                "Важно: это проверка контрольного адреса api.telegram.org и нескольких дата-центров через системное сетевое подключение. " +
                "Она не подтверждает работу Telegram Desktop (MTProto) и не доказывает, что соединение проходит через Zapret. " +
                "Сравните результат с выключенным и включённым движком.",
                "Проверка Telegram", MessageBoxButton.OK,
                result.TlsOk && result.DcReachable > 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            TelegramCheck.Text = "Ошибка проверки";
            AddLog("Ошибка проверки Telegram API: " + ex.Message);
        }
        finally { _telegramCheckRunning = false; }
    }

    private void MonitorTimer_Tick(object? sender, EventArgs e)
    {
        if (_engine.IsRunning)
        {
            var (state, details) = WinDivertProbe.CheckDevice();
            MonitorCheck.Text = state == WinDivertDeviceState.Available
                ? $"Работает · PID {_engine.ProcessId} · WinDivert доступен"
                : $"Процесс запущен, WinDivert не подтверждён: {details}";
            RefreshState();
        }
        else
        {
            MonitorCheck.Text = "Движок остановлен";
            RefreshState();
        }
    }

    private void RefreshState()
    {
        if (_engine.IsRunning)
        {
            StatusText.Text = "Движок запущен";
            StartStopLabel.Text = "ОСТАНОВИТЬ";
            StartStopButton.Content = "ОСТАНОВИТЬ ZAPRET";
            PidText.Text = $"PID: {_engine.ProcessId}";
        }
        else if (_detection?.ExecutablePath is not null)
        {
            StatusText.Text = "Движок готов";
            StartStopLabel.Text = "ЗАПУСТИТЬ";
            StartStopButton.Content = "ЗАПУСТИТЬ ZAPRET";
            PidText.Text = "PID: —";
        }
        else
        {
            StatusText.Text = "Движок не найден";
            StartStopLabel.Text = "ЗАПУСТИТЬ";
            StartStopButton.Content = "ЗАПУСТИТЬ ZAPRET";
            PidText.Text = "PID: —";
        }
    }

    private void AddLog(string message)
    {
        try
        {
            lock (LogLock) // события движка приходят из пула потоков
            {
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeVZapret", "logs");
                Directory.CreateDirectory(path);
                var logFile = Path.Combine(path, "engine.log");
                RotateLogIfNeeded(logFile);
                File.AppendAllText(logFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
        }
        catch { }
    }

    private static void RotateLogIfNeeded(string logFile)
    {
        const long maxBytes = 2 * 1024 * 1024;
        if (!File.Exists(logFile) || new FileInfo(logFile).Length < maxBytes) return;
        var oldest = logFile + ".3";
        if (File.Exists(oldest)) File.Delete(oldest);
        for (int i = 2; i >= 1; i--)
        {
            var source = logFile + "." + i;
            var destination = logFile + "." + (i + 1);
            if (File.Exists(source)) File.Move(source, destination, overwrite: true);
        }
        File.Move(logFile, logFile + ".1", overwrite: true);
    }

    protected override void OnClosed(EventArgs e)
    {
        _monitorTimer.Stop();
        _trayIcon?.Dispose();
        if (_tgProxyStartedByApp) TelegramProxyManager.Stop();
        _engine.Dispose();
        base.OnClosed(e);
        Application.Current.Shutdown();
    }
}
