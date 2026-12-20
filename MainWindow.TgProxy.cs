using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using NeVZapret.Engine;

namespace NeVZapret;

public partial class MainWindow
{
    private readonly DispatcherTimer _tgProxyTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _tgProxyStartedByApp;
    private bool _tgProxyUiReady;

    private void InitTgProxy()
    {
        TgProxyAutoCheck.IsChecked = _profiles.Store.TelegramProxyAutoStart;
        _tgProxyUiReady = true;
        _tgProxyTimer.Tick += (_, _) => RefreshTgProxyState();
        _tgProxyTimer.Start();
        RefreshTgProxyState();
    }

    private void RefreshTgProxyState()
    {
        if (!TelegramProxyManager.IsAvailable)
        {
            TgProxyStatus.Text = "Файл прокси не найден (папка tg-ws-proxy рядом с приложением)";
            TgProxyToggleButton.IsEnabled = false;
            TgProxyLinkButton.IsEnabled = false;
            return;
        }
        var running = TelegramProxyManager.IsRunning;
        TgProxyStatus.Text = !running ? "Не запущен"
            : TelegramProxyManager.IsPortOpen() ? $"Работает: 127.0.0.1:{TelegramProxyManager.Port}"
            : "Запускается…";
        TgProxyToggleButton.IsEnabled = true;
        TgProxyToggleButton.Content = running ? "Остановить прокси" : "Запустить прокси";
        TgProxyLinkButton.IsEnabled = running;
    }

    private async Task StartTgProxyAsync()
    {
        var error = await Task.Run(() => TelegramProxyManager.Start(AddLog));
        if (error is not null) AddLog("Прокси Telegram: " + error);
        RefreshTgProxyState();
    }

    private async void TgProxyToggleButton_Click(object sender, RoutedEventArgs e)
    {
        TgProxyToggleButton.IsEnabled = false;
        if (TelegramProxyManager.IsRunning)
        {
            await Task.Run(TelegramProxyManager.Stop);
            _tgProxyStartedByApp = false;
            AddLog("Прокси Telegram остановлен.");
        }
        else
        {
            _tgProxyStartedByApp = true;
            await StartTgProxyAsync();
        }
        RefreshTgProxyState();
    }

    private async void TgProxyLinkButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TelegramProxyManager.IsRunning) { _tgProxyStartedByApp = true; await StartTgProxyAsync(); }
        // Первый запуск: программа создаёт config.json не мгновенно.
        string? link = null;
        for (var i = 0; i < 20 && link is null; i++)
        {
            link = TelegramProxyManager.TryGetLink();
            if (link is null) await Task.Delay(500);
        }
        if (link is null)
        {
            MessageBox.Show("Прокси запущен, но его настройки ещё не созданы.\n\nОткройте окно прокси (значок рядом с часами) и выберите «Открыть в Telegram».",
                "Прокси Telegram", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try { Clipboard.SetText(link); } catch { }
        try
        {
            TelegramProxyManager.OpenInTelegram(link);
            AddLog("Ссылка прокси отправлена в Telegram (также скопирована в буфер обмена).");
        }
        catch (Exception ex)
        {
            AddLog("Не удалось открыть Telegram: " + ex.Message);
            MessageBox.Show("Не удалось открыть Telegram автоматически. Ссылка скопирована в буфер обмена: вставьте её в любой чат и нажмите на неё.",
                "Прокси Telegram", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void TgProxyAutoCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_tgProxyUiReady) return;
        _profiles.Store.TelegramProxyAutoStart = TgProxyAutoCheck.IsChecked == true;
        try { _profiles.Save(); } catch { }
    }
}
