using System.Net;
using System.Text;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Platform.Application.Marketplaces;
using Microsoft.Extensions.Logging;

namespace BemAqui.Platform.Infrastructure.Marketplaces;

/// <summary>
/// Leitura da página oficial do canal com os IPs de origem dos avisos (MKT-00c3, "Sincronizar"): <c>HttpClient</c> <c>marketplace-notice-sources</c> com o
/// guarda de rede (só <c>https</c>, só IP público, sem redirecionamento), 10 s e até 1 MiB. O endereço vem só do conector. Nada da página vai para log.
/// </summary>
public sealed partial class HttpNoticeSourceFetcher(IHttpClientFactory factory, ILogger<HttpNoticeSourceFetcher> logger) : INoticeSourceFetcher
{
    public const string HttpClientName = "marketplace-notice-sources";
    public const int MaxBytes = 1024 * 1024;

    /// <summary>Prazo da leitura inteira (cabeçalhos e corpo): o <c>Timeout</c> do cliente não cobre o corpo lido em partes.</summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    public async Task<NoticeSourceFetch> FetchAsync(Uri url, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.Scheme != Uri.UriSchemeHttps)
        {
            return NoticeSourceFetch.Failure;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Deadline);
        var token = deadline.Token;
        try
        {
            using var client = factory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode)
            {
                LogRefused(logger, url.Host, (int)response.StatusCode);
                return NoticeSourceFetch.Refused((int)response.StatusCode);
            }

            if (response.Content.Headers.ContentLength > MaxBytes)
            {
                return NoticeSourceFetch.Failure;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, token)) > 0)
            {
                if (buffer.Length + read > MaxBytes)
                {
                    return NoticeSourceFetch.Failure;
                }

                buffer.Write(chunk, 0, read);
            }

            return NoticeSourceFetch.Ok(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OutboundAddressRefusedException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            LogFailed(logger, url.Host, ex.GetType().Name);
            return NoticeSourceFetch.Failure;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Origens confiáveis: a página oficial em {Host} recusou a leitura (HTTP {Status})")]
    private static partial void LogRefused(ILogger logger, string host, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Origens confiáveis: a leitura da página oficial em {Host} falhou ({Error})")]
    private static partial void LogFailed(ILogger logger, string host, string error);
}
