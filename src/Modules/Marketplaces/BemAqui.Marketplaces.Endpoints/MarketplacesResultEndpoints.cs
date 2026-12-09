using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Export;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>"Imposto estimado sobre a venda (%)" da conta (MKT-00n CA 11). Vazio apaga. <c>Version</c> é a da conta lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelEstimatedTaxRequest(decimal? Percent, uint Version);

/// <summary>
/// Rotas do Resultado do canal (MKT-00n), todas com as três camadas e <b>só leitura</b> (exceto o parâmetro do imposto estimado, com <c>marketplaces.edit</c>). Ver com
/// <c>marketplaces.view</c>; custo, margem, tarifas, imposto e sobra só saem com <c>sales.view_cost</c> (decidido no serviço, CA 19). Conta e produto vêm do id, no
/// banco do tenant: inexistente ou de outra empresa, 404; o período tem teto e as visões longas são paginadas (CA 20). Nada do comprador.
/// </summary>
internal static class MarketplacesResultEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesResultEndpoints(this IEndpointRouteBuilder api)
    {
        var results = api.MapGroup("/marketplaces/results").WithTags("Canais de venda").RequireModule("marketplaces");
        results.MapGet(string.Empty, async (DateOnly? from, DateOnly? to, Guid? accountId, ChannelResultService service, CancellationToken ct) =>
                (await service.SummaryAsync(new ChannelResultFilter(from, to, accountId), ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelResult").Produces<ChannelResultDto>();
        results.MapGet("/month", async (ChannelResultService service, CancellationToken ct) => Results.Ok(await service.MonthAsync(ct)))
            .RequirePermission("marketplaces.view").WithName("GetChannelResultMonth").Produces<ChannelResultMonthDto>();
        results.MapGet("/accounts", async (DateOnly? from, DateOnly? to, Guid? accountId, ChannelResultService service, CancellationToken ct) =>
                (await service.AccountsAsync(new ChannelResultFilter(from, to, accountId), ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelResultAccounts").Produces<IReadOnlyList<ChannelResultAccountRow>>();
        results.MapGet("/products", async (DateOnly? from, DateOnly? to, Guid? accountId, Guid? productId, string? only, int? page, int? pageSize, ChannelResultService service,
                CancellationToken ct) => (await service.ProductsAsync(new ChannelResultFilter(from, to, accountId, productId, only),
                new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelResultProducts").Produces<ChannelResultProductsPage>();
        results.MapGet("/orders", async (DateOnly? from, DateOnly? to, Guid? accountId, Guid? productId, string? only, int? page, int? pageSize, ChannelResultService service,
                CancellationToken ct) => (await service.OrdersAsync(new ChannelResultFilter(from, to, accountId, productId, only),
                new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelResultOrders").Produces<ChannelResultOrdersPage>();
        results.MapGet("/export", (string? format, DateOnly? from, DateOnly? to, Guid? accountId, Guid? productId, string? only, HttpContext http, ChannelResultService service,
                ListExportService export, CancellationToken ct) =>
                export.ExportAsync(http, format, (max, c) => service.ExportAsync(new ChannelResultFilter(from, to, accountId, productId, only), max, c), ct))
            .RequirePermission("marketplaces.view").WithName("ExportChannelResult");

        var orders = api.MapGroup("/marketplaces/orders").WithTags("Canais de venda").RequireModule("marketplaces");
        orders.MapGet("/{id:guid}/result", async (Guid id, ChannelResultService service, CancellationToken ct) => (await service.OrderAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelOrderResult").Produces<ChannelOrderResultDto>();

        var accounts = api.MapGroup("/marketplaces/accounts").WithTags("Canais de venda").RequireModule("marketplaces");
        accounts.MapGet("/{id:guid}/estimated-tax", async (Guid id, ChannelEstimatedTaxService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelEstimatedTax").Produces<ChannelEstimatedTaxDto>();
        accounts.MapPut("/{id:guid}/estimated-tax", async (Guid id, ChannelEstimatedTaxRequest request, ChannelEstimatedTaxService service, CancellationToken ct) =>
                (await service.SaveAsync(id, new ChannelEstimatedTaxInput(request.Percent, request.Version), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SaveChannelEstimatedTax").Produces<ChannelEstimatedTaxDto>();
        return api;
    }
}
