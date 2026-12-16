using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>Enviar, reenviar, trazer para a ficha ou usar o produto (MKT-06f CA 1 a 6): a versão da ficha lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListingEditVersionRequest(uint Version);

/// <summary>Pausar, reativar ou encerrar vários anúncios (MKT-06f CA 10): a ação (<c>Pause</c>, <c>Activate</c>) e os anúncios marcados.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListingBatchStatusRequest(string Action, IReadOnlyList<Guid>? ListingIds);

/// <summary>Encerrar vários anúncios (MKT-06f CA 10, com 2FA no ato): os anúncios marcados.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListingBatchCloseRequest(IReadOnlyList<Guid>? ListingIds);

/// <summary>Aprovar ou recusar o pedido retido (MKT-06f CA 10): a versão do pedido lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListingStatusDecisionRequest(uint Version);

/// <summary>
/// Rotas de editar, pausar, reativar e encerrar o anúncio (MKT-06f), com as três camadas: ler com <c>marketplaces.view</c> (sem gravar); trazer para a ficha, usar o
/// produto e reler do canal com <c>marketplaces.edit</c>; enviar, reenviar, pausar, reativar e encerrar com <c>marketplaces.publish</c> (encerrar com 2FA no ato,
/// P6-12); aprovar o lote retido com <c>marketplaces.approve</c> (encerrar, com o 2FA de quem aprova). A conta e o anúncio vêm do id da URL, no banco do tenant: de
/// outra conta ou de outra empresa, 404 (IDOR). Nada aqui chama o canal: a fila faz o resto.
/// </summary>
internal static class MarketplacesListingEditEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesListingEditEndpoints(this IEndpointRouteBuilder api)
    {
        var listings = api.MapGroup("/marketplaces/accounts/{id:guid}/listings").WithTags("Canais de venda").RequireModule("marketplaces");
        listings.MapGet("/{listingId:guid}/edit", async (Guid id, Guid listingId, ListingEditService service, CancellationToken ct) =>
                (await service.GetAsync(id, listingId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelListingEdit").Produces<ListingEditDto>();
        listings.MapPost("/{listingId:guid}/send-changes", async (Guid id, Guid listingId, ListingEditVersionRequest request, ListingEditService service, CancellationToken ct) =>
                (await service.SendAsync(id, listingId, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.publish").WithName("SendChannelListingChanges").Produces<ListingEditDto>();
        listings.MapPost("/{listingId:guid}/resend", async (Guid id, Guid listingId, ListingEditVersionRequest request, ListingEditService service, CancellationToken ct) =>
                (await service.ResendAsync(id, listingId, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.publish").WithName("ResendChannelListingDraft").Produces<ListingEditDto>();
        listings.MapPost("/{listingId:guid}/bring-from-channel", async (Guid id, Guid listingId, ListingEditVersionRequest request, ListingEditService service, CancellationToken ct) =>
                (await service.BringAsync(id, listingId, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("BringChannelListingToDraft").Produces<ListingEditDto>();
        listings.MapPost("/{listingId:guid}/take-from-product", async (Guid id, Guid listingId, ListingEditVersionRequest request, ListingEditService service, CancellationToken ct) =>
                (await service.TakeFromProductAsync(id, listingId, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("TakeChannelListingFromProduct").Produces<ListingEditDto>();
        listings.MapPost("/{listingId:guid}/read-channel", async (Guid id, Guid listingId, ListingEditService service, CancellationToken ct) =>
                (await service.ReadChannelAsync(id, listingId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("ReadChannelListingContent");

        listings.MapPost("/{listingId:guid}/pause", async (Guid id, Guid listingId, ListingStatusService service, CancellationToken ct) =>
                (await service.RequestAsync(id, ListingStatusChange.Pause, [listingId], ct)).ToHttpResult())
            .RequirePermission("marketplaces.publish").WithName("PauseChannelListing").Produces<ListingStatusResultDto>();
        listings.MapPost("/{listingId:guid}/activate", async (Guid id, Guid listingId, ListingStatusService service, CancellationToken ct) =>
                (await service.RequestAsync(id, ListingStatusChange.Activate, [listingId], ct)).ToHttpResult())
            .RequirePermission("marketplaces.publish").WithName("ActivateChannelListing").Produces<ListingStatusResultDto>();
        listings.MapPost("/{listingId:guid}/close", async (Guid id, Guid listingId, ListingStatusService service, CancellationToken ct) =>
                (await service.RequestAsync(id, ListingStatusChange.Close, [listingId], ct)).ToHttpResult())
            .RequirePermission("marketplaces.publish").RequireRecentTwoFactor().WithName("CloseChannelListing").Produces<ListingStatusResultDto>();
        listings.MapPost("/batch-status", async (Guid id, ListingBatchStatusRequest request, ListingStatusService service, CancellationToken ct) =>
                Enum.TryParse<ListingStatusChange>(request.Action, false, out var change) && change is ListingStatusChange.Pause or ListingStatusChange.Activate
                    ? (await service.RequestAsync(id, change, request.ListingIds ?? [], ct)).ToHttpResult()
                    : Results.ValidationProblem(new Dictionary<string, string[]> { ["action"] = ["Escolha pausar ou reativar."] }, statusCode: StatusCodes.Status422UnprocessableEntity))
            .RequirePermission("marketplaces.publish").WithName("BatchChannelListingStatus").Produces<ListingStatusResultDto>();
        listings.MapPost("/batch-close", async (Guid id, ListingBatchCloseRequest request, ListingStatusService service, CancellationToken ct) =>
                (await service.RequestAsync(id, ListingStatusChange.Close, request.ListingIds ?? [], ct)).ToHttpResult())
            .RequirePermission("marketplaces.publish").RequireRecentTwoFactor().WithName("BatchCloseChannelListings").Produces<ListingStatusResultDto>();

        var requests = api.MapGroup("/marketplaces/accounts/{id:guid}/listing-requests").WithTags("Canais de venda").RequireModule("marketplaces");
        requests.MapGet("", async (Guid id, ListingStatusService service, CancellationToken ct) => (await service.HeldAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListHeldChannelListingRequests").Produces<IReadOnlyList<ListingStatusRequestDto>>();
        requests.MapPost("/{requestId:guid}/approve", (Guid id, Guid requestId, ListingStatusDecisionRequest request, ListingStatusService service, HttpContext http,
                TimeProvider clock, CancellationToken ct) => DecideAsync(id, requestId, true, request.Version, service, http, clock, ct))
            .RequirePermission("marketplaces.approve").WithName("ApproveChannelListingRequest").Produces<ListingStatusResultDto>();
        requests.MapPost("/{requestId:guid}/refuse", async (Guid id, Guid requestId, ListingStatusDecisionRequest request, ListingStatusService service, CancellationToken ct) =>
                (await service.DecideAsync(id, requestId, false, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.approve").WithName("RefuseChannelListingRequest").Produces<ListingStatusResultDto>();
        return api;
    }

    /// <summary>
    /// Aprovar o encerramento em lote pede o 2FA de quem aprova (CA 10), checado aqui: a ação vem do pedido gravado. A rota de aprovar não leva a metadata
    /// <c>RequiresRecentTwoFactorMetadata</c> (revisão B5) porque aprova também pausar e reativar, que a história não manda pedir o código: a metadata exigiria 2FA
    /// para tudo. Por isso o check fica em linha, só para encerrar.
    /// </summary>
    private static async Task<IResult> DecideAsync(
        Guid accountId, Guid requestId, bool approve, uint version, ListingStatusService service, HttpContext http, TimeProvider clock, CancellationToken ct)
    {
        if (await service.ActionOfAsync(accountId, requestId, ct) == ListingStatusChange.Close && !RecentTwoFactorEndpoints.IsSatisfied(http, clock.GetUtcNow()))
        {
            return RecentTwoFactorEndpoints.Refused(http.User);
        }

        return (await service.DecideAsync(accountId, requestId, approve, version, ct)).ToHttpResult();
    }
}
