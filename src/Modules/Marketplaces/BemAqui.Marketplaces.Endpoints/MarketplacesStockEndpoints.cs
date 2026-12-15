using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.SharedKernel;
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

/// <summary>
/// Aprovar o "Aguardando aprovação" (CA 16): a prévia vista (sem ela, 409 <c>preview_required</c>), a escolha do aprovador para os que vão a zero (<c>Zero</c> ou
/// <c>Hold</c>, obrigatória quando há algum) e a versão da conta.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApprovePublishStockRequest(string? PreviewId, string? ZeroDecision, uint Version);

/// <summary>
/// Local de estoque e reserva de segurança (CA 3 e 17). A reserva é <b>só em unidades</b>: número inteiro, 0 ou mais (fracionário ou negativo: 422). Não existe campo
/// de tipo (percentual): campo desconhecido é recusado (400); sem a reserva, 422. Com "Enviar estoque" ligada, leva o identificador da prévia e, se algum anúncio
/// vai a zero, a escolha (<c>Zero</c> ou <c>Hold</c>).
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StockParametersRequest(Guid? StockLocationId, decimal? SafetyStockUnits, string? PreviewId, uint Version, string? ZeroDecision = null);

/// <summary>Exceção de reserva por produto (CA 3): unidades inteiras, 0 ou mais (sem elas, 422). Com "Enviar estoque" ligada, leva o identificador da prévia e a escolha para os que vão a zero.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SafetyOverrideRequest(decimal? Units, string? PreviewId, string? ZeroDecision = null);

/// <summary>
/// Liga ou desliga o envio de estoque de um vínculo. <c>Version</c> é a do vínculo lida pela tela. Com "Enviar estoque" ligada, religar leva o identificador da
/// prévia daquele vínculo (prévia com <c>linkId</c>) e, se ele vai a zero, <c>ZeroDecision = Zero</c>.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LinkPublishStockRequest(bool Enabled, uint Version, string? PreviewId = null, string? ZeroDecision = null);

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
                Guid? linkId, PublishedStockService service, CancellationToken ct) =>
            {
                var simulated = stockLocationId is not null || safetyStockUnits is not null || productId is not null || linkId is not null;
                var change = simulated ? new StockScenarioInput(stockLocationId, safetyStockUnits, productId, productUnits, removeOverride == true, linkId) : null;
                return (await service.PreviewAsync(id, new StockPreviewQuery(group, page ?? 1, pageSize ?? 50, change), ct)).ToHttpResult();
            })
            .RequireAnyPermission("marketplaces.view", "marketplaces.edit", "marketplaces.approve").WithName("GetChannelStockPreview").Produces<StockPreviewDto>();

        accounts.MapPut("/publish-stock", async (Guid id, PublishStockRequest request, PublishedStockService service, ChannelAccountService accountsService, CancellationToken ct) =>
            {
                var changed = await service.SetPublishStockAsync(id,
                    new PublishStockInput(request.Enabled, request.PreviewId, request.ZeroDecision, request.OtherSystem, request.Understood, request.Version), ct);
                return changed.IsFailure ? changed.ToHttpResult() : (await accountsService.GetAsync(id, ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.edit").WithName("SetChannelAccountPublishStock").Produces<ChannelAccountDetail>();

        accounts.MapPost("/publish-stock/approve", async (Guid id, ApprovePublishStockRequest request, PublishedStockService service, ChannelAccountService accountsService, CancellationToken ct) =>
            {
                var changed = await service.ApprovePublishStockAsync(id, new ApprovePublishStockInput(request.PreviewId, request.Version, request.ZeroDecision), ct);
                return changed.IsFailure ? changed.ToHttpResult() : (await accountsService.GetAsync(id, ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.approve").WithName("ApproveChannelAccountPublishStock").Produces<ChannelAccountDetail>();

        accounts.MapPut("/stock-parameters", async (Guid id, StockParametersRequest request, PublishedStockService service, ChannelAccountService accountsService, CancellationToken ct) =>
            {
                if (request.SafetyStockUnits is not { } safety)
                {
                    return Required("safetyStockUnits").ToHttpResult();
                }

                var changed = await service.UpdateParametersAsync(id,
                    new StockParametersInput(request.StockLocationId, safety, request.PreviewId, request.Version, request.ZeroDecision), ct);
                return changed.IsFailure ? changed.ToHttpResult() : (await accountsService.GetAsync(id, ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.edit").WithName("UpdateChannelAccountStockParameters").Produces<ChannelAccountDetail>();

        accounts.MapGet("/safety-stock-overrides", async (Guid id, PublishedStockService service, CancellationToken ct) => (await service.OverridesAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelSafetyStockOverrides").Produces<IReadOnlyList<SafetyOverrideDto>>();
        accounts.MapPut("/safety-stock-overrides/{productId:guid}", async (Guid id, Guid productId, SafetyOverrideRequest request, PublishedStockService service, CancellationToken ct) =>
            {
                if (request.Units is not { } units)
                {
                    return Required("units").ToHttpResult();
                }

                var changed = await service.SetOverrideAsync(id, productId, new SafetyOverrideInput(units, request.PreviewId, request.ZeroDecision), ct);
                return changed.IsFailure ? changed.ToHttpResult() : (await service.OverridesAsync(id, ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.edit").WithName("SetChannelSafetyStockOverride").Produces<IReadOnlyList<SafetyOverrideDto>>();
        accounts.MapDelete("/safety-stock-overrides/{productId:guid}", async (Guid id, Guid productId, string? previewId, string? zeroDecision, PublishedStockService service, CancellationToken ct) =>
            {
                var changed = await service.RemoveOverrideAsync(id, productId, previewId, zeroDecision, ct);
                return changed.IsFailure ? changed.ToHttpResult() : (await service.OverridesAsync(id, ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.edit").WithName("RemoveChannelSafetyStockOverride").Produces<IReadOnlyList<SafetyOverrideDto>>();

        accounts.MapGet("/listings/{listingId:guid}/published-stock", async (Guid id, Guid listingId, PublishedStockService service, CancellationToken ct) =>
                (await service.ListingAsync(id, listingId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelListingPublishedStock").Produces<IReadOnlyList<PublishedStockLineDto>>();
        accounts.MapPut("/links/{linkId:guid}/publish-stock", async (Guid id, Guid linkId, LinkPublishStockRequest request, PublishedStockService service, CancellationToken ct) =>
            {
                var changed = await service.SetLinkPublishStockAsync(id, linkId, new LinkPublishStockInput(request.Enabled, request.Version, request.PreviewId, request.ZeroDecision), ct);
                return changed.IsFailure ? changed.ToHttpResult() : Results.NoContent();
            })
            .RequirePermission("marketplaces.edit").WithName("SetChannelLinkPublishStock");
        return api;
    }

    /// <summary>A reserva é obrigatória (revisão, achado 8): sem ela, 422 com o campo, em vez de virar zero sem querer.</summary>
    private static Result Required(string field) => Error.Validation(Error.Codes.Validation, "Informe a reserva de segurança em unidades, 0 ou mais.",
        new Dictionary<string, string[]> { [field] = ["Informe a reserva de segurança em unidades, 0 ou mais."] });
}
