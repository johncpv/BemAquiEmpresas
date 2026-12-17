using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application.Listings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>"Adotar anúncio" confirmado (MKT-06i CA 2 e 3): a leitura vista na prévia e a versão dela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListingAdoptRequest(Guid AdoptionId, uint Version);

/// <summary>"Adotar os selecionados" (MKT-06i CA 14): os anúncios marcados.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListingAdoptBatchRequest(IReadOnlyList<Guid>? ListingIds);

/// <summary>Aprovar ou recusar o lote de adoção retido (MKT-06i CA 14): a versão do lote lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AdoptionBatchDecisionRequest(uint Version);

/// <summary>
/// Rotas de adotar anúncio importado (MKT-06i), com as três camadas: ler a adoção e o lote com <c>marketplaces.view</c> (sem gravar); pedir a leitura, adotar,
/// adotar em lote, tentar de novo e desfazer com <c>marketplaces.edit</c>; aprovar ou recusar o lote retido com <c>marketplaces.approve</c>. Enviar ao canal
/// continua com <c>marketplaces.publish</c> (06f). A conta, o anúncio e o lote vêm do id da URL, no banco do tenant: de outra conta ou empresa, 404 (R-06). Nada
/// aqui chama o canal: a leitura vai pela fila.
/// </summary>
internal static class MarketplacesAdoptionEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesAdoptionEndpoints(this IEndpointRouteBuilder api)
    {
        var listings = api.MapGroup("/marketplaces/accounts/{id:guid}/listings").WithTags("Canais de venda").RequireModule("marketplaces");
        listings.MapGet("/{listingId:guid}/adoption", async (Guid id, Guid listingId, ListingAdoptionService service, CancellationToken ct) =>
                (await service.GetAsync(id, listingId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelListingAdoption").Produces<ListingAdoptionDto>();
        listings.MapPost("/{listingId:guid}/adoption/read", async (Guid id, Guid listingId, ListingAdoptionService service, CancellationToken ct) =>
                (await service.ReadAsync(id, listingId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("ReadChannelListingForAdoption").Produces<ListingAdoptionDto>();
        listings.MapPost("/{listingId:guid}/adopt", async (Guid id, Guid listingId, ListingAdoptRequest request, ListingAdoptionService service, CancellationToken ct) =>
                (await service.AdoptAsync(id, listingId, request.AdoptionId, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("AdoptChannelListing").Produces<ListingAdoptionDto>();
        listings.MapPost("/adopt-batch/preview", async (Guid id, ListingAdoptBatchRequest request, ListingAdoptionService service, CancellationToken ct) =>
                (await service.PreviewBatchAsync(id, request.ListingIds ?? [], ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("PreviewChannelListingAdoptionBatch").Produces<AdoptionBatchPreviewDto>();
        listings.MapPost("/adopt-batch", async (Guid id, ListingAdoptBatchRequest request, ListingAdoptionService service, CancellationToken ct) =>
                (await service.CreateBatchAsync(id, request.ListingIds ?? [], ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("AdoptChannelListingBatch").Produces<AdoptionBatchDto>();

        var batches = api.MapGroup("/marketplaces/accounts/{id:guid}/adoption-batches").WithTags("Canais de venda").RequireModule("marketplaces");
        batches.MapGet("", async (Guid id, ListingAdoptionService service, CancellationToken ct) => (await service.ListBatchesAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelAdoptionBatches").Produces<IReadOnlyList<AdoptionBatchDto>>();
        batches.MapGet("/{batchId:guid}", async (Guid id, Guid batchId, ListingAdoptionService service, CancellationToken ct) =>
                (await service.GetBatchAsync(id, batchId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelAdoptionBatch").Produces<AdoptionBatchDto>();
        batches.MapPost("/{batchId:guid}/undo", async (Guid id, Guid batchId, ListingAdoptionService service, CancellationToken ct) =>
                (await service.UndoAsync(id, batchId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("UndoChannelAdoptionBatch").Produces<AdoptionBatchDto>();
        batches.MapPost("/{batchId:guid}/retry", async (Guid id, Guid batchId, ListingAdoptionService service, CancellationToken ct) =>
                (await service.RetryAsync(id, batchId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("RetryChannelAdoptionBatch").Produces<AdoptionBatchDto>();
        batches.MapPost("/{batchId:guid}/approve", async (Guid id, Guid batchId, AdoptionBatchDecisionRequest request, ListingAdoptionService service, CancellationToken ct) =>
                (await service.DecideAsync(id, batchId, true, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.approve").WithName("ApproveChannelAdoptionBatch").Produces<AdoptionBatchDto>();
        batches.MapPost("/{batchId:guid}/refuse", async (Guid id, Guid batchId, AdoptionBatchDecisionRequest request, ListingAdoptionService service, CancellationToken ct) =>
                (await service.DecideAsync(id, batchId, false, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.approve").WithName("RefuseChannelAdoptionBatch").Produces<AdoptionBatchDto>();
        return api;
    }
}
