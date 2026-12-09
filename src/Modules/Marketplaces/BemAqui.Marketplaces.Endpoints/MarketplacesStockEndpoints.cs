using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application;
using BemAqui.Marketplaces.Application.Stock;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>
/// Ligar ou desligar "Enviar estoque" (MKT-00g1 CA 9 a 16). Ligar leva o identificador da prévia vista, a escolha para os que vão a zero (<c>Zero</c> ou <c>Hold</c>),
/// a resposta sobre o outro sistema (<c>No</c>, <c>YesDisabled</c> ou <c>Unknown</c>) e o "Entendi". <c>Version</c> é a da conta lida pela tela.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PublishStockRequest(bool Enabled, string? PreviewId, string? ZeroDecision, string? OtherSystem, bool Understood, uint Version);

/// <summary>Aprovar o "Aguardando aprovação" (CA 16): a prévia vista e a versão da conta.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApprovePublishStockRequest(string? PreviewId, uint Version);

/// <summary>
/// Local de estoque e reserva de segurança (CA 3 e 17). A reserva é <b>só em unidades</b>: número inteiro, 0 ou mais (fracionário ou negativo: 422). Não existe campo
/// de tipo (percentual): campo desconhecido é recusado (400). Com "Enviar estoque" ligada, leva o identificador da prévia.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StockParametersRequest(Guid? StockLocationId, decimal SafetyStockUnits, string? PreviewId, uint Version);

/// <summary>Exceção de reserva por produto (CA 3): unidades inteiras, 0 ou mais. Com "Enviar estoque" ligada, leva o identificador da prévia.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SafetyOverrideRequest(decimal Units, string? PreviewId);

/// <summary>Liga ou desliga o envio de estoque de um vínculo. <c>Version</c> é a do vínculo lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LinkPublishStockRequest(bool Enabled, uint Version);

/// <summary>
/// Rotas do estoque publicado (MKT-00g1), com as três camadas: ler o estoque publicado do anúncio e as exceções com <c>marketplaces.view</c>; a prévia, os parâmetros,
/// as exceções e a chave "Enviar estoque" com <c>marketplaces.edit</c>; aprovar o "Aguardando aprovação" com <c>marketplaces.approve</c>. Conta, anúncio, vínculo e
/// produto vêm do id da URL, no banco do tenant: de outra empresa, de outra conta ou inexistentes, 404 (IDOR). Nada aqui chama o canal.
/// </summary>
internal static class MarketplacesStockEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesStockEndpoints(this IEndpointRouteBuilder api)
    {
        var accounts = api.MapGroup("/marketplaces/accounts/{id:guid}").WithTags("Canais de venda").RequireModule("marketplaces");

        accounts.MapGet("/stock-preview", async (
                Guid id, string? group, int? page, int? pageSize, Guid? stockLocationId, decimal? safetyStockUnits, Guid? productId, decimal? productUnits, bool? removeOverride,
                PublishedStockService service, CancellationToken ct) =>
            {
                var simulated = stockLocationId is not null || safetyStockUnits is not null || productId is not null;
                var change = simulated ? new StockScenarioInput(stockLocationId, safetyStockUnits, productId, productUnits, removeOverride == true) : null;
                return (await service.PreviewAsync(id, new StockPreviewQuery(group, page ?? 1, pageSize ?? 50, change), ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.edit").WithName("GetChannelStockPreview").Produces<StockPreviewDto>();

        accounts.MapPut("/publish-stock", async (Guid id, PublishStockRequest request, PublishedStockService service, ChannelAccountService accountsService, CancellationToken ct) =>
            {
                var changed = await service.SetPublishStockAsync(id,
                    new PublishStockInput(request.Enabled, request.PreviewId, request.ZeroDecision, request.OtherSystem, request.Understood, request.Version), ct);
                return changed.IsFailure ? changed.ToHttpResult() : (await accountsService.GetAsync(id, ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.edit").WithName("SetChannelAccountPublishStock").Produces<ChannelAccountDetail>();

        accounts.MapPost("/publish-stock/approve", async (Guid id, ApprovePublishStockRequest request, PublishedStockService service, ChannelAccountService accountsService, CancellationToken ct) =>
            {
                var changed = await service.ApprovePublishStockAsync(id, new ApprovePublishStockInput(request.PreviewId, request.Version), ct);
                return changed.IsFailure ? changed.ToHttpResult() : (await accountsService.GetAsync(id, ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.approve").WithName("ApproveChannelAccountPublishStock").Produces<ChannelAccountDetail>();

        accounts.MapPut("/stock-parameters", async (Guid id, StockParametersRequest request, PublishedStockService service, ChannelAccountService accountsService, CancellationToken ct) =>
            {
                var changed = await service.UpdateParametersAsync(id,
                    new StockParametersInput(request.StockLocationId, request.SafetyStockUnits, request.PreviewId, request.Version), ct);
                return changed.IsFailure ? changed.ToHttpResult() : (await accountsService.GetAsync(id, ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.edit").WithName("UpdateChannelAccountStockParameters").Produces<ChannelAccountDetail>();

        accounts.MapGet("/safety-stock-overrides", async (Guid id, PublishedStockService service, CancellationToken ct) => (await service.OverridesAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelSafetyStockOverrides").Produces<IReadOnlyList<SafetyOverrideDto>>();
        accounts.MapPut("/safety-stock-overrides/{productId:guid}", async (Guid id, Guid productId, SafetyOverrideRequest request, PublishedStockService service, CancellationToken ct) =>
            {
                var changed = await service.SetOverrideAsync(id, productId, new SafetyOverrideInput(request.Units, request.PreviewId), ct);
                return changed.IsFailure ? changed.ToHttpResult() : (await service.OverridesAsync(id, ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.edit").WithName("SetChannelSafetyStockOverride").Produces<IReadOnlyList<SafetyOverrideDto>>();
        accounts.MapDelete("/safety-stock-overrides/{productId:guid}", async (Guid id, Guid productId, string? previewId, PublishedStockService service, CancellationToken ct) =>
            {
                var changed = await service.RemoveOverrideAsync(id, productId, previewId, ct);
                return changed.IsFailure ? changed.ToHttpResult() : (await service.OverridesAsync(id, ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.edit").WithName("RemoveChannelSafetyStockOverride").Produces<IReadOnlyList<SafetyOverrideDto>>();

        accounts.MapGet("/listings/{listingId:guid}/published-stock", async (Guid id, Guid listingId, PublishedStockService service, CancellationToken ct) =>
                (await service.ListingAsync(id, listingId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelListingPublishedStock").Produces<IReadOnlyList<PublishedStockLineDto>>();
        accounts.MapPut("/links/{linkId:guid}/publish-stock", async (Guid id, Guid linkId, LinkPublishStockRequest request, PublishedStockService service, CancellationToken ct) =>
            {
                var changed = await service.SetLinkPublishStockAsync(id, linkId, new LinkPublishStockInput(request.Enabled, request.Version), ct);
                return changed.IsFailure ? changed.ToHttpResult() : Results.NoContent();
            })
            .RequirePermission("marketplaces.edit").WithName("SetChannelLinkPublishStock");
        return api;
    }
}
