using System.Security.Cryptography;
using System.Text;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Tenancy;
using BemAqui.Marketplaces.Application.Authorization;
using BemAqui.Platform.Application.Marketplaces;
using BemAqui.Platform.Contracts;
using Microsoft.Extensions.Options;

namespace BemAqui.Host.Marketplaces;

/// <summary>
/// Roteador central da volta da autorização dos canais de venda (MKT-00c1, ADR 0060 §4, adendo à ADR 0009). Mora no host de integrações
/// (<c>Marketplaces:IntegrationsHost</c>), único para todas as empresas, e só confere e encaminha: lê o <c>state</c> assinado, confere o canal e o tenant
/// ativo no catálogo e manda a pessoa (302) para a <b>rota de tela</b> <c>/app/canais/contas/retorno</c> do host do tenant sob o domínio da plataforma.
/// Não troca o código, não consome o <c>state</c>, não grava nada e não abre banco de tenant; o uso único e o cookie de início são conferidos no host do
/// tenant pela conclusão (MKT-00b1). Nada da requisição decide o destino (S-5): o host vem só do catálogo.
/// </summary>
public static partial class ChannelCallbackRouter
{
    /// <summary>A rota anônima do roteador (fora do OpenAPI, sem cookie e sem CSRF).</summary>
    public const string Pattern = "/oauth/{channel}/callback";

    /// <summary>A rota de tela que conclui a volta com a sessão (revisão §7). Nunca uma rota da API.</summary>
    public const string ReturnPath = "/app/canais/contas/retorno";

    /// <summary>
    /// A rota de tela da plataforma que conclui a autorização do dono do aplicativo ("Criar usuário de teste", MKT-000b1). O host é o da plataforma, da
    /// configuração; nunca da requisição.
    /// </summary>
    public const string OwnerReturnPath = "/plataforma/canais-de-venda";

    /// <summary>Política de limite de taxa própria do roteador, por IP real.</summary>
    public const string RateLimitPolicy = "marketplaces-callback-router";

    /// <summary>Teto da query string inteira aceita (o <c>state</c> tem até 1.024 caracteres e o <c>code</c> até 2.048).</summary>
    public const int MaxQueryLength = 4096;

    /// <summary>Códigos neutros que seguem para a tela de retorno quando o canal volta com erro. Nenhum texto do canal é repassado (CA 8).</summary>
    public const string DeniedCode = "access_denied";

    public const string ChannelErrorCode = "channel_error";

    /// <summary>Parâmetros com cara de destino: presentes na volta, a resposta é a página de erro, sem redirecionar (CA 6). O destino nunca vem da requisição.</summary>
    public static readonly IReadOnlySet<string> DestinationParameters = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "redirect", "redirect_uri", "redirect_url", "redirectUrl", "return", "return_to", "returnTo", "returnUrl", "return_url", "next", "url", "uri",
        "destination", "dest", "target", "continue", "goto", "host", "domain", "callback",
    };

    /// <summary>O caminho é o do roteador: exatamente <c>/oauth/{um segmento}/callback</c>.</summary>
    public static bool IsRouterPath(PathString path)
    {
        var value = path.Value;
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var parts = value.Trim('/').Split('/');
        return parts.Length == 3
            && string.Equals(parts[0], "oauth", StringComparison.OrdinalIgnoreCase)
            && parts[1].Length > 0
            && string.Equals(parts[2], "callback", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Código neutro da lista fixa para o erro do canal: a recusa da pessoa vira <see cref="DeniedCode"/>; qualquer outro, <see cref="ChannelErrorCode"/>.</summary>
    public static string NeutralError(string? error) => string.Equals(error, DeniedCode, StringComparison.Ordinal) ? DeniedCode : ChannelErrorCode;

    /// <summary>
    /// Destino aceito (CA 6, S-5): host sob o domínio da plataforma pela regra única e diferente do host de integrações e do da plataforma. Qualquer outro, nulo.
    /// </summary>
    public static bool IsSafeDestination(string? host, string platformDomain, string? integrationsHost, string? platformHost) =>
        MarketplaceAppRules.IsUnderPlatformDomain(host, platformDomain)
        && !string.Equals(host, Normalize(integrationsHost), StringComparison.Ordinal)
        && !string.Equals(host, Normalize(platformHost), StringComparison.Ordinal);

    /// <summary>URL de destino da volta com o código: a rota de tela do host do tenant, com o canal, o <c>code</c> e o <c>state</c> como vieram.</summary>
    public static string ReturnUrl(string host, string channel, string code, string state) =>
        "https://" + host + ReturnPath + "?channel=" + Uri.EscapeDataString(channel) + "&code=" + Uri.EscapeDataString(code) + "&state=" + Uri.EscapeDataString(state);

    /// <summary>URL de destino da volta com erro do canal: só o canal e o código neutro.</summary>
    public static string ErrorUrl(string host, string channel, string neutralError) =>
        "https://" + host + ReturnPath + "?channel=" + Uri.EscapeDataString(channel) + "&error=" + Uri.EscapeDataString(neutralError);

    /// <summary>Volta da autorização do dono do aplicativo (MKT-000b1): a tela "Canais de venda" da plataforma, com o canal e o <c>code</c> e o <c>state</c> como vieram.</summary>
    public static string OwnerReturnUrl(string platformHost, string channel, string code, string state) =>
        "https://" + platformHost + OwnerReturnPath + "?channel=" + Uri.EscapeDataString(channel) + "&code=" + Uri.EscapeDataString(code) + "&state=" + Uri.EscapeDataString(state);

    /// <summary>Volta com erro do canal na autorização do dono: só o canal e o código neutro.</summary>
    public static string OwnerErrorUrl(string platformHost, string channel, string neutralError) =>
        "https://" + platformHost + OwnerReturnPath + "?channel=" + Uri.EscapeDataString(channel) + "&error=" + Uri.EscapeDataString(neutralError);

    private static string? Normalize(string? host) => string.IsNullOrWhiteSpace(host) ? null : host.Trim().TrimEnd('.').ToLowerInvariant();

    public static IEndpointRouteBuilder MapChannelCallbackRouter(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        // Sempre mapeada; o TenantResolutionMiddleware só a deixa passar no host de integrações com o roteador ligado (404 em todo o resto).
        app.MapGet(Pattern, CallbackAsync).AllowAnonymous().ExcludeFromDescription().RequireRateLimiting(RateLimitPolicy).WithName("ChannelCallbackRouter");
        return app;
    }

    private static async Task<IResult> CallbackAsync(
        string channel,
        HttpContext http,
        OAuthStateCodec codec,
        MarketplaceOwnerStateCodec ownerCodec,
        ITenantDirectory tenants,
        IMarketplaceDirectory directory,
        IOptions<MarketplacePlatformOptions> marketplaces,
        IOptions<PlatformHostOptions> platform,
        ILoggerFactory loggers)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        var options = marketplaces.Value;
        if (options.RouterHost is null)
        {
            return Results.NotFound();
        }

        var logger = loggers.CreateLogger(typeof(ChannelCallbackRouter).FullName!);
        var query = http.Request.Query;
        if (http.Request.QueryString.Value is { Length: > MaxQueryLength })
        {
            return Refuse(logger, "consulta grande demais");
        }

        if (query.Keys.Any(DestinationParameters.Contains))
        {
            return Refuse(logger, "parâmetro de destino");
        }

        if (!BemAqui.Marketplaces.Domain.ChannelValues.IsChannelCode(channel) || !Single(query, "state", out var state) || !Single(query, "code", out var code)
            || !Single(query, "error", out var error))
        {
            return Refuse(logger, "forma");
        }

        if (error is null && code is not { Length: > 0 and <= ChannelAuthorizationService.CodeMaxLength })
        {
            return Refuse(logger, "sem código");
        }

        if (codec.Read(state) is not { } payload)
        {
            // "Criar usuário de teste" (MKT-000b1): o state da plataforma, de propósito próprio, volta para a tela da plataforma, no host da configuração.
            if (ownerCodec.ReadState(state) is { } owner && string.Equals(owner.Channel, channel, StringComparison.Ordinal)
                && Normalize(platform.Value.Host) is { Length: > 0 } platformHost && !string.Equals(platformHost, Normalize(options.RouterHost), StringComparison.Ordinal))
            {
                return Results.Redirect(error is not null ? OwnerErrorUrl(platformHost, channel, NeutralError(error)) : OwnerReturnUrl(platformHost, channel, code!, state!));
            }

            return Refuse(logger, "state");
        }

        if (!string.Equals(payload.Channel, channel, StringComparison.Ordinal))
        {
            return Refuse(logger, "state");
        }

        var tenant = await tenants.FindAsync(payload.TenantId, http.RequestAborted);
        if (tenant is null || tenant.Status != TenantStatus.Active)
        {
            return Refuse(logger, "empresa");
        }

        var host = await directory.PlatformHostAsync(payload.TenantId, http.RequestAborted);
        if (host is null || !IsSafeDestination(host, options.PlatformDomain, options.RouterHost, platform.Value.Host))
        {
            return Refuse(logger, "destino");
        }

        // Volta com erro do canal (CA 8): só o código neutro segue; error_description e qualquer outro texto do canal ficam para trás.
        return Results.Redirect(error is not null ? ErrorUrl(host, channel, NeutralError(error)) : ReturnUrl(host, channel, code!, state!));
    }

    /// <summary>Lê um parâmetro que pode faltar, mas nunca vir repetido; vazio conta como ausente.</summary>
    private static bool Single(IQueryCollection query, string key, out string? value)
    {
        value = null;
        if (!query.TryGetValue(key, out var values))
        {
            return true;
        }

        if (values.Count != 1)
        {
            return false;
        }

        value = string.IsNullOrEmpty(values[0]) ? null : values[0];
        return true;
    }

    private static IResult Refuse(ILogger logger, string reason)
    {
        // Só o motivo, de uma lista fixa: nunca o código, o state nem o que veio do canal (CA 9).
        LogRefused(logger, reason);
        return ChannelCallbackErrorPage.Result;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Roteador de canais: volta recusada ({Motivo})")]
    private static partial void LogRefused(ILogger logger, string motivo);
}

/// <summary>
/// Página de erro do roteador (CA 7 e 12): HTML estático em português, sem nenhum dado da requisição, igual para todo caso recusado, legível a 400 px, em
/// tema fixo com as cores do tema claro como variáveis CSS. A CSP da página só libera o próprio estilo, pelo hash.
/// </summary>
public static class ChannelCallbackErrorPage
{
    public const string Title = "O link expirou";

    public const string Message = "O link expirou. Por segurança ele vale por poucos minutos.";

    public const string Path = "Volte ao sistema e comece de novo em Canais de venda → Contas.";

    public const string Style =
        ":root{--background:#e9edf1;--foreground:#14202b;--card:#ffffff;--border:#d6dce2;--muted-foreground:#5a6774;--primary:#2148c0}"
        + "*{box-sizing:border-box}"
        + "body{margin:0;min-height:100vh;display:flex;align-items:center;justify-content:center;padding:16px;background:var(--background);color:var(--foreground);"
        + "font-family:Archivo,system-ui,-apple-system,'Segoe UI',Roboto,sans-serif;line-height:1.5}"
        + "main{width:100%;max-width:440px;background:var(--card);border:1px solid var(--border);border-top:4px solid var(--primary);border-radius:8px;padding:24px}"
        + "h1{margin:0 0 8px;font-size:1.25rem}p{margin:0 0 8px}.passo{color:var(--muted-foreground);font-size:.95rem}";

    public static readonly string Html =
        "<!DOCTYPE html><html lang=\"pt-BR\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
        + "<meta name=\"robots\" content=\"noindex\"><title>" + Title + " · BemAqui</title><style>" + Style + "</style></head><body><main role=\"alert\">"
        + "<h1>" + Title + "</h1><p>" + Message + "</p><p class=\"passo\">" + Path + "</p></main></body></html>";

    /// <summary>CSP própria: nada além do estilo da página (pelo hash), sem script, sem formulário, sem quadro.</summary>
    public static readonly string ContentSecurityPolicy =
        "default-src 'none'; style-src 'sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Style)))
        + "'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    public static IResult Result { get; } = new PageResult();

    private sealed class PageResult : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);
            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            httpContext.Response.ContentType = "text/html; charset=utf-8";
            httpContext.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
            httpContext.Response.Headers.CacheControl = "no-store";
            httpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
            await httpContext.Response.WriteAsync(Html, Encoding.UTF8, httpContext.RequestAborted);
        }
    }
}

/// <summary>
/// Confere na subida (<c>ValidateOnStart</c>) a configuração do roteador quando ele está ligado (MKT-00c1): host de integrações com forma de host e diferente
/// do host da plataforma, domínio da plataforma preenchido e limite de taxa positivo. Desligado (padrão), nada é exigido e a API sobe como antes.
/// </summary>
public sealed class CallbackRouterOptionsValidator(IOptions<PlatformHostOptions> platform) : IValidateOptions<MarketplacePlatformOptions>
{
    public ValidateOptionsResult Validate(string? name, MarketplacePlatformOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.CallbackRouterEnabled)
        {
            return ValidateOptionsResult.Success;
        }

        var host = options.RouterHost;
        if (host is null || !Uri.CheckHostName(host).Equals(UriHostNameType.Dns) || host.Contains(':', StringComparison.Ordinal))
        {
            return ValidateOptionsResult.Fail("Marketplaces:IntegrationsHost (variável Marketplaces__IntegrationsHost) precisa ser um nome de host quando Marketplaces__CallbackRouterEnabled=true.");
        }

        if (string.Equals(host, platform.Value.Host?.Trim().TrimEnd('.').ToLowerInvariant(), StringComparison.Ordinal))
        {
            return ValidateOptionsResult.Fail("Marketplaces:IntegrationsHost não pode ser o host da plataforma (Platform__Host): o roteador é um host próprio.");
        }

        if (string.IsNullOrWhiteSpace(options.PlatformDomain))
        {
            return ValidateOptionsResult.Fail("Marketplaces:PlatformDomain (variável Marketplaces__PlatformDomain) é obrigatório com o roteador ligado.");
        }

        return options.CallbackRouterPerMinute < 1
            ? ValidateOptionsResult.Fail("Marketplaces:CallbackRouterPerMinute precisa ser maior que zero.")
            : ValidateOptionsResult.Success;
    }
}
