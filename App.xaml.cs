using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows;

namespace NeVZapret;

public partial class App : Application
{
    private Mutex? _instanceMutex;
    private bool _ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Fallback на случай, если EXE был опубликован/запущен без embedded manifest.
        if (!IsAdministrator())
        {
            try
            {
                var executable = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(executable))
                    throw new InvalidOperationException("Не удалось определить путь к NeVZapret.exe.");
                var args = string.Join(" ", Environment.GetCommandLineArgs().Skip(1).Select(QuoteArgument));
                Process.Start(new ProcessStartInfo(executable, args) { UseShellExecute = true, Verb = "runas" });
            }
            catch (Exception ex)
            {
                MessageBox.Show("Для работы WinDivert необходимы права администратора.\n\n" + ex.Message,
                    "NeVZapret — требуются права", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            Shutdown();
            return;
        }

        // Окно может быть не показано (запуск в трее), поэтому завершение — только явное.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        const string mutexName = @"Local\NeVZapret_SingleInstance_v181";
        _instanceMutex = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            MessageBox.Show("NeVZapret уже запущен. Проверьте значок приложения в системном трее.",
                "NeVZapret", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);
        SessionEnding += (_, _) => (MainWindow as MainWindow)?.PrepareForSessionEnd();

        var window = new MainWindow();
        MainWindow = window;
        // --minimized (автозапуск): только значок в трее, окно не показывается.
        if (!e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase))
            window.Show();
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static string QuoteArgument(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsMutex)
        {
            try { _instanceMutex?.ReleaseMutex(); } catch (ApplicationException) { }
        }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
