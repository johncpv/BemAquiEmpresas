using System.Security.Claims;
using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Platform.Application.Releases;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Platform.Endpoints;

/// <summary>
/// Liberação da cobrança real e da emissão fiscal pela tela (LIB-01, ADR 0064). No tenant: ver com <c>settings.view</c> ou a leitura do módulo dono; pedir com
/// <c>settings.edit</c>, a prova recente do 2FA e, no serviço, o grupo Proprietário e a ciência. Na plataforma: fila, aba do tenant, aprovar, recusar e suspender,
/// com a sessão do super admin, o filtro de origem e o 2FA no ato (código no corpo). Respostas sem cache.
/// </summary>
internal static class ProductionReleaseEndpoints
{
    public static IEndpointRouteBuilder MapProductionReleaseEndpoints(this IEndpointRouteBuilder api)
    {
        var releases = api.MapGroup("/settings/integrations/releases").RequireModule("settings").WithTags("Configurações")
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });

        var bank = releases.MapGroup("/bank").RequireModule("finance");
        bank.MapGet(string.Empty, async (Guid? bankAccountId, ProductionReleaseRequests service, CancellationToken ct) =>
                (await service.GetAsync(ProductionReleaseKinds.Bank, bankAccountId, ct)).ToHttpResult())
            .RequireAnyPermissionOf("settings.view", "finance.view").WithName("GetBankProductionRelease").Produces<ProductionReleaseView>();
        bank.MapPost(string.Empty, async (ProductionReleaseRequestInput input, ProductionReleaseRequests service, CancellationToken ct) =>
                (await service.RequestAsync(ProductionReleaseKinds.Bank, input.BankAccountId, input.Acknowledged, ct)).ToHttpResult())
            .RequirePermission("settings.edit").RequireRecentTwoFactor().WithName("RequestBankProductionRelease").Produces<ProductionReleaseView>();

        // LIB-02: emissão com valor fiscal, sem conta (o pedido vale para o tenant inteiro); pedir grava também o PDF da contadora do momento.
        var fiscal = releases.MapGroup("/fiscal").RequireModule("fiscal");
        fiscal.MapGet(string.Empty, async (ProductionReleaseRequests service, CancellationToken ct) => (await service.GetAsync(ProductionReleaseKinds.Fiscal, null, ct)).ToHttpResult())
            .RequireAnyPermissionOf("settings.view", "fiscal.view").WithName("GetFiscalProductionRelease").Produces<ProductionReleaseView>();
        fiscal.MapPost(string.Empty, async (FiscalProductionReleaseInput input, ProductionReleaseRequests service, CancellationToken ct) =>
                (await service.RequestAsync(ProductionReleaseKinds.Fiscal, null, input.Acknowledged, ct)).ToHttpResult())
            .RequirePermission("settings.edit").RequireRecentTwoFactor().WithName("RequestFiscalProductionRelease").Produces<ProductionReleaseView>();

        var platform = api.MapGroup("/platform").WithTags("Plataforma").RequireAuthorization(PlatformSessionAuthenticationHandler.Policy)
            .AddEndpointFilter(PlatformAuthEndpoints.RequireSameOriginOnPost);
        platform.MapGet("/releases", async (ProductionReleaseAdmin service, CancellationToken ct) => Results.Ok(await service.QueueAsync(ct)))
            .WithName("ListProductionReleaseRequests").Produces<IReadOnlyList<PlatformReleaseRequestRow>>();
        platform.MapGet("/tenants/{key}/releases", async (string key, ProductionReleaseAdmin service, CancellationToken ct) => (await service.TenantAsync(key, ct)).ToHttpResult())
            .WithName("GetTenantProductionReleases").Produces<PlatformTenantReleases>();
        platform.MapPost("/releases/{id:guid}/approve", async (Guid id, ApproveReleaseRequest body, ClaimsPrincipal user, HttpContext http, ProductionReleaseAdmin service, CancellationToken ct) =>
                AdminId(user) is { } admin ? (await service.ApproveAsync(admin, id, body.TotpCode, Ip(http), ct)).ToHttpResult() : Results.Unauthorized())
            .WithName("ApproveProductionRelease").Produces<PlatformReleaseRequestRow>();
        platform.MapPost("/releases/{id:guid}/refuse", async (Guid id, RefuseReleaseRequest body, ClaimsPrincipal user, HttpContext http, ProductionReleaseAdmin service, CancellationToken ct) =>
                AdminId(user) is { } admin ? (await service.RefuseAsync(admin, id, body.Reason, body.TotpCode, Ip(http), ct)).ToHttpResult() : Results.Unauthorized())
            .WithName("RefuseProductionRelease").Produces<PlatformReleaseRequestRow>();
        platform.MapGet("/releases/{id:guid}/document", async (Guid id, ClaimsPrincipal user, HttpContext http, ProductionReleaseAdmin service, CancellationToken ct) =>
            {
                if (AdminId(user) is not { } admin)
                {
                    return Results.Unauthorized();
                }

                var result = await service.DocumentAsync(admin, id, Ip(http), ct);
                if (result.IsFailure)
                {
                    return result.ToHttpResult();
                }

                AttachmentEndpoints.ApplyDownloadHeaders(http.Response);
                return Results.File(result.Value.Content, "application/pdf", result.Value.FileName);
            })
            .WithName("DownloadProductionReleaseDocument").Produces(StatusCodes.Status200OK, contentType: "application/pdf");
        platform.MapPost("/tenants/{key}/releases/{kind}/suspend", async (string key, string kind, SuspendReleaseRequest body, ClaimsPrincipal user, HttpContext http, ProductionReleaseAdmin service,
                CancellationToken ct) => AdminId(user) is { } admin ? (await service.SuspendAsync(admin, key, kind, body.Reason, body.TotpCode, Ip(http), ct)).ToHttpResult() : Results.Unauthorized())
            .WithName("SuspendProductionRelease").Produces<PlatformTenantReleases>();
        return api;
    }

    private static Guid? AdminId(ClaimsPrincipal user) => Guid.TryParse(user.FindFirstValue("sub"), out var id) ? id : null;

    private static string? Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
