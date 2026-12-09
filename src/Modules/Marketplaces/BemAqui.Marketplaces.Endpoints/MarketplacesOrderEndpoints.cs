using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application;
using BemAqui.Marketplaces.Application.Orders;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>Chave "Importar pedidos" da conta (MKT-00j1 CA 2). <c>Version</c> é a da conta lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelAccountImportOrdersRequest(bool Enabled, uint Version);

/// <summary>"Buscar pedido" pelo número do pedido no canal (MKT-00j1 CA 5).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelOrderFetchRequest(string Number);

/// <summary>Página da lista "Pedidos do canal".</summary>
public sealed record ChannelOrdersPageDto(IReadOnlyList<ChannelOrderListItem> Items, int Page, int PageSize, int Total);

/// <summary>
/// Rotas dos pedidos do canal (MKT-00j1 CA 17 e 20), com as três camadas: ver com <c>marketplaces.view</c>; "Buscar pedido", "Tentar de novo" e a chave
/// "Importar pedidos" com <c>marketplaces.edit</c>. Pedido e conta vêm do id da URL, no banco do tenant: de outra empresa, de outra conta ou inexistente, 404.
/// </summary>
internal static class MarketplacesOrderEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesOrderEndpoints(this IEndpointRouteBuilder api)
    {
        var accounts = api.MapGroup("/marketplaces/accounts").WithTags("Canais de venda").RequireModule("marketplaces");
        accounts.MapPut("/{id:guid}/import-orders", async (
                Guid id, ChannelAccountImportOrdersRequest request, ChannelOrderService orders, ChannelAccountService service,
                BemAqui.Marketplaces.Application.Stock.PublishedStockService stock, CancellationToken ct) =>
            {
                var changed = await orders.SetImportOrdersAsync(id, new ChannelAccountImportOrdersInput(request.Enabled, request.Version), ct);
                if (changed.IsFailure)
                {
                    return changed.ToHttpResult();
                }

                if (changed.Value && !request.Enabled)
                {
                    // MKT-00g1 CA 10: "Importar pedidos" desligada leva junto "Enviar estoque"; o alvo deixa de ser exercido.
                    await stock.RecordAccountAsync(id, ct);
                }

                return (await service.GetAsync(id, ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.edit").WithName("SetChannelAccountImportOrders").Produces<ChannelAccountDetail>();
        accounts.MapPost("/{id:guid}/orders/fetch", async (Guid id, ChannelOrderFetchRequest request, ChannelOrderService orders, CancellationToken ct) =>
                (await orders.FetchAsync(new ChannelOrderFetchInput(id, request.Number), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("FetchChannelOrder").Produces<ChannelOrderFetchResult>();

        var group = api.MapGroup("/marketplaces/orders").WithTags("Canais de venda").RequireModule("marketplaces");
        group.MapGet(string.Empty, async (Guid? accountId, string? importState, string? q, int? page, int? pageSize, ChannelOrderService orders, CancellationToken ct) =>
            {
                var list = await orders.ListAsync(new ChannelOrderFilter(accountId, importState, q), new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), ct);
                return Results.Ok(new ChannelOrdersPageDto(list.Items, list.Page, list.PageSize, list.Total));
            })
            .RequirePermission("marketplaces.view").WithName("ListChannelOrders").Produces<ChannelOrdersPageDto>();
        group.MapGet("/{id:guid}", async (Guid id, ChannelOrderService orders, CancellationToken ct) => (await orders.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelOrder").Produces<ChannelOrderDetail>();
        group.MapGet("/by-sales-order/{salesOrderId:guid}", async (Guid salesOrderId, ChannelOrderService orders, CancellationToken ct) =>
                (await orders.GetBySalesOrderAsync(salesOrderId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelOrderBySalesOrder").Produces<ChannelOrderDetail>();
        group.MapPost("/{id:guid}/retry", async (Guid id, ChannelOrderService orders, CancellationToken ct) => (await orders.RetryAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("RetryChannelOrder").Produces<ChannelOrderDetail>();
        return api;
    }
}
