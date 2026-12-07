using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Finance.Application.PartnerLimits;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Finance.Endpoints;

/// <summary>
/// Teto de baixas automáticas (INT-18), só na API de pessoas (CA 17: não há rota de integração para o teto).
/// <para>Seção do aplicativo: <c>GET /connected-apps/partners/{clientId}/limits</c> com <c>partner_apps.view</c>; <c>PUT</c> com <c>partner_apps.set_limits</c>, 2FA
/// recente e <c>Idempotency-Key</c> (afrouxar e mexer nos valores conferidos no serviço, CA 30).</para>
/// <para>Fila: <c>/finance/partner-pending-operations</c> com <c>finance.approve</c>; aprovar (individual e em lote) com 2FA recente; aprovar e recusar com
/// <c>Idempotency-Key</c> (CA 8 e 25).</para>
/// </summary>
internal static class PartnerLimitEndpoints
{
    public static IEndpointRouteBuilder MapPartnerLimits(this IEndpointRouteBuilder api)
    {
        var limits = api.MapGroup("/connected-apps/partners/{clientId}/limits").WithTags("Aplicativos conectados")
            .RequireModule(ModuleCatalog.PartnerAppsCode)
            .RequireRateLimiting(BemAqui.BuildingBlocks.Web.ConnectedAppEndpoints.PartnerPagesRateLimitPolicy)
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });

        limits.MapGet(string.Empty, async (string clientId, PartnerLimitService service, CancellationToken ct) => (await service.GetAsync(clientId, ct)).ToHttpResult())
            .RequirePermission("partner_apps.view").WithName("GetPartnerLimits").Produces<PartnerLimitView>();
        limits.MapPut(string.Empty, async (string clientId, PartnerLimitInput input, PartnerLimitService service, CancellationToken ct) =>
                (await service.SaveAsync(clientId, input, ct)).ToHttpResult())
            .RequirePermission("partner_apps.set_limits").RequireRecentTwoFactor().RequireIdempotencyKey().WithName("SavePartnerLimits").Produces<PartnerLimitView>();

        var queue = api.MapGroup("/finance/partner-pending-operations").WithTags("Financeiro").RequireModule("finance")
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });
        queue.MapGet(string.Empty, async (string? clientId, string? status, PartnerPendingOperationService service, CancellationToken ct) =>
                Results.Ok(await service.ListAsync(clientId, status, ct)))
            .RequirePermission("finance.approve").WithName("ListPartnerPendingOperations").Produces<IReadOnlyList<PartnerPendingOperationRow>>();
        queue.MapPost("/{id:guid}/approve", async (Guid id, PartnerPendingOperationService service, CancellationToken ct) => (await service.ApproveAsync(id, ct)).ToHttpResult())
            .RequirePermission("finance.approve").RequireRecentTwoFactor().RequireIdempotencyKey().WithName("ApprovePartnerPendingOperation")
            .Produces<PartnerPendingBatchItem>();
        queue.MapPost("/approve-batch", async (PartnerPendingBatchBody body, PartnerPendingOperationService service, CancellationToken ct) =>
                (await service.ApproveBatchAsync(body, ct)).ToHttpResult())
            .RequirePermission("finance.approve").RequireRecentTwoFactor().RequireIdempotencyKey().WithName("ApprovePartnerPendingOperationsBatch")
            .Produces<IReadOnlyList<PartnerPendingBatchItem>>();
        queue.MapPost("/{id:guid}/reject", async (Guid id, PartnerPendingRejectBody body, PartnerPendingOperationService service, CancellationToken ct) =>
                (await service.RejectAsync(id, body, ct)).ToHttpResult())
            .RequirePermission("finance.approve").RequireIdempotencyKey().WithName("RejectPartnerPendingOperation").Produces<PartnerPendingBatchItem>();
        return api;
    }
}
