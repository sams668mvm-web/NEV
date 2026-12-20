using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NeVZapret.Profiles;

/// <summary>Проверка доступности сайта обычным HTTPS-запросом (любой ответ сервера = сайт доступен).</summary>
public static class ConnectivityProbe
{
    public static async Task<bool> HttpsReachableAsync(string url, int timeoutSeconds, CancellationToken cancellationToken)
    {
        try
        {
            using var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.Zero,
                ConnectTimeout = TimeSpan.FromSeconds(timeoutSeconds)
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 NeVZapret-probe");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            return true;
        }
        catch { return false; }
    }
}
