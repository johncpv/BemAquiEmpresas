using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>"Criar fichas de 120 produtos" (MKT-06g CA 1): os produtos marcados, o tipo de anúncio de todas e os filtros usados.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListingBatchCreateRequest(IReadOnlyList<Guid>? ProductIds, string? ListingType, ListingBatchFilterInput? Filters);

/// <summary>A prévia agrupada das fichas marcadas (CA 5).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListingBatchPreviewRequest(IReadOnlyList<Guid>? DraftIds);

/// <summary>"Publicar 37 prontos" (CA 5): as fichas, a versão da prévia agrupada vista e o código do autenticador quando pedido.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListingBatchPublishRequest(IReadOnlyList<Guid>? DraftIds, string? PreviewVersion, string? Code);

/// <summary>A edição comum (CA 3): aceitar as sugeridas, o tipo de anúncio (id do canal), a condição (<c>New</c>, <c>Used</c>...) ou um atributo.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListingBatchBulkRequest(IReadOnlyList<Guid>? DraftIds, bool AcceptSuggested, string? ListingType, string? Condition, DraftAttributeInput? Attribute);

/// <summary>Aprovar ou descartar o envio retido (CA 6): a versão do envio e a da prévia refeita que o aprovador viu.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListingBatchDecisionRequest(uint Version, string? PreviewVersion);

/// <summary>Os tetos de publicação da conta (CA 5).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListingPublishCapsRequest(int? PublishPerSendMax, int? PublishPerDayMax, uint Version);

/// <summary>
/// Rotas de publicar em lote (MKT-06g), com as três camadas: ler (seleção, lote, retidos e tetos) com <c>marketplaces.view</c>, sem gravar (a prévia agrupada é um
/// POST de leitura, porque leva a lista de fichas); criar as fichas, retomar e a edição comum com <c>marketplaces.edit</c>; publicar e pausar o lote com
/// <c>marketplaces.publish</c>; aprovar ou descartar o retido e mudar os tetos com <c>marketplaces.approve</c>. Conta, lote e fichas vêm do id da URL e do corpo, no
/// banco do tenant: de outra conta, lote ou empresa, 404 (IDOR), também dentro da lista. Nada aqui chama o canal: a fila faz o resto.
/// </summary>
internal static class MarketplacesBatchEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesBatchEndpoints(this IEndpointRouteBuilder api)
    {
        var accounts = api.MapGroup("/marketplaces/accounts/{id:guid}").WithTags("Canais de venda").RequireModule("marketplaces");
        accounts.MapGet("/listing-batches/candidates", async (Guid id, Guid? categoryId, Guid? brandId, string? term, bool? withoutListing, bool? withStock, bool? withPhotos,
                ListingBatchService service, CancellationToken ct) =>
                (await service.CandidatesAsync(id, new ListingBatchFilterInput(categoryId, brandId, term, withoutListing ?? true, withStock ?? false, withPhotos ?? false), ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelListingBatchCandidates").Produces<ListingBatchSelectionDto>();
        accounts.MapGet("/listing-batches", async (Guid id, ListingBatchService service, CancellationToken ct) => (await service.ListAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelListingBatches").Produces<IReadOnlyList<ListingBatchSummaryDto>>();
        accounts.MapPost("/listing-batches", async (Guid id, ListingBatchCreateRequest request, ListingBatchService service, CancellationToken ct) =>
                (await service.CreateAsync(id, new CreateListingBatchInput(request.ProductIds ?? [], request.ListingType, request.Filters), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("CreateChannelListingBatch").Produces<ListingBatchDto>();
        accounts.MapGet("/listing-batches/{batchId:guid}", async (Guid id, Guid batchId, ListingBatchService service, CancellationToken ct) =>
                (await service.GetAsync(id, batchId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelListingBatch").Produces<ListingBatchDto>();
        accounts.MapPost("/listing-batches/{batchId:guid}/resume", async (Guid id, Guid batchId, ListingBatchService service, CancellationToken ct) =>
                (await service.ResumeAsync(id, batchId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("ResumeChannelListingBatch").Produces<ListingBatchDto>();
        accounts.MapPost("/listing-batches/{batchId:guid}/bulk", async (Guid id, Guid batchId, ListingBatchBulkRequest request, ListingBatchService service, CancellationToken ct) =>
            {
                ListingCondition? condition = null;
                if (request.Condition is { } text)
                {
                    if (!Enum.TryParse<ListingCondition>(text, false, out var parsed) || !Enum.IsDefined(parsed))
                    {
                        return Results.ValidationProblem(new Dictionary<string, string[]> { ["condition"] = ["Escolha a condição."] },
                            statusCode: StatusCodes.Status422UnprocessableEntity);
                    }

                    condition = parsed;
                }

                return (await service.BulkAsync(id, batchId, new ListingBatchBulkInput(request.DraftIds ?? [], request.AcceptSuggested, request.ListingType, condition,
                    request.Attribute), ct)).ToHttpResult();
            })
            .RequirePermission("marketplaces.edit").WithName("BulkEditChannelListingBatch").Produces<ListingBatchBulkResultDto>();
        accounts.MapPost("/listing-batches/{batchId:guid}/preview", async (Guid id, Guid batchId, ListingBatchPreviewRequest request, ListingBatchService service, CancellationToken ct) =>
                (await service.PreviewAsync(id, batchId, request.DraftIds ?? [], ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("PreviewChannelListingBatch").Produces<ListingBatchPreviewDto>();
        accounts.MapPost("/listing-batches/{batchId:guid}/publish", async (Guid id, Guid batchId, ListingBatchPublishRequest request, ListingBatchService service, CancellationToken ct) =>
                (await service.PublishAsync(id, batchId, new PublishListingBatchInput(request.DraftIds ?? [], request.PreviewVersion ?? string.Empty, request.Code), ct)).ToHttpResult())
            .RequirePermission("marketplaces.publish").WithName("PublishChannelListingBatch").Produces<ListingBatchSendResultDto>();
        accounts.MapPost("/listing-batches/{batchId:guid}/pause", async (Guid id, Guid batchId, ListingBatchService service, CancellationToken ct) =>
                (await service.PauseAsync(id, batchId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.publish").WithName("PauseChannelListingBatch").Produces<ListingStatusResultDto>();

        accounts.MapGet("/listing-batch-sends", async (Guid id, ListingBatchService service, CancellationToken ct) => (await service.HeldAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListHeldChannelListingBatchSends").Produces<IReadOnlyList<ListingBatchHeldDto>>();
        accounts.MapPost("/listing-batch-sends/{sendId:guid}/approve", async (Guid id, Guid sendId, ListingBatchDecisionRequest request, ListingBatchService service, CancellationToken ct) =>
                (await service.DecideAsync(id, sendId, true, request.Version, request.PreviewVersion, ct)).ToHttpResult())
            .RequirePermission("marketplaces.approve").WithName("ApproveChannelListingBatchSend").Produces<ListingBatchSendResultDto>();
        accounts.MapPost("/listing-batch-sends/{sendId:guid}/refuse", async (Guid id, Guid sendId, ListingBatchDecisionRequest request, ListingBatchService service, CancellationToken ct) =>
                (await service.DecideAsync(id, sendId, false, request.Version, request.PreviewVersion, ct)).ToHttpResult())
            .RequirePermission("marketplaces.approve").WithName("RefuseChannelListingBatchSend").Produces<ListingBatchSendResultDto>();

        accounts.MapGet("/publish-caps", async (Guid id, ListingBatchService service, CancellationToken ct) => (await service.CapsAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelPublishCaps").Produces<ListingPublishCapsDto>();
        accounts.MapPut("/publish-caps", async (Guid id, ListingPublishCapsRequest request, ListingBatchService service, CancellationToken ct) =>
                (await service.SetCapsAsync(id, request.PublishPerSendMax ?? 0, request.PublishPerDayMax ?? 0, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.approve").WithName("SetChannelPublishCaps").Produces<ListingPublishCapsDto>();
        return api;
    }
}
