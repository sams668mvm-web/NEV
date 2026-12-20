using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace NeVZapret.Diagnostics;

public sealed record TelegramConnectivityResult(
    bool DnsResolved, bool TcpConnected, bool TlsOk, int DcReachable, int DcTotal, string Details);

/// <summary>
/// Проверка Telegram обычным сетевым стеком Windows: DNS, TCP/443 к api.telegram.org,
/// настоящий HTTPS-запрос (TLS с SNI — именно здесь DPI обычно режет соединение, хотя
/// TCP-рукопожатие проходит) и TCP к нескольким адресам дата-центров MTProto.
/// Это не проверка Telegram Desktop: клиент ходит по MTProto и может вести себя иначе.
/// </summary>
public static class TelegramConnectivityChecker
{
    private const string Host = "api.telegram.org";

    // Ориентировочные адреса дата-центров Telegram (порт 443).
    private static readonly string[] DataCenters = { "149.154.167.51", "149.154.175.53", "149.154.167.91" };

    public static async Task<TelegramConnectivityResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        var lines = new List<string>();

        // 1. DNS
        IPAddress[] addresses = Array.Empty<IPAddress>();
        try
        {
            addresses = await Dns.GetHostAddressesAsync(Host, cancellationToken);
            lines.Add(addresses.Length == 0 ? $"DNS: нет адресов для {Host}." : $"DNS: {Host} → {addresses.Length} адр.");
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            lines.Add("DNS: ошибка — " + ex.Message);
        }
        var dnsOk = addresses.Length > 0;

        // 2–4 параллельно: TCP к API, HTTPS, TCP к дата-центрам.
        var tcpTask = dnsOk ? TcpAnyAsync(addresses.Take(4), 443, cancellationToken) : Task.FromResult<(bool, string)>((false, "пропущено (нет DNS)"));
        var tlsTask = HttpsAsync(cancellationToken);
        var dcTasks = DataCenters.Select(ip => TcpAnyAsync(new[] { IPAddress.Parse(ip) }, 443, cancellationToken)).ToArray();
        await Task.WhenAll(tcpTask, tlsTask, Task.WhenAll(dcTasks));

        var (tcpOk, tcpInfo) = tcpTask.Result;
        var (tlsOk, tlsInfo) = tlsTask.Result;
        var dcOk = dcTasks.Count(t => t.Result.Item1);

        lines.Add("TCP/443 к API: " + (tcpOk ? "установлено. " : "нет. ") + tcpInfo);
        lines.Add("HTTPS (TLS) к API: " + tlsInfo);
        lines.Add($"TCP/443 к дата-центрам: {dcOk} из {DataCenters.Length}.");

        return new(dnsOk, tcpOk, tlsOk, dcOk, DataCenters.Length, string.Join(Environment.NewLine, lines));
    }

    private static async Task<(bool Ok, string Info)> TcpAnyAsync(IEnumerable<IPAddress> addresses, int port, CancellationToken ct)
    {
        var errors = new List<string>();
        foreach (var address in addresses)
        {
            ct.ThrowIfCancellationRequested();
            using var client = new TcpClient(address.AddressFamily);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                await client.ConnectAsync(address, port, timeout.Token);
                return (true, address.ToString());
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                errors.Add($"{address}: {(ex is SocketException s ? s.SocketErrorCode.ToString() : "таймаут")}");
            }
        }
        return (false, string.Join("; ", errors));
    }

    private static async Task<(bool Ok, string Info)> HttpsAsync(CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            using var response = await http.GetAsync($"https://{Host}/", HttpCompletionOption.ResponseHeadersRead, ct);
            // Любой HTTP-ответ (в том числе 404) означает, что TLS-рукопожатие с SNI прошло.
            return (true, $"ответ получен (HTTP {(int)response.StatusCode}).");
        }
        catch (HttpRequestException ex)
        {
            return (false, "рукопожатие не прошло — " + (ex.InnerException?.Message ?? ex.Message));
        }
        catch (Exception ex) when (ex is TaskCanceledException or OperationCanceledException)
        {
            return (false, "таймаут 8 с (типично для блокировки/«зависания» на DPI).");
        }
    }
}
