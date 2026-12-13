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

/// <summary>"Vincular agora" (MKT-00j2 CA 8): o anúncio (e a variação) da linha do pedido e o produto.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelOrderLinkRequest(string ListingExternalId, string? VariationExternalId, Guid ProductId, string? UnitsPerSale);

/// <summary>"Completar o cadastro do comprador" (MKT-00j2 CA 5).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelBuyerCompleteRequest(
    string Name, string Document, string? Zip, string? Street, string? Number, string? Complement, string? District, string? City, string? State, string? IbgeCode);

/// <summary>Parâmetros dos pedidos dos canais (MKT-00j2 CA 9 e 10).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelOrderSettingsRequest(bool GenericProductEnabled, Guid? GenericProductId, int DeadlineWarningHours, uint? Version);

/// <summary>Correção do endereço de entrega (MKT-00o CA 5).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelDeliveryRequest(
    string? Recipient, string? Zip, string? Street, string? Number, string? Complement, string? District, string? City, string? State, string? IbgeCode, string? Notes);

/// <summary>Prazo de eliminação do dado do comprador, um por empresa (MKT-00o CA 6).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BuyerDataRetentionRequest(int Days, uint? Version);

/// <summary>Página das Pendências.</summary>
/// <summary>Página da fila de pendências; <c>More</c> é quantas ficaram além do teto da fila ("e mais N": filtre por conta, canal ou tipo).</summary>
public sealed record ChannelPendingsPageDto(IReadOnlyList<ChannelPendingItem> Items, int Page, int PageSize, int Total, int More);

/// <summary>Página da lista "Pedidos do canal".</summary>
public sealed record ChannelOrdersPageDto(IReadOnlyList<ChannelOrderListItem> Items, int Page, int PageSize, int Total);

/// <summary>Página das Ocorrências (MKT-00k1 CA 22).</summary>
public sealed record ChannelIncidentsPageDto(IReadOnlyList<ChannelIncidentRow> Items, int Page, int PageSize, int Total);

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
        group.MapGet(string.Empty, async (
                Guid? accountId, string? importState, string? q, string? pendingKind, int? page, int? pageSize, ChannelOrderService orders, CancellationToken ct) =>
            {
                var list = await orders.ListAsync(new ChannelOrderFilter(accountId, importState, q, pendingKind), new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), ct);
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
        group.MapPost("/{id:guid}/link", async (Guid id, ChannelOrderLinkRequest request, ChannelOrderPendingService pendings, CancellationToken ct) =>
                (await pendings.LinkAsync(id, new ChannelOrderLinkInput(request.ListingExternalId, request.VariationExternalId, request.ProductId, request.UnitsPerSale), ct))
                .ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("LinkChannelOrderLine").Produces<ChannelOrderActionResult>();
        group.MapPost("/{id:guid}/use-generic", async (Guid id, ChannelOrderPendingService pendings, CancellationToken ct) =>
                (await pendings.UseGenericAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("ApplyGenericProductToChannelOrder").Produces<ChannelOrderActionResult>();
        group.MapPost("/{id:guid}/buyer", async (Guid id, ChannelBuyerCompleteRequest request, ChannelOrderPendingService pendings, CancellationToken ct) =>
                (await pendings.CompleteBuyerAsync(id, new ChannelBuyerCompleteInput(request.Name, request.Document, request.Zip, request.Street, request.Number,
                    request.Complement, request.District, request.City, request.State, request.IbgeCode), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("CompleteChannelOrderBuyer").Produces<ChannelOrderActionResult>();

        // MKT-00o CA 4 e 5: o comprador completo só com view_buyer_data; a entrega (documento sempre mascarado), a etiqueta e a correção com ship ou view_buyer_data.
        // Cada leitura grava SensitiveRead. Pedido de outra empresa, de outra conta ou inexistente: 404.
        group.MapGet("/{id:guid}/buyer", async (Guid id, BuyerDataService buyers, CancellationToken ct) => (await buyers.GetBuyerAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view_buyer_data").WithName("GetChannelOrderBuyer").Produces<ChannelBuyerFullView>();
        group.MapGet("/{id:guid}/delivery", async (Guid id, BuyerDataService buyers, CancellationToken ct) => (await buyers.GetDeliveryAsync(id, ct)).ToHttpResult())
            .RequireAnyPermission("marketplaces.ship", "marketplaces.view_buyer_data").WithName("GetChannelOrderDelivery").Produces<ChannelDeliveryView>();
        group.MapPut("/{id:guid}/delivery", async (Guid id, ChannelDeliveryRequest request, BuyerDataService buyers, CancellationToken ct) =>
                (await buyers.UpdateDeliveryAsync(id, new ChannelDeliveryInput(request.Recipient, request.Zip, request.Street, request.Number, request.Complement, request.District,
                    request.City, request.State, request.IbgeCode, request.Notes), ct)).ToHttpResult())
            // Revisão B3: corrigir o endereço é de quem despacha (só ship); ver o dado inteiro não dá direito de mudar a entrega.
            .RequirePermission("marketplaces.ship").WithName("UpdateChannelOrderDelivery").Produces<ChannelDeliveryView>();
        group.MapPost("/{id:guid}/label", async (Guid id, BuyerDataService buyers, CancellationToken ct) => (await buyers.LabelAsync(id, ct)).ToHttpResult())
            .RequireAnyPermission("marketplaces.ship", "marketplaces.view_buyer_data").WithName("PrintChannelOrderLabel").Produces<bool>();

        // MKT-00o CA 6: o prazo de eliminação do dado do comprador, um por empresa.
        var retention = api.MapGroup("/marketplaces/buyer-data-retention").WithTags("Canais de venda").RequireModule("marketplaces");
        retention.MapGet(string.Empty, async (BuyerDataService buyers, CancellationToken ct) => Results.Ok(await buyers.GetRetentionAsync(ct)))
            .RequirePermission("marketplaces.view").WithName("GetBuyerDataRetention").Produces<BuyerDataRetentionView>();
        retention.MapPut(string.Empty, async (BuyerDataRetentionRequest request, BuyerDataService buyers, CancellationToken ct) =>
                (await buyers.SaveRetentionAsync(new BuyerDataRetentionInput(request.Days, request.Version), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SaveBuyerDataRetention").Produces<BuyerDataRetentionView>();

        // MKT-00j2 CA 11 a 13, 17 e 20: as Pendências e as saídas que não dependem do Estoque nem do Compras.
        var pendingGroup = api.MapGroup("/marketplaces/pendings").WithTags("Canais de venda").RequireModule("marketplaces");
        pendingGroup.MapGet(string.Empty, async (Guid? accountId, string? kind, Guid? channelOrderId, string? channel, int? page, int? pageSize, ChannelOrderPendingService pendings,
                CancellationToken ct) =>
            {
                var list = await pendings.ListAsync(new ChannelPendingFilter(accountId, kind, channelOrderId, channel), new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), ct);
                return Results.Ok(new ChannelPendingsPageDto(list.Page.Items, list.Page.Page, list.Page.PageSize, list.Page.Total, list.More));
            })
            .RequirePermission("marketplaces.view").WithName("ListChannelPendings").Produces<ChannelPendingsPageDto>();
        pendingGroup.MapGet("/summary", async (ChannelOrderPendingService pendings, CancellationToken ct) => Results.Ok(await pendings.SummaryAsync(ct)))
            .RequirePermission("marketplaces.view").WithName("GetChannelPendingsSummary").Produces<ChannelPendingSummary>();
        pendingGroup.MapPost("/{id:guid}/seen", async (Guid id, ChannelOrderPendingService pendings, CancellationToken ct) => (await pendings.MarkSeenAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("MarkChannelPendingSeen").Produces<ChannelPendingItem>();
        pendingGroup.MapPost("/{id:guid}/done", async (Guid id, ChannelOrderPendingService pendings, CancellationToken ct) => (await pendings.MarkDoneAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("MarkChannelPendingDone").Produces<ChannelPendingItem>();

        // MKT-00k1 CA 13 a 17, 19 e 22: as Ocorrências (do canal e tarefas do pedido). Tudo pelo id: outra conta ou outra empresa = 404.
        var incidentGroup = api.MapGroup("/marketplaces/incidents").WithTags("Canais de venda").RequireModule("marketplaces");
        incidentGroup.MapGet(string.Empty, async (string? view, Guid? accountId, Guid? channelOrderId, int? page, int? pageSize, ChannelIncidentService incidents, CancellationToken ct) =>
            {
                var list = await incidents.ListAsync(new ChannelIncidentFilter(view, accountId, channelOrderId), new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), ct);
                return Results.Ok(new ChannelIncidentsPageDto(list.Items, list.Page, list.PageSize, list.Total));
            })
            .RequirePermission("marketplaces.view").WithName("ListChannelIncidents").Produces<ChannelIncidentsPageDto>();
        incidentGroup.MapPost("/{id:guid}/complete", async (Guid id, Guid? accountId, ChannelIncidentService incidents, CancellationToken ct) =>
                (await incidents.CompleteIncidentAsync(id, accountId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("CompleteChannelIncidentTask").Produces<ChannelIncidentActionResult>();
        incidentGroup.MapPost("/tasks/{id:guid}/complete", async (Guid id, Guid? accountId, ChannelIncidentService incidents, CancellationToken ct) =>
                (await incidents.CompleteTaskAsync(id, accountId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("CompleteChannelOrderTask").Produces<ChannelIncidentActionResult>();
        // Revisão A1 e A2: o clique da pessoa que estorna a venda do pedido cancelado ou devolvido no canal depois do envio.
        incidentGroup.MapPost("/tasks/{id:guid}/confirm-cancel", async (Guid id, Guid? accountId, ChannelIncidentService incidents, CancellationToken ct) =>
                (await incidents.ConfirmCancellationAsync(id, accountId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("ConfirmChannelOrderCancellation").Produces<ChannelIncidentActionResult>();
        group.MapGet("/{id:guid}/incidents", async (Guid id, Guid? accountId, ChannelIncidentService incidents, CancellationToken ct) =>
                (await incidents.ForOrderAsync(id, accountId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelOrderIncidents").Produces<ChannelOrderIncidentsView>();

        var settings = api.MapGroup("/marketplaces/order-settings").WithTags("Canais de venda").RequireModule("marketplaces");
        settings.MapGet(string.Empty, async (ChannelOrderPendingService pendings, CancellationToken ct) => Results.Ok(await pendings.GetSettingsAsync(ct)))
            .RequirePermission("marketplaces.view").WithName("GetChannelOrderSettings").Produces<ChannelOrderSettingsDto>();
        settings.MapPut(string.Empty, async (ChannelOrderSettingsRequest request, ChannelOrderPendingService pendings, CancellationToken ct) =>
                (await pendings.SaveSettingsAsync(new ChannelOrderSettingsInput(request.GenericProductEnabled, request.GenericProductId, request.DeadlineWarningHours, request.Version), ct))
                .ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SaveChannelOrderSettings").Produces<ChannelOrderSettingsDto>();
        return api;
    }
}
