using System.Net;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace BemAqui.Commercial.Infrastructure;

/// <summary>
/// Índices pela API pública do Banco Central (SGS, REC-01d CA 1): só HTTPS ao host fixo (allowlist conferida antes de cada chamada), sem redirect, sem log
/// do HttpClient, tempo limite de 10 s e até 64 KB de resposta. A requisição leva só a série e as datas (nada do tenant). Resposta boa fica 6 h em cache
/// (o mesmo pedido de vários tenants sai uma vez); falha devolve nulo e não bloqueia nada.
/// </summary>
public sealed partial class BcbIndexProvider(IHttpClientFactory factory, IMemoryCache cache, ILogger<BcbIndexProvider> logger) : IIndexProvider
{
    public const string ClientName = "bcb-sgs";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan CacheFor = TimeSpan.FromHours(6);
    public const int MaxBytes = 64 * 1024;

    public async Task<IReadOnlyList<IndexMonth>?> MonthlyAsync(AdjustmentIndex index, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        if (AdjustmentRules.SeriesOf(index) is not { } series || from > to)
        {
            return null;
        }

        var uri = new Uri(BcbSgs.BaseUrl, BcbSgs.PathFor(series, from, to));
        if (!BcbSgs.Allowed(uri))
        {
            return null;
        }

        var key = "bcb-sgs:" + uri.PathAndQuery;
        if (cache.TryGetValue(key, out IReadOnlyList<IndexMonth>? cached) && cached is not null)
        {
            return cached;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            using var response = await factory.CreateClient(ClientName).GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                LogFailed(logger, series, "HTTP " + (int)response.StatusCode);
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaxBytes)
            {
                LogFailed(logger, series, "resposta grande demais");
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            if (await ReadLimitedAsync(stream, timeout.Token) is not { } body)
            {
                LogFailed(logger, series, "resposta grande demais");
                return null;
            }

            var months = BcbSgs.Parse(body);
            if (months is null)
            {
                LogFailed(logger, series, "formato inesperado");
                return null;
            }

            cache.Set(key, months, CacheFor);
            return months;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException && !cancellationToken.IsCancellationRequested)
        {
            LogFailed(logger, series, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// Handler do cliente do BCB: sem redirect e <b>sem descompressão automática</b> (um gzip pequeno não vira megabytes na memória). O limite de 64 KB vale
    /// para os bytes lidos.
    /// </summary>
    public static SocketsHttpHandler CreateHandler() => new() { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None };

    /// <summary>Lê o corpo em blocos e desiste ao passar de <see cref="MaxBytes"/> (o Content-Length pode faltar ou mentir); nulo = grande demais.</summary>
    public static async Task<string?> ReadLimitedAsync(Stream stream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        var chunk = new byte[8 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Banco Central (SGS {Series}) indisponível: {Reason}. A proposta fica com o índice a informar.")]
    private static partial void LogFailed(ILogger logger, int series, string reason);
}
