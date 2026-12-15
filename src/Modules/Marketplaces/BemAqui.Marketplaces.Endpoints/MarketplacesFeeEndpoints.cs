using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application;
using BemAqui.Marketplaces.Application.Orders;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>Uma linha de "Onde lançar cada tarifa": o tipo e a conta do plano (vazia = sem conta).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelFeeAccountRequestRow(string Kind, Guid? LedgerAccountId);

/// <summary>"Onde lançar cada tarifa", "Dias para o repasse depois da entrega" e o centro de custo do título contra o canal.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelFeeAccountsRequest(IReadOnlyList<ChannelFeeAccountRequestRow> Rows, int? PayoutDaysAfterDelivery, Guid? CostCenterId);

/// <summary>
/// Rotas das tarifas do pedido e de "Onde lançar cada tarifa" (MKT-00l CA 19 a 22), com as três camadas. Ver com <c>marketplaces.view</c>; "Atualizar tarifas" com
/// <c>marketplaces.edit</c> (só enfileira); editar e confirmar com <c>marketplaces.edit</c> na rota e <c>finance.edit</c> no serviço. Pedido, conta e conta do plano
/// vêm do id, no banco do tenant: inexistente ou de outra empresa, 404. Nenhuma rota aceita título, valor de tarifa ou terceiro no corpo.
/// </summary>
internal static class MarketplacesFeeEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesFeeEndpoints(this IEndpointRouteBuilder api)
    {
        var orders = api.MapGroup("/marketplaces/orders").WithTags("Canais de venda").RequireModule("marketplaces");
        orders.MapGet("/{id:guid}/fees", async (Guid id, ChannelOrderFeesQueries fees, CancellationToken ct) => (await fees.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelOrderFees").Produces<ChannelOrderFeesDto>();
        orders.MapPost("/{id:guid}/fees/refresh", async (Guid id, ChannelOrderFeesQueries fees, CancellationToken ct) => (await fees.RefreshAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("RefreshChannelOrderFees").Produces<ChannelOrderFeesRefresh>();

        var accounts = api.MapGroup("/marketplaces/accounts").WithTags("Canais de venda").RequireModule("marketplaces");
        accounts.MapGet("/{id:guid}/fee-accounts", async (Guid id, ChannelFeeAccountService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelFeeAccounts").Produces<ChannelFeeAccountsDto>();
        accounts.MapPut("/{id:guid}/fee-accounts", async (Guid id, ChannelFeeAccountsRequest request, ChannelFeeAccountService service, CancellationToken ct) =>
                (await service.SaveAsync(id, new ChannelFeeAccountsInput(
                    request.Rows?.Select(r => new ChannelFeeAccountInput(r.Kind, r.LedgerAccountId)).ToList() ?? [], request.PayoutDaysAfterDelivery, request.CostCenterId), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SaveChannelFeeAccounts").Produces<ChannelFeeAccountsDto>();
        accounts.MapPost("/{id:guid}/fee-accounts/confirm", async (Guid id, ChannelFeeAccountService service, CancellationToken ct) => (await service.ConfirmAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("ConfirmChannelFeeAccounts").Produces<ChannelFeeAccountsDto>();
        return api;
    }
}
