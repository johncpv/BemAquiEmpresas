using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application.Stock;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>
/// "Aprovar" ou "Descartar" retidos (MKT-00g2 CA 17): os vínculos escolhidos, ou <c>All = true</c> para todos os retidos da conta, com <c>HeldUntil</c> (a retenção
/// mais recente da lista vista, <c>latestHeldAt</c>): retenção nova depois dela responde 409 <c>held_changed</c> (revisão B6).
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HeldStockDecisionRequest(IReadOnlyList<HeldDecisionItem>? Items, bool All = false, DateTimeOffset? HeldUntil = null);

/// <summary>Limites do disjuntor (CA 19): unidades e proporção da alta e o lote por conferência. Nunca desligam: acima do teto ou abaixo do piso, 422.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StockBreakerRequest(int? StockRiseLimitUnits, decimal? StockRiseLimitFactor, int? PublishBatchLimit, uint Version);

/// <summary>
/// Rotas do envio de estoque (MKT-00g2), com as três camadas: ler retidos, limites, histórico e resumo com <c>marketplaces.view</c> (ou approve); "Reenviar estoque" com
/// <c>marketplaces.edit</c>; aprovar, descartar e mudar os limites com <c>marketplaces.approve</c>. Conta, vínculo e anúncio vêm do id da URL, no banco do tenant
/// (de outra empresa ou outra conta: 404). Nada aqui chama o canal: tudo vira pedido na fila.
/// </summary>
internal static class MarketplacesStockSendEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesStockSendEndpoints(this IEndpointRouteBuilder api)
    {
        var root = api.MapGroup("/marketplaces").WithTags("Canais de venda").RequireModule("marketplaces");
        root.MapGet("/stock-send/summary", async (StockSendService service, CancellationToken ct) => Results.Ok(await service.SummaryAsync(ct)))
            .RequireAnyPermission("marketplaces.view", "marketplaces.approve").WithName("GetChannelStockSendSummary").Produces<StockSendSummaryDto>();
        root.MapGet("/stock-held", async (Guid? accountId, int? page, int? pageSize, StockSendService service, CancellationToken ct) =>
                (await service.HeldAsync(accountId, page ?? 1, pageSize ?? 50, ct)).ToHttpResult())
            .RequireAnyPermission("marketplaces.view", "marketplaces.approve").WithName("ListChannelHeldStock").Produces<HeldStockPageDto>();

        var accounts = api.MapGroup("/marketplaces/accounts/{id:guid}").WithTags("Canais de venda").RequireModule("marketplaces");
        accounts.MapPost("/stock-held/approve", async (Guid id, HeldStockDecisionRequest request, StockSendService service, CancellationToken ct) =>
                (await service.ApproveAsync(id, new HeldStockDecisionInput(request.Items, request.All, request.HeldUntil), ct)).ToHttpResult())
            .RequirePermission("marketplaces.approve").WithName("ApproveChannelHeldStock").Produces<HeldStockDecisionDto>();
        accounts.MapPost("/stock-held/discard", async (Guid id, HeldStockDecisionRequest request, StockSendService service, CancellationToken ct) =>
                (await service.DiscardAsync(id, new HeldStockDecisionInput(request.Items, request.All, request.HeldUntil), ct)).ToHttpResult())
            .RequirePermission("marketplaces.approve").WithName("DiscardChannelHeldStock").Produces<HeldStockDecisionDto>();
        accounts.MapPost("/links/{linkId:guid}/resend-stock", async (Guid id, Guid linkId, StockSendService service, CancellationToken ct) =>
            {
                var sent = await service.ResendAsync(id, linkId, ct);
                return sent.IsFailure ? sent.ToHttpResult() : Results.Accepted();
            })
            .RequirePermission("marketplaces.edit").WithName("ResendChannelLinkStock");
        accounts.MapGet("/stock-breaker", async (Guid id, StockSendService service, CancellationToken ct) => (await service.BreakerAsync(id, ct)).ToHttpResult())
            .RequireAnyPermission("marketplaces.view", "marketplaces.approve").WithName("GetChannelStockBreaker").Produces<StockBreakerDto>();
        accounts.MapPut("/stock-breaker", async (Guid id, StockBreakerRequest request, StockSendService service, CancellationToken ct) =>
                (await service.SetBreakerAsync(id, new StockBreakerInput(request.StockRiseLimitUnits ?? 0, request.StockRiseLimitFactor ?? 0m, request.PublishBatchLimit ?? 0,
                    request.Version), ct)).ToHttpResult())
            .RequirePermission("marketplaces.approve").WithName("SetChannelStockBreaker").Produces<StockBreakerDto>();
        accounts.MapGet("/listings/{listingId:guid}/stock-history", async (Guid id, Guid listingId, StockSendService service, CancellationToken ct) =>
                (await service.HistoryAsync(id, listingId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelListingStockHistory").Produces<IReadOnlyList<StockHistoryDto>>();
        return api;
    }
}
