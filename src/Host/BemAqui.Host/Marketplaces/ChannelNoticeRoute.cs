using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Platform.Application.Marketplaces;
using BemAqui.Platform.Contracts;
using Hangfire;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace BemAqui.Host.Marketplaces;

/// <summary>
/// Recepção dos avisos dos canais de venda pelo host de integrações (MKT-00c2, ADR 0060 §4, adendos às ADR 0031 e 0009): <c>POST /webhooks/{canal}</c>,
/// anônima, fora do OpenAPI, sem <c>tenantKey</c>. É um <b>caminho de recepção próprio</b>: depois das recusas por forma (429 pela política própria, 415,
/// 413), o conector lê o aviso e a rota grava <b>só</b> canal, vendedor, tópico e id do recurso na caixa de entrada do catálogo e responde. Não abre escopo de
/// tenant, não consulta módulo, não decifra segredo e não consulta o índice de vendedores; quem leva o aviso à empresa dona é o job de entrega. Todo aviso
/// que passa pela forma recebe a mesma resposta (200, sem corpo) no mesmo tempo mínimo: aceito, repetido, de vendedor desconhecido, de outro aplicativo,
/// ilegível, acima do limite por vendedor ou de endereço fora da lista. O corpo não vai a tabela, log, auditoria nem alerta.
/// </summary>
public static partial class ChannelNoticeRoute
{
    public const string Pattern = "/webhooks/{channel}";

    public const string RateLimitPolicy = "marketplaces-notices";

    public const string ContentType = "application/json";

    /// <summary>O caminho é o dos avisos de canal: exatamente <c>/webhooks/{um segmento}</c> (a rota com <c>tenantKey</c> tem mais segmentos).</summary>
    public static bool IsNoticePath(PathString path)
    {
        var value = path.Value;
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var parts = value.Trim('/').Split('/');
        return parts.Length == 2 && string.Equals(parts[0], "webhooks", StringComparison.OrdinalIgnoreCase) && parts[1].Length > 0;
    }

    public static IEndpointRouteBuilder MapChannelNoticeRoute(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        // Sempre mapeada (a varredura de rotas anônimas a enxerga); o TenantResolutionMiddleware só a deixa passar no host de integrações com a recepção ligada.
        app.MapPost(Pattern, ReceiveAsync)
            .AllowAnonymous().DisableAntiforgery().ExcludeFromDescription()
            .RequireRateLimiting(RateLimitPolicy)
            .WithMetadata(new RequestSizeLimitAttribute(WebhookOptions.MaxBodyBytes))
            .WithName("ReceiveChannelNotice");
        app.Map(Pattern, MethodNotAllowed)
            .AllowAnonymous().DisableAntiforgery().ExcludeFromDescription()
            .RequireRateLimiting(RateLimitPolicy)
            .WithName("ChannelNoticeMethodNotAllowed");
        return app;
    }

    /// <summary>Outro método: 405 sem corpo, com <c>Allow: POST</c>; não toca no catálogo.</summary>
    private static void MethodNotAllowed(HttpContext http)
    {
        PrepareResponse(http);
        http.Response.Headers.Allow = "POST";
        http.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
    }

    /// <summary>O tempo mínimo da resposta: o configurado, nunca acima da metade do menor prazo de resposta declarado pelos conectores (premissa da história).</summary>
    public static TimeSpan MinimumResponse(MarketplaceNoticeOptions options, TimeSpan? shortestDeadline)
    {
        ArgumentNullException.ThrowIfNull(options);
        var configured = TimeSpan.FromMilliseconds(Math.Max(0, options.MinResponseMilliseconds));
        return shortestDeadline is { } deadline && deadline > TimeSpan.Zero && deadline / 2 < configured ? deadline / 2 : configured;
    }

    private static async Task ReceiveAsync(HttpContext http, string channel)
    {
        var services = http.RequestServices;
        var clock = services.GetRequiredService<TimeProvider>();
        var started = clock.GetTimestamp();
        PrepareResponse(http);
        var platform = services.GetRequiredService<IOptions<MarketplacePlatformOptions>>().Value;
        if (platform.NoticesHost is null)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // Recusas por forma (CA 5), na ordem da recepção de hoje: o 429 já saiu na política; 415 e 413 antes de ler o corpo e de tocar no catálogo.
        if (!WebhookEndpointsMediaType.Matches(http.Request.ContentType, ContentType))
        {
            http.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            return;
        }

        if (http.Request.ContentLength > WebhookOptions.MaxBodyBytes)
        {
            http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        var body = await ReadLimitedAsync(http, WebhookOptions.MaxBodyBytes);
        if (body is null)
        {
            http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        var reader = services.GetRequiredService<ChannelNoticeReader>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ChannelNoticeRoute).FullName!);
        var known = reader.IsKnownChannel(channel) ? channel : null;
        string result;
        try
        {
            result = await AcceptAsync(http, channel, body, reader, clock);
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or Microsoft.EntityFrameworkCore.DbUpdateException or TimeoutException or InvalidOperationException)
        {
            // Catálogo fora: 503 para o canal reentregar (aviso aceito nunca é perdido por indisponibilidade nossa). Igual para todo aviso: não é oráculo.
            var failedAfter = clock.GetElapsedTime(started).TotalMilliseconds;
            LogUnavailable(logger, known ?? "-", ex.GetType().Name, failedAfter);
            http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        if (NoticeDiscardReasons.All.Contains(result))
        {
            try
            {
                await services.GetRequiredService<MarketplaceNoticeMonitor>().RecordAsync(known, result, http.RequestAborted);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // B2: falha no alerta (ou requisição abortada) nunca vira 500; o contador já subiu e o alerta sai no próximo descarte. Só o tipo do erro vai ao log.
                LogMonitorFailed(logger, known ?? "-", ex.GetType().Name);
            }
        }

        // Mesmo tempo para todos (CA 7): só responde depois do tempo mínimo, contado da chegada.
        var minimum = MinimumResponse(platform.Notices, reader.ShortestAnswerDeadline());
        var remaining = minimum - clock.GetElapsedTime(started);
        if (remaining > TimeSpan.Zero)
        {
            try
            {
                await Task.Delay(remaining, clock, http.RequestAborted);
            }
            catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
            {
                // B3: o canal desistiu da conexão; não há a quem responder e isso não é erro.
                return;
            }
        }

        // Só o canal (se tem conector) e o resultado de uma lista fixa: nunca vendedor, recurso ou corpo (CA 6).
        var elapsed = clock.GetElapsedTime(started).TotalMilliseconds;
        if (logger.IsEnabled(LogLevel.Information))
        {
            LogReceived(logger, known ?? "-", result, elapsed);
        }
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentLength = 0;
    }

    /// <summary>O caminho de um aviso que passou pela forma. Devolve "aceito", "repetido" ou o motivo do descarte (lista fixa).</summary>
    private static async Task<string> AcceptAsync(HttpContext http, string channel, byte[] body, ChannelNoticeReader reader, TimeProvider clock)
    {
        var services = http.RequestServices;
        if (!reader.IsKnownChannel(channel))
        {
            return NoticeDiscardReasons.UnknownChannel;
        }

        // CA 10: lista de endereços de origem do canal, só em configuração; o endereço real vem do proxy configurado (ForwardedHeaders com KnownProxies).
        if (!services.GetRequiredService<NoticeSourceFilter>().IsAllowed(channel, http.Connection.RemoteIpAddress))
        {
            return NoticeDiscardReasons.SourceNotAllowed;
        }

        var read = reader.Read(channel, body);
        if (read.Status != NoticeReadStatus.Read || read.Notice is not { } notice)
        {
            return NoticeDiscardReasons.Illegible;
        }

        var directory = services.GetRequiredService<IMarketplaceDirectory>();
        if (notice.AppId is not null && !SameApp(notice.AppId, await AppClientIdAsync(services, directory, channel, http.RequestAborted)))
        {
            return NoticeDiscardReasons.OtherApp;
        }

        // CA 9: limite por vendedor, em memória, além do limite por origem. Só depois do filtro de origem e por (origem, vendedor): o id do vendedor é público,
        // então quem forja avisos de outro endereço esgota o próprio limite, nunca o do vendedor legítimo (revisão de segurança M1).
        if (!services.GetRequiredService<NoticeSellerLimiter>().TryAcquire(channel, SourceKey(http.Connection.RemoteIpAddress), notice.SellerId))
        {
            return NoticeDiscardReasons.SellerLimit;
        }

        // Teto global da caixa de entrada (M2): cheia, o aviso não é gravado (mesma resposta), conta como descarte e o alerta avisa. A contagem é limitada e fica 5 s em cache.
        var cap = Math.Max(1, services.GetRequiredService<IOptions<MarketplacePlatformOptions>>().Value.Notices.MaxPendingInbox);
        var cache = services.GetRequiredService<IMemoryCache>();
        var full = await cache.GetOrCreateAsync("mkt-notice-inbox-full", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(5);
            return await directory.NoticeInboxFullAsync(cap, http.RequestAborted);
        });
        if (full)
        {
            return NoticeDiscardReasons.InboxFull;
        }

        var created = await directory.EnqueueNoticeAsync(channel, notice.SellerId, notice.Topic, notice.ResourceId, clock.GetUtcNow(), http.RequestAborted);
        services.GetRequiredService<NoticeDeliveryKicker>().Kick();
        return created ? "aceito" : "repetido";
    }

    /// <summary>O <c>client_id</c> do nosso aplicativo no canal, guardado por um minuto (não é segredo; evita uma leitura do catálogo por aviso).</summary>
    private static async Task<string?> AppClientIdAsync(IServiceProvider services, IMarketplaceDirectory directory, string channel, CancellationToken cancellationToken)
    {
        var cache = services.GetRequiredService<IMemoryCache>();
        return await cache.GetOrCreateAsync("mkt-notice-app:" + channel, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
            return (await directory.AppAsync(channel, cancellationToken))?.ClientId;
        });
    }

    /// <summary>Compara o aplicativo do corpo com o nosso em tempo constante. Sem aplicativo cadastrado, nenhum aviso que diga o aplicativo é aceito.</summary>
    public static bool SameApp(string fromBody, string? ours) =>
        ours is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(fromBody), Encoding.UTF8.GetBytes(ours));

    /// <summary>
    /// A origem como partição de limite: o IP (IPv4 inteiro) ou, no IPv6, só o prefixo /64 (quem tem um bloco /64 não ganha 2^64 partições). Sem endereço, "-".
    /// </summary>
    public static string SourceKey(IPAddress? address)
    {
        if (address is null)
        {
            return "-";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        bytes[8..].Clear();
        return new IPAddress(bytes).ToString() + "/64";
    }

    /// <summary>Resposta sem corpo e sem cache; a página de status padrão não acrescenta nada.</summary>
    private static void PrepareResponse(HttpContext http)
    {
        if (http.Features.Get<IStatusCodePagesFeature>() is { } pages)
        {
            pages.Enabled = false;
        }

        http.Response.Headers.CacheControl = "no-store";
    }

    /// <summary>Lê o corpo com teto: passou de <paramref name="max"/>, para na hora e devolve nulo (413).</summary>
    private static async Task<byte[]?> ReadLimitedAsync(HttpContext http, int max)
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = max;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        try
        {
            int read;
            while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
            {
                if (buffer.Length + read > max)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return null;
        }

        return buffer.ToArray();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Aviso de canal {Channel}: {Result} em {Elapsed:0.0} ms")]
    private static partial void LogReceived(ILogger logger, string channel, string result, double elapsed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Aviso de canal {Channel}: o registro do descarte falhou ({Error}); a resposta segue normal")]
    private static partial void LogMonitorFailed(ILogger logger, string channel, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Aviso de canal {Channel}: catálogo indisponível ({Error}), 503 em {Elapsed:0.0} ms")]
    private static partial void LogUnavailable(ILogger logger, string channel, string error, double elapsed);
}

/// <summary>Conferência do tipo de mídia, igual à da recepção com <c>tenantKey</c>.</summary>
internal static class WebhookEndpointsMediaType
{
    public static bool Matches(string? contentType, string expected) =>
        Microsoft.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out var parsed)
        && string.Equals(parsed.MediaType.Value, expected, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Limite por vendedor dos avisos (MKT-00c2 CA 9): janela fixa de um minuto por (canal, origem, vendedor), em memória, sem consultar o catálogo. Com o teto de chaves
/// atingido (rajada de vendedores inventados), as janelas vencidas saem e, se ainda faltar lugar, todos os vendedores novos dividem uma janela só.
/// </summary>
public sealed class NoticeSellerLimiter(IOptions<MarketplacePlatformOptions> options, TimeProvider clock)
{
    public const int MaxKeys = 100_000;
    private const string Overflow = "*";

    private readonly ConcurrentDictionary<string, Window> _windows = new(StringComparer.Ordinal);

    private sealed class Window
    {
        public DateTimeOffset Start;
        public int Count;
    }

    public bool TryAcquire(string channel, string source, string sellerId)
    {
        var limit = Math.Max(1, options.Value.Notices.PerSellerPerMinute);
        var now = clock.GetUtcNow();
        var key = channel + "|" + source + "|" + sellerId;
        if (!_windows.ContainsKey(key) && _windows.Count >= MaxKeys)
        {
            foreach (var (k, w) in _windows)
            {
                if (now - w.Start >= TimeSpan.FromMinutes(1))
                {
                    _windows.TryRemove(k, out _);
                }
            }

            if (_windows.Count >= MaxKeys)
            {
                key = channel + "|" + Overflow;
            }
        }

        var window = _windows.GetOrAdd(key, _ => new Window { Start = now });
        lock (window)
        {
            if (now - window.Start >= TimeSpan.FromMinutes(1))
            {
                window.Start = now;
                window.Count = 0;
            }

            if (window.Count >= limit)
            {
                return false;
            }

            window.Count++;
            return true;
        }
    }
}

/// <summary>
/// Lista de endereços de origem por canal (MKT-00c2 CA 10), lida da configuração na subida (<c>Marketplaces:Notices:AllowedSources:{canal}</c>): IP ou faixa.
/// Canal sem lista, ou com a lista vazia, não tem filtro. Endereço inválido na configuração derruba a subida (validador da recepção).
/// </summary>
public sealed class NoticeSourceFilter
{
    private readonly Dictionary<string, IReadOnlyList<IPNetwork>> _networks = new(StringComparer.Ordinal);

    public NoticeSourceFilter(IOptions<MarketplacePlatformOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        foreach (var (channel, entries) in options.Value.Notices.AllowedSources)
        {
            var networks = (entries ?? []).Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => TryParse(e, out var n) ? n : (IPNetwork?)null)
                .Where(n => n is not null).Select(n => n!.Value).ToList();
            if (networks.Count > 0)
            {
                _networks[channel] = networks;
            }
        }
    }

    /// <summary>IP (<c>203.0.113.7</c>) ou faixa (<c>203.0.113.0/24</c>), IPv4 ou IPv6.</summary>
    public static bool TryParse(string? value, out IPNetwork network)
    {
        network = default;
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (text.Contains('/', StringComparison.Ordinal))
        {
            return IPNetwork.TryParse(text, out network);
        }

        if (!IPAddress.TryParse(text, out var address))
        {
            return false;
        }

        address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        network = new IPNetwork(address, address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128);
        return true;
    }

    public bool IsAllowed(string channel, IPAddress? address)
    {
        if (!_networks.TryGetValue(channel, out var networks))
        {
            return true;
        }

        if (address is null)
        {
            return false;
        }

        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return networks.Any(n => n.Contains(ip));
    }
}

/// <summary>
/// Acorda o job de entrega quando chega aviso (no máximo um pedido a cada 2 segundos por processo): o aviso não espera o próximo minuto. O job pega as linhas
/// com <c>SKIP LOCKED</c>, então execuções juntas não entregam duas vezes. Falhar ao enfileirar não muda a resposta: o recorrente de cada minuto cobre.
/// </summary>
public sealed class NoticeDeliveryKicker(IServiceProvider services, TimeProvider clock)
{
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(2);

    private long _last = long.MinValue;

    public void Kick()
    {
        var now = clock.GetUtcNow().UtcTicks;
        var last = Interlocked.Read(ref _last);
        if (last != long.MinValue && now - last < MinInterval.Ticks)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _last, now, last) != last)
        {
            return;
        }

        try
        {
            services.GetService<IBackgroundJobClient>()?.Enqueue<MarketplaceNoticeDeliveryJob>(j => j.ExecuteAsync(new MarketplaceNoticeDeliveryArgs(), CancellationToken.None));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // O recorrente de cada minuto entrega; nada a fazer aqui.
        }
    }
}

/// <summary>
/// Confere na subida (<c>ValidateOnStart</c>) a recepção dos avisos quando ligada (MKT-00c2): host de integrações com forma de host e diferente do da
/// plataforma, limites positivos, tempo mínimo entre 0 e 10 s, lote e retenção válidos e lista de endereços legível. Desligada (padrão), nada é exigido.
/// </summary>
public sealed class NoticeOptionsValidator(IOptions<Tenancy.PlatformHostOptions> platform, IHostEnvironment environment, ConnectorRegistry connectors)
    : IValidateOptions<MarketplacePlatformOptions>
{
    public ValidateOptionsResult Validate(string? name, MarketplacePlatformOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var notices = options.Notices;
        if (!notices.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var host = options.NoticesHost;
        if (host is null || !Uri.CheckHostName(host).Equals(UriHostNameType.Dns) || host.Contains(':', StringComparison.Ordinal))
        {
            return ValidateOptionsResult.Fail("Marketplaces:IntegrationsHost precisa ser um nome de host quando Marketplaces__Notices__Enabled=true.");
        }

        if (string.Equals(host, platform.Value.Host?.Trim().TrimEnd('.').ToLowerInvariant(), StringComparison.Ordinal))
        {
            return ValidateOptionsResult.Fail("Marketplaces:IntegrationsHost não pode ser o host da plataforma (Platform__Host): os avisos chegam num host próprio.");
        }

        var problems = new List<string>();
        if (notices.MinResponseMilliseconds is < 0 or > 10_000)
        {
            problems.Add("Marketplaces:Notices:MinResponseMilliseconds precisa estar entre 0 e 10000.");
        }

        if (notices.PerSourcePerMinute < 1 || notices.PerSellerPerMinute < 1 || notices.DiscardAlertThreshold < 1 || notices.DiscardAlertWindowMinutes < 1)
        {
            problems.Add("Os limites e o alerta dos avisos (Marketplaces:Notices) precisam ser maiores que zero.");
        }

        if (notices.DeliveryBatchSize is < 1 or > 1000 || notices.RetentionDays < 1)
        {
            problems.Add("Marketplaces:Notices:DeliveryBatchSize precisa estar entre 1 e 1000 e RetentionDays ser maior que zero.");
        }

        if (notices.MaxPendingInbox < 1 || notices.MaxDeliveryAttempts < 1)
        {
            problems.Add("Marketplaces:Notices:MaxPendingInbox e MaxDeliveryAttempts precisam ser maiores que zero.");
        }

        // M1: em produção o id do vendedor é público e a origem é a única barreira contra aviso forjado; sem a lista, a recepção não liga.
        if (environment.IsProduction())
        {
            foreach (var connector in connectors.Connectors)
            {
                if (!notices.AllowedSources.TryGetValue(connector.Channel, out var allowed) || !(allowed ?? []).Any(e => !string.IsNullOrWhiteSpace(e)))
                {
                    problems.Add($"Marketplaces:Notices:AllowedSources:{connector.Channel} é obrigatório em produção (IP ou faixa de origem do canal) para ligar a recepção dos avisos.");
                }
            }
        }

        foreach (var (channel, entries) in notices.AllowedSources)
        {
            if ((entries ?? []).Any(e => !string.IsNullOrWhiteSpace(e) && !NoticeSourceFilter.TryParse(e, out _)))
            {
                problems.Add($"Marketplaces:Notices:AllowedSources:{channel} tem endereço que não é IP nem faixa.");
            }
        }

        return problems.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(problems);
    }
}
