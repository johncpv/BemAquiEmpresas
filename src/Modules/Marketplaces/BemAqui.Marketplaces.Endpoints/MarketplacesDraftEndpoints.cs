using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application.Listings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>"Publicar este produto" ou "Novo anúncio" (MKT-06a CA 3 a 5): o produto, o tipo de anúncio (opcional) e as confirmações explícitas.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateListingDraftRequest(Guid ProductId, string? ListingType = null, bool ConfirmOtherType = false, bool ConfirmDespiteLinked = false)
{
    internal CreateListingDraftInput ToInput() => new(ProductId, ListingType, ConfirmOtherType, ConfirmDespiteLinked);
}

/// <summary>Salvar a ficha (CA 7): os campos e a versão lida pela tela. Sem preço nem quantidade (R-11).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveListingDraftRequest(
    string? Title, string? GroupName, string? Condition, int? WarrantyMonths, int? ManufacturingDays, string? ListingType, string? Description, uint Version)
{
    internal SaveListingDraftInput ToInput() => new(Title, GroupName, Condition, WarrantyMonths, ManufacturingDays, ListingType, Description, Version);
}

/// <summary>"Excluir rascunho" (CA 14): a versão da ficha lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeleteListingDraftRequest(uint Version);

/// <summary>"Corrigir" ou "Encerrar" a ficha reprovada pelo canal ou com erro ao publicar: a versão da ficha lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MoveListingDraftRequest(uint Version);

/// <summary>
/// Rotas da ficha do anúncio (MKT-06a), com as três camadas: ler com <c>marketplaces.view</c>; criar, salvar e excluir o rascunho com <c>marketplaces.edit</c>
/// (publicar, com <c>marketplaces.publish</c>, entra na 06d). A conta e a ficha vêm do id da URL, no banco do tenant: de outra conta ou de outra empresa, 404
/// (IDOR, CA 12). Nada aqui chama o canal.
/// </summary>
internal static class MarketplacesDraftEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesDraftEndpoints(this IEndpointRouteBuilder api)
    {
        var drafts = api.MapGroup("/marketplaces/accounts/{id:guid}/drafts").WithTags("Canais de venda").RequireModule("marketplaces");
        drafts.MapGet(string.Empty, async (Guid id, ListingDraftService service, CancellationToken ct) => (await service.ListAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelListingDrafts").Produces<IReadOnlyList<ListingDraftSummaryDto>>();
        drafts.MapPost(string.Empty, async (Guid id, CreateListingDraftRequest request, ListingDraftService service, CancellationToken ct) =>
                (await service.CreateAsync(id, request.ToInput(), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("CreateChannelListingDraft").Produces<ListingDraftDto>();
        drafts.MapGet("/{draftId:guid}", async (Guid id, Guid draftId, ListingDraftService service, CancellationToken ct) =>
                (await service.GetAsync(id, draftId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelListingDraft").Produces<ListingDraftDto>();
        drafts.MapPut("/{draftId:guid}", async (Guid id, Guid draftId, SaveListingDraftRequest request, ListingDraftService service, CancellationToken ct) =>
                (await service.SaveAsync(id, draftId, request.ToInput(), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SaveChannelListingDraft").Produces<ListingDraftDto>();
        drafts.MapGet("/{draftId:guid}/issues", async (Guid id, Guid draftId, ListingDraftService service, CancellationToken ct) =>
                (await service.GetAsync(id, draftId, ct)).ToHttpResult(d => Results.Ok(d.Issues)))
            .RequirePermission("marketplaces.view").WithName("ListChannelListingDraftIssues").Produces<IReadOnlyList<ListingDraftIssueDto>>();
        drafts.MapPost("/{draftId:guid}/delete", async (Guid id, Guid draftId, DeleteListingDraftRequest request, ListingDraftService service, CancellationToken ct) =>
                (await service.DeleteAsync(id, draftId, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("DeleteChannelListingDraft");

        drafts.MapPost("/{draftId:guid}/reopen", async (Guid id, Guid draftId, MoveListingDraftRequest request, ListingDraftService service, CancellationToken ct) =>
                (await service.ReopenAsync(id, draftId, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("ReopenChannelListingDraft").Produces<ListingDraftDto>();

        drafts.MapPost("/{draftId:guid}/close", async (Guid id, Guid draftId, MoveListingDraftRequest request, ListingDraftService service, CancellationToken ct) =>
                (await service.CloseAsync(id, draftId, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("CloseChannelListingDraft").Produces<ListingDraftDto>();
        return api;
    }
}
