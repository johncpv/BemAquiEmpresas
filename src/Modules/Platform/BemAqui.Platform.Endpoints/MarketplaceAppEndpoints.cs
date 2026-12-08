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

        return api;
    }

    private static Guid AdminId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue("sub")!);

    private static string? Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
