using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application.Price;
using BemAqui.Marketplaces.Application.Stock;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>"Tabela de preço" da conta (MKT-00h CA 4): tabela ativa do canal Marketplace ou a padrão; nula tira a tabela (só com "Enviar preço" desligada).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountPriceListRequest(Guid? PriceListId, uint Version, string? PreviewId = null);

/// <summary>Ligar ou desligar "Enviar preço" (CA 7): ligar leva o identificador da prévia vista (409 <c>preview_stale</c> se mudou).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PublishPriceRequest(bool Enabled, string? PreviewId, uint Version);

/// <summary>Limite de queda do preço (CA 19): de 1% ao teto, nunca desliga.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PriceBreakerRequest(int? PriceDropLimitPercent, uint Version);

/// <summary>
/// Rotas do preço publicado (MKT-00h), com as três camadas: ler o preço da conta, a prévia, o preço do anúncio, os retidos e as contas de uma tabela com
/// <c>marketplaces.view</c>; escolher a tabela, a chave "Enviar preço" e "Reenviar preço" com <c>marketplaces.edit</c>; aprovar, descartar e mudar o limite de queda
/// com <c>marketplaces.approve</c>. Conta, anúncio e vínculo vêm do id da URL, no banco do tenant (de outra empresa ou outra conta: 404); a tabela é conferida pelo
/// contrato do Catálogo (422). Nada aqui chama o canal.
/// </summary>
internal static class MarketplacesPriceEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesPriceEndpoints(this IEndpointRouteBuilder api)
    {
        var root = api.MapGroup("/marketplaces").WithTags("Canais de venda").RequireModule("marketplaces");
        root.MapGet("/price-held", async (Guid? accountId, int? page, int? pageSize, PublishedPriceService service, CancellationToken ct) =>
                (await service.HeldAsync(accountId, page ?? 1, pageSize ?? 50, ct)).ToHttpResult())
            .RequireAnyPermission("marketplaces.view", "marketplaces.approve").WithName("ListChannelHeldPrices").Produces<HeldPricePageDto>();
        root.MapGet("/price-lists/{priceListId:guid}/accounts", async (Guid priceListId, PublishedPriceService service, CancellationToken ct) =>
                Results.Ok(await service.AccountsUsingAsync(priceListId, ct)))
            .RequirePermission("marketplaces.view").WithName("ListChannelAccountsByPriceList").Produces<IReadOnlyList<PriceListAccountDto>>();

        var accounts = api.MapGroup("/marketplaces/accounts/{id:guid}").WithTags("Canais de venda").RequireModule("marketplaces");
        accounts.MapGet("/price", async (Guid id, PublishedPriceService service, CancellationToken ct) => (await service.AccountAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelAccountPrice").Produces<AccountPriceDto>();
        accounts.MapPut("/price-list", async (Guid id, AccountPriceListRequest request, PublishedPriceService service, CancellationToken ct) =>
                (await service.SetPriceListAsync(id, new AccountPriceListInput(request.PriceListId, request.Version, request.PreviewId), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SetChannelAccountPriceList").Produces<AccountPriceDto>();
        accounts.MapGet("/price-preview", async (Guid id, string? group, int? page, int? pageSize, Guid? priceListId, PublishedPriceService service, CancellationToken ct) =>
                (await service.PreviewAsync(id, group, page ?? 1, pageSize ?? 50, priceListId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelPricePreview").Produces<PricePreviewDto>();
        accounts.MapPut("/publish-price", async (Guid id, PublishPriceRequest request, PublishedPriceService service, CancellationToken ct) =>
                (await service.SetPublishPriceAsync(id, new PublishPriceInput(request.Enabled, request.PreviewId, request.Version), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SetChannelPublishPrice").Produces<AccountPriceDto>();
        accounts.MapPut("/price-breaker", async (Guid id, PriceBreakerRequest request, PublishedPriceService service, CancellationToken ct) =>
                (await service.SetBreakerAsync(id, new PriceBreakerInput(request.PriceDropLimitPercent ?? 0, request.Version), ct)).ToHttpResult())
            .RequirePermission("marketplaces.approve").WithName("SetChannelPriceBreaker").Produces<AccountPriceDto>();
        accounts.MapGet("/listings/{listingId:guid}/published-price", async (Guid id, Guid listingId, PublishedPriceService service, CancellationToken ct) =>
                (await service.ListingAsync(id, listingId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelListingPublishedPrice").Produces<IReadOnlyList<PublishedPriceLineDto>>();
        accounts.MapPost("/links/{linkId:guid}/resend-price", async (Guid id, Guid linkId, PublishedPriceService service, CancellationToken ct) =>
            {
                var sent = await service.ResendAsync(id, linkId, ct);
                return sent.IsFailure ? sent.ToHttpResult() : Results.Accepted();
            })
            .RequirePermission("marketplaces.edit").WithName("ResendChannelLinkPrice");
        accounts.MapPost("/price-held/approve", async (Guid id, HeldStockDecisionRequest request, PublishedPriceService service, CancellationToken ct) =>
                (await service.ApproveAsync(id, new HeldStockDecisionInput(request.Items, request.All, request.HeldUntil), ct)).ToHttpResult())
            .RequirePermission("marketplaces.approve").WithName("ApproveChannelHeldPrices").Produces<HeldStockDecisionDto>();
        accounts.MapPost("/price-held/discard", async (Guid id, HeldStockDecisionRequest request, PublishedPriceService service, CancellationToken ct) =>
                (await service.DiscardAsync(id, new HeldStockDecisionInput(request.Items, request.All, request.HeldUntil), ct)).ToHttpResult())
            .RequirePermission("marketplaces.approve").WithName("DiscardChannelHeldPrices").Produces<HeldStockDecisionDto>();
        return api;
    }
}
