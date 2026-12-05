using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>"Ir para o {canal}" (MKT-00b1 CA 8): só o canal. O 2FA no ato vem no token (prova recente). Campo a mais é ignorado: o módulo desligado responde 403 antes.</summary>
public sealed record ConnectStartRequest(string? Channel);

/// <summary>A tela de retorno manda o canal, o <c>code</c> e o <c>state</c> do endereço (CA 13).</summary>
public sealed record ConnectCompleteRequest(string? Channel, string? Code, string? State)
{
    /// <summary>Nunca o código nem o state na representação.</summary>
    public override string ToString() => "ConnectCompleteRequest { channel = " + Channel + " }";
}

/// <summary>
/// "Conectar conta" (MKT-00b1): canais do passo 1, início e conclusão. As três camadas (módulo liberado, módulo no grupo, <c>marketplaces.create</c>), o
/// 2FA no ato no início, limite de taxa por usuário e tenant nas duas pontas e respostas sem cache. A volta do canal cai numa <b>rota de tela</b>
/// (<c>/app/canais/contas/retorno</c>), que chama a conclusão com a sessão: a API nunca é destino de redirecionamento.
/// </summary>
internal static class MarketplacesAuthorizationEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesAuthorizationEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/marketplaces").WithTags("Canais de venda").RequireModule("marketplaces");

        group.MapGet("/connect/channels", async (ChannelAuthorizationService service, CancellationToken ct) => Results.Ok(await service.ChannelsAsync(ct)))
            .RequirePermission("marketplaces.create").WithName("ListConnectChannels").Produces<IReadOnlyList<ConnectChannelOption>>();

        group.MapPost("/oauth/start", async (ConnectStartRequest request, HttpContext http, ChannelAuthorizationService service, CancellationToken ct) =>
            {
                NoStore(http);
                var result = await service.StartAsync(request.Channel, http.Request.Host.Host, ct);
                if (result.IsFailure)
                {
                    return result.Error!.ToProblem();
                }

                http.Response.Cookies.Append(ChannelAuthorizationService.BrowserCookie, result.Value.BrowserBinding, new CookieOptions
                {
                    HttpOnly = true,
                    Secure = true,
                    SameSite = SameSiteMode.Lax,
                    Path = ChannelAuthorizationService.CompletePath,
                    MaxAge = Domain.OAuthState.Lifetime,
                    IsEssential = true,
                });
                return Results.Ok(result.Value.Response);
            })
            .RequirePermission("marketplaces.create").RequireRecentTwoFactor().RequireRateLimiting(ChannelAuthorizationService.StartRateLimitPolicy)
            .WithName("StartChannelConnection").Produces<ConnectStartResponse>();

        group.MapPost("/oauth/complete", async (ConnectCompleteRequest request, HttpContext http, ChannelAuthorizationService service, CancellationToken ct) =>
            {
                NoStore(http);
                var cookie = http.Request.Cookies[ChannelAuthorizationService.BrowserCookie];
                var result = await service.CompleteAsync(new ConnectCompleteInput(request.Channel, request.Code, request.State), cookie, ct);
                if (result.IsFailure && result.Error!.Code == ChannelAuthorizationService.InvalidStateCode)
                {
                    // CA 11 e 14: a mesma resposta 400 para todo state inválido (e para o cookie de início ausente ou trocado).
                    var extensions = new Dictionary<string, object?> { ["code"] = ChannelAuthorizationService.InvalidStateCode };
                    foreach (var (key, value) in result.Error.Data ?? new Dictionary<string, object?>())
                    {
                        extensions[key] = value;
                    }

                    return Results.Problem(detail: result.Error.Message, statusCode: StatusCodes.Status400BadRequest, title: "Requisição inválida", extensions: extensions);
                }

                if (result.IsSuccess)
                {
                    http.Response.Cookies.Delete(ChannelAuthorizationService.BrowserCookie, new CookieOptions { Path = ChannelAuthorizationService.CompletePath, Secure = true, HttpOnly = true });
                }

                return result.ToHttpResult();
            })
            .RequirePermission("marketplaces.create").RequireRateLimiting(ChannelAuthorizationService.CompleteRateLimitPolicy)
            .WithName("CompleteChannelConnection").Produces<ConnectCompleteResponse>();

        return api;
    }

    private static void NoStore(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";
    }
}
