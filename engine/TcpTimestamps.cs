using System;
using System.Diagnostics;

namespace NeVZapret.Engine;

/// <summary>
/// Профили Zapret 2 используют поддельные пакеты с отрицательной меткой времени TCP (tcp_ts=-600000).
/// Сервер отбрасывает их только если на ПК включены TCP timestamps; иначе соединение ломается
/// (YouTube: ERR_SSL_PROTOCOL_ERROR). service.bat включает их той же командой.
/// </summary>
public static class TcpTimestamps
{
    public static void EnsureEnabled(Action<string> log)
    {
        try
        {
            var psi = new ProcessStartInfo("netsh", "interface tcp set global timestamps=enabled")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p is null) { log("TCP timestamps: не удалось запустить netsh."); return; }
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } log("TCP timestamps: netsh не ответил за 5 с."); return; }
            var text = (p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd()).Trim();
            log(p.ExitCode == 0 ? "TCP timestamps включены (требуется профилям Zapret 2)." : "TCP timestamps: netsh вернул код " + p.ExitCode + ". " + text);
        }
        catch (Exception ex) { log("TCP timestamps: " + ex.Message); }
    }
}
