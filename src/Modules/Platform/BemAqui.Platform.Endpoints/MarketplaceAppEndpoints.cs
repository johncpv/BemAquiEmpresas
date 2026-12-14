using System.Security.Claims;
using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Platform.Application.Marketplaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Platform.Endpoints;

/// <summary>"Salvar aplicativo" do canal (MKT-00b1 CA 3). O segredo é só de entrada: vazio mantém o gravado.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveMarketplaceAppRequest(
    string? ClientId,
    string? Secret,
    string? RedirectUri,
    string? Status,
    string? PkceExceptionReason,
    int? MaxAccessLifetimeSeconds,
    int? MaxRefreshLifetimeSeconds,
    string? TotpCode,
    uint Version)
{
    /// <summary>Nunca o segredo nem o código na representação.</summary>
    public override string ToString() => "SaveMarketplaceAppRequest { status = " + Status + " }";

    internal MarketplaceAppInput ToInput() => new(ClientId, Secret, RedirectUri, Status, PkceExceptionReason, MaxAccessLifetimeSeconds, MaxRefreshLifetimeSeconds, TotpCode, Version);
}

/// <summary>"Liberar vendedor" (MKT-00b1 CA 19): motivo obrigatório e o código do 2FA.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseMarketplaceSellerRequest(string? Channel, string? SellerId, string? Reason, string? TotpCode);

/// <summary>"Trocar segredo" (MKT-00b2 CA 12): o segredo novo e o código do 2FA. O segredo é só de entrada.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RotateMarketplaceAppSecretRequest(string? Secret, string? TotpCode)
{
    /// <summary>Nunca o segredo nem o código na representação.</summary>
    public override string ToString() => "RotateMarketplaceAppSecretRequest";
}

/// <summary>"Concluir a troca" e "Retomar" (MKT-00b2): só o código do 2FA.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MarketplaceAppStepUpRequest(string? TotpCode)
{
    public override string ToString() => "MarketplaceAppStepUpRequest";
}

/// <summary>Prévia das origens confiáveis (MKT-00c3): o texto colado. Não grava.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PreviewNoticeSourcesRequest(string? Text);

/// <summary>"Salvar lista" das origens confiáveis (MKT-00c3): o texto, o selo do "Sincronizar" (se a lista veio dele), o 2FA e a versão lida.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveNoticeSourcesRequest(string? Text, string? SyncToken, string? TotpCode, uint Version)
{
    /// <summary>Nunca o código na representação.</summary>
    public override string ToString() => "SaveNoticeSourcesRequest";
}

/// <summary>"Criar usuário de teste" na volta do canal (MKT-000b1): o código e o state do endereço, o tipo (vendedor ou comprador) e o 2FA.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateMarketplaceTestUserRequest(string? Code, string? State, string? Kind, string? TotpCode)
{
    /// <summary>Nunca o código do canal, o state nem o 2FA na representação.</summary>
    public override string ToString() => "CreateMarketplaceTestUserRequest { kind = " + Kind + " }";
}

/// <summary>
/// Plataforma → Canais de venda (MKT-00b1): cadastro do aplicativo do ERP em cada canal e "Liberar vendedor". Só no host da plataforma, com a sessão do super
/// admin e o filtro de origem dos POST e PUT; toda gravação pede o 2FA no ato.
/// </summary>
internal static class MarketplaceAppEndpoints
{
    public static IEndpointRouteBuilder MapMarketplaceAppEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/platform/marketplaces").WithTags("Plataforma").RequireAuthorization(PlatformSessionAuthenticationHandler.Policy)
            .AddEndpointFilter(PlatformAuthEndpoints.RequireSameOriginOnPost);

        group.MapGet("/apps", async (MarketplaceAppAdminService service, CancellationToken ct) => Results.Ok(await service.ListAsync(ct)))
            .WithName("ListMarketplaceApps").Produces<IReadOnlyList<MarketplaceAppRow>>();

        group.MapPut("/apps/{channel}", async (string channel, SaveMarketplaceAppRequest body, ClaimsPrincipal user, HttpContext http, MarketplaceAppAdminService service, CancellationToken ct) =>
                (await service.SaveAsync(AdminId(user), channel, body.ToInput(), Ip(http), ct)).ToHttpResult())
            .WithName("SaveMarketplaceApp").Produces<MarketplaceAppRow>();

        group.MapPost("/apps/{channel}/secret", async (string channel, RotateMarketplaceAppSecretRequest body, ClaimsPrincipal user, HttpContext http, MarketplaceAppAdminService service, CancellationToken ct) =>
                (await service.RotateSecretAsync(AdminId(user), channel, body.Secret, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("RotateMarketplaceAppSecret").Produces<MarketplaceAppRow>();

        group.MapPost("/apps/{channel}/secret/complete", async (string channel, MarketplaceAppStepUpRequest body, ClaimsPrincipal user, HttpContext http, MarketplaceAppAdminService service, CancellationToken ct) =>
                (await service.CompleteRotationAsync(AdminId(user), channel, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("CompleteMarketplaceAppSecretRotation").Produces<MarketplaceAppRow>();

        group.MapPost("/apps/{channel}/resume", async (string channel, MarketplaceAppStepUpRequest body, ClaimsPrincipal user, HttpContext http, MarketplaceAppAdminService service, CancellationToken ct) =>
                (await service.ResumeAppAsync(AdminId(user), channel, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("ResumeMarketplaceApp").Produces<MarketplaceAppRow>();

        group.MapGet("/sellers", async (string? channel, string? sellerId, MarketplaceAppAdminService service, CancellationToken ct) =>
                (await service.LookupSellerAsync(channel, sellerId, ct)).ToHttpResult())
            .WithName("LookupMarketplaceSeller").Produces<MarketplaceSellerLookup>();

        group.MapPost("/sellers/release", async (ReleaseMarketplaceSellerRequest body, ClaimsPrincipal user, HttpContext http, MarketplaceAppAdminService service, CancellationToken ct) =>
                (await service.ReleaseSellerAsync(AdminId(user), body.Channel, body.SellerId, body.Reason, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("ReleaseMarketplaceSeller").Produces<MarketplaceSellerReleaseResult>();

        // MKT-00c3: origens confiáveis dos avisos por canal. Prévia e "Sincronizar" não gravam; salvar pede o 2FA no ato.
        group.MapGet("/notice-sources", async (NoticeSourceAdminService service, CancellationToken ct) => Results.Ok(await service.ListAsync(ct)))
            .WithName("ListMarketplaceNoticeSources").Produces<IReadOnlyList<NoticeSourceRow>>();

        group.MapPost("/notice-sources/{channel}/preview", async (string channel, PreviewNoticeSourcesRequest body, NoticeSourceAdminService service, CancellationToken ct) =>
                (await service.PreviewAsync(channel, body.Text, ct)).ToHttpResult())
            .WithName("PreviewMarketplaceNoticeSources").Produces<NoticeSourcePreview>();

        group.MapPost("/notice-sources/{channel}/sync", async (string channel, ClaimsPrincipal user, NoticeSourceAdminService service, CancellationToken ct) =>
                (await service.SyncAsync(AdminId(user), channel, ct)).ToHttpResult())
            .WithName("SyncMarketplaceNoticeSources").Produces<NoticeSourcePreview>();

        group.MapPut("/notice-sources/{channel}", async (string channel, SaveNoticeSourcesRequest body, ClaimsPrincipal user, HttpContext http, NoticeSourceAdminService service, CancellationToken ct) =>
                (await service.SaveAsync(AdminId(user), channel, new NoticeSourceInput(body.Text, body.SyncToken, body.TotpCode, body.Version), Ip(http), ct)).ToHttpResult())
            .WithName("SaveMarketplaceNoticeSources").Produces<NoticeSourceRow>();

        // MKT-000b1: "Criar usuário de teste". Ver a seção não grava; "Autorizar no canal" devolve a URL e põe o cookie de início (sem efeito no canal);
        // a criação, na volta, pede o 2FA no ato e devolve a senha uma única vez, sem cache. "Tirar da lista" e "Trocar conta dona" pedem o 2FA.
        group.MapGet("/apps/{channel}/test-users", async (string channel, MarketplaceTestUserService service, CancellationToken ct) =>
                (await service.ViewAsync(channel, ct)).ToHttpResult())
            .WithName("GetMarketplaceTestUsers").Produces<MarketplaceTestUsersView>();

        group.MapPost("/apps/{channel}/test-users/authorize", async (string channel, ClaimsPrincipal user, HttpContext http, MarketplaceTestUserService service, CancellationToken ct) =>
            {
                NoStore(http);
                var result = await service.StartAsync(AdminId(user), channel, ct);
                if (result.IsFailure)
                {
                    return result.ToHttpResult();
                }

                http.Response.Cookies.Append(TestUserCookie, result.Value.Binding, TestUserCookieOptions(MarketplaceOwnerStateCodec.Lifetime));
                return Results.Ok(result.Value.Response);
            })
            .WithName("AuthorizeMarketplaceTestUser").Produces<MarketplaceTestUserStartResponse>();

        group.MapPost("/apps/{channel}/test-users", async (string channel, CreateMarketplaceTestUserRequest body, ClaimsPrincipal user, HttpContext http, MarketplaceTestUserService service,
                CancellationToken ct) =>
            {
                NoStore(http);
                var result = await service.CreateAsync(AdminId(user), channel, new MarketplaceTestUserInput(body.Code, body.State, body.Kind, body.TotpCode),
                    http.Request.Cookies[TestUserCookie], Ip(http), ct);
                if (result.IsSuccess)
                {
                    // O código do canal vale uma vez: o cookie de início sai junto com a criação.
                    http.Response.Cookies.Delete(TestUserCookie, TestUserCookieOptions(null));
                }

                return result.ToHttpResult();
            })
            .WithName("CreateMarketplaceTestUser").Produces<MarketplaceTestUserCreatedResponse>();

        group.MapPost("/apps/{channel}/test-users/{id:guid}/remove", async (string channel, Guid id, MarketplaceAppStepUpRequest body, ClaimsPrincipal user, HttpContext http,
                MarketplaceTestUserService service, CancellationToken ct) =>
                (await service.RemoveAsync(AdminId(user), channel, id, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("RemoveMarketplaceTestUser").Produces<MarketplaceTestUsersView>();

        group.MapPost("/apps/{channel}/test-users/owner/reset", async (string channel, MarketplaceAppStepUpRequest body, ClaimsPrincipal user, HttpContext http,
                MarketplaceTestUserService service, CancellationToken ct) =>
                (await service.ResetOwnerAsync(AdminId(user), channel, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("ResetMarketplaceTestUserOwner").Produces<MarketplaceTestUsersView>();

        return api;
    }

    /// <summary>Cookie de início do "Criar usuário de teste" (MKT-000b1): cifrado, <c>HttpOnly</c>, <c>Secure</c>, <c>SameSite=Strict</c>, só no caminho da API da plataforma.</summary>
    public const string TestUserCookie = "__Secure-bq_pa_tu";

    public const string TestUserCookiePath = "/api/v1/platform/marketplaces/apps";

    private static CookieOptions TestUserCookieOptions(TimeSpan? maxAge) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = TestUserCookiePath,
        MaxAge = maxAge,
        IsEssential = true,
    };

    private static void NoStore(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";
    }

    private static Guid AdminId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue("sub")!);

    private static string? Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
