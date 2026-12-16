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

/// <summary>Escolher ou trocar a categoria do canal (MKT-06b CA 6): a nova, a versão lida e a confirmação de apagar os valores que não existem na nova.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SetListingDraftCategoryRequest(string CategoryId, uint Version, bool ConfirmDrop = false);

/// <summary>Um valor da ficha técnica: <c>Clear</c> volta ao que vem do produto.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ListingDraftAttributeValueRequest(string AttributeId, string? ValueId = null, string? Value = null, string? Unit = null, bool Clear = false);

/// <summary>Salvar a ficha técnica (MKT-06b CA 8): só os campos mudados e a versão lida.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveListingDraftAttributesRequest(IReadOnlyList<ListingDraftAttributeValueRequest> Values, uint Version)
{
    internal SaveDraftAttributesInput ToInput() =>
        new((Values ?? []).Select(v => new DraftAttributeInput(v.AttributeId, v.ValueId, v.Value, v.Unit, v.Clear)).ToList(), Version);
}

/// <summary>Salvar as fotos da ficha (MKT-06c CA 1): os anexos da galeria na ordem do anúncio (o primeiro é a principal) e a versão lida.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveListingDraftPicturesRequest(IReadOnlyList<Guid> AttachmentIds, uint Version);

/// <summary>Salvar a descrição do anúncio (MKT-06c CA 8): o texto ("Própria deste anúncio") ou <c>UseProduct</c> ("Voltar à do produto") e a versão lida.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveListingDraftDescriptionRequest(string? Text, uint Version, bool UseProduct = false);

/// <summary>"Publicar no {canal}" (MKT-06d CA 4): a versão da ficha e a da prévia vistas, e o código do autenticador quando a publicação pede 2FA.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PublishListingDraftRequest(uint Version, string PreviewVersion, string? Code = null);

/// <summary>"Tentar de novo" (MKT-06d CA 8): a versão da ficha lida e o código do autenticador quando a publicação pede 2FA.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RetryListingDraftRequest(uint Version, string? Code = null);

/// <summary>Escolher as variações da ficha (MKT-06e CA 1): os produtos de variação marcados e a versão lida.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SelectListingDraftVariationsRequest(IReadOnlyList<Guid>? ProductIds, uint Version);

/// <summary>Ligar a grade ao canal (MKT-06e CA 2): atributos da grade aos atributos de variação do canal e valores aos valores da lista (ou texto).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LinkListingDraftVariationsRequest(IReadOnlyList<VariationAttributeInput>? Attributes, IReadOnlyList<VariationValueInput>? Values, uint Version);

/// <summary>
/// Rotas da ficha do anúncio (MKT-06a), com as três camadas: ler com <c>marketplaces.view</c>; criar, salvar e excluir o rascunho com <c>marketplaces.edit</c>
/// (publicar e tentar de novo, com <c>marketplaces.publish</c>, na 06d). A conta e a ficha vêm do id da URL, no banco do tenant: de outra conta ou de outra empresa, 404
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

        // MKT-06b: categoria e ficha técnica. Ler com marketplaces.view (sem gravar na empresa); escolher a categoria, salvar a ficha técnica e conferir com o canal
        // com marketplaces.edit. A árvore e a busca leem o cache da plataforma (só leitura).
        drafts.MapGet("/{draftId:guid}/specs", async (Guid id, Guid draftId, ListingSpecService service, CancellationToken ct) =>
                (await service.GetAsync(id, draftId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelListingDraftSpecs").Produces<ListingDraftSpecsDto>();
        drafts.MapPut("/{draftId:guid}/category", async (Guid id, Guid draftId, SetListingDraftCategoryRequest request, ListingSpecService service, CancellationToken ct) =>
                (await service.SetCategoryAsync(id, draftId, new SetDraftCategoryInput(request.CategoryId, request.Version, request.ConfirmDrop), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SetChannelListingDraftCategory").Produces<ListingDraftSpecsDto>();
        drafts.MapPut("/{draftId:guid}/attributes", async (Guid id, Guid draftId, SaveListingDraftAttributesRequest request, ListingSpecService service, CancellationToken ct) =>
                (await service.SaveAttributesAsync(id, draftId, request.ToInput(), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SaveChannelListingDraftAttributes").Produces<ListingDraftSpecsDto>();
        drafts.MapPost("/{draftId:guid}/check", async (Guid id, Guid draftId, MoveListingDraftRequest request, ListingSpecService service, CancellationToken ct) =>
                (await service.CheckAsync(id, draftId, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("CheckChannelListingDraft").Produces<ListingDraftSpecsDto>();

        // MKT-06c: fotos e descrição. Ler com marketplaces.view (sem gravar); escolher as fotos e salvar a descrição com marketplaces.edit; reenviar a descrição do
        // anúncio publicado com marketplaces.publish (pela fila). Foto de outro produto, ficha de outra conta ou empresa: 404.
        drafts.MapGet("/{draftId:guid}/media", async (Guid id, Guid draftId, ListingMediaService service, CancellationToken ct) =>
                (await service.GetAsync(id, draftId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelListingDraftMedia").Produces<ListingDraftMediaDto>();
        drafts.MapPut("/{draftId:guid}/pictures", async (Guid id, Guid draftId, SaveListingDraftPicturesRequest request, ListingMediaService service, CancellationToken ct) =>
                (await service.SavePicturesAsync(id, draftId, new SaveDraftPicturesInput(request.AttachmentIds ?? [], request.Version), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SaveChannelListingDraftPictures").Produces<ListingDraftMediaDto>();
        drafts.MapPut("/{draftId:guid}/description", async (Guid id, Guid draftId, SaveListingDraftDescriptionRequest request, ListingMediaService service, CancellationToken ct) =>
                (await service.SaveDescriptionAsync(id, draftId, new SaveDraftDescriptionInput(request.Text, request.UseProduct, request.Version), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SaveChannelListingDraftDescription").Produces<ListingDraftMediaDto>();
        drafts.MapPost("/{draftId:guid}/description/resend", async (Guid id, Guid draftId, MoveListingDraftRequest request, ListingMediaService service, CancellationToken ct) =>
                (await service.ResendDescriptionAsync(id, draftId, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.publish").WithName("ResendChannelListingDraftDescription").Produces<ListingDraftMediaDto>();
        drafts.MapPost("/{draftId:guid}/pictures/retry", async (Guid id, Guid draftId, MoveListingDraftRequest request, ListingMediaService service, CancellationToken ct) =>
                (await service.RetryPicturesAsync(id, draftId, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.publish").WithName("RetryChannelListingDraftPictures").Produces<ListingDraftMediaDto>();

        // MKT-06d: publicar e acompanhar a moderação. A prévia (ler, sem gravar) e pedir ao canal as leituras da prévia (tarifas e perfil, pela fila) com
        // marketplaces.view; publicar e tentar de novo com marketplaces.publish; criar outra ficha a partir da encerrada com marketplaces.edit.
        drafts.MapGet("/{draftId:guid}/preview", async (Guid id, Guid draftId, ListingPublishService service, CancellationToken ct) =>
                (await service.PreviewAsync(id, draftId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelListingDraftPreview").Produces<ListingPublishPreviewDto>();
        drafts.MapPost("/{draftId:guid}/preview/refresh", async (Guid id, Guid draftId, ListingPublishService service, CancellationToken ct) =>
                (await service.RefreshAsync(id, draftId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("RefreshChannelListingDraftPreview");
        drafts.MapPost("/{draftId:guid}/publish", async (Guid id, Guid draftId, PublishListingDraftRequest request, ListingPublishService service, CancellationToken ct) =>
                (await service.PublishAsync(id, draftId, new PublishListingDraftInput(request.Version, request.PreviewVersion ?? string.Empty, request.Code), ct)).ToHttpResult())
            .RequirePermission("marketplaces.publish").WithName("PublishChannelListingDraft").Produces<ListingPublishPreviewDto>();
        drafts.MapPost("/{draftId:guid}/retry", async (Guid id, Guid draftId, RetryListingDraftRequest request, ListingPublishService service, CancellationToken ct) =>
                (await service.RetryAsync(id, draftId, request.Version, request.Code, ct)).ToHttpResult())
            .RequirePermission("marketplaces.publish").WithName("RetryChannelListingDraft").Produces<ListingPublishPreviewDto>();
        drafts.MapPost("/{draftId:guid}/copy", async (Guid id, Guid draftId, ListingPublishService service, CancellationToken ct) =>
                (await service.CopyAsync(id, draftId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("CopyChannelListingDraft").Produces<ListingDraftCopyDto>();

        // MKT-06e: variações da ficha de pai de grade. Ler com marketplaces.view (sem gravar); escolher e ligar ao canal com marketplaces.edit; "Tentar de novo só
        // as que faltam" com marketplaces.publish. Variação de outro produto, ficha de outra conta ou empresa: 404.
        drafts.MapGet("/{draftId:guid}/variations", async (Guid id, Guid draftId, ListingVariationService service, CancellationToken ct) =>
                (await service.GetAsync(id, draftId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelListingDraftVariations").Produces<ListingDraftVariationsDto>();
        drafts.MapPut("/{draftId:guid}/variations", async (Guid id, Guid draftId, SelectListingDraftVariationsRequest request, ListingVariationService service, CancellationToken ct) =>
                (await service.SelectAsync(id, draftId, new SelectDraftVariationsInput(request.ProductIds, request.Version), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SelectChannelListingDraftVariations").Produces<ListingDraftVariationsDto>();
        drafts.MapPut("/{draftId:guid}/variations/links", async (Guid id, Guid draftId, LinkListingDraftVariationsRequest request, ListingVariationService service, CancellationToken ct) =>
                (await service.LinkAsync(id, draftId, new LinkDraftVariationsInput(request.Attributes, request.Values, request.Version), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("LinkChannelListingDraftVariations").Produces<ListingDraftVariationsDto>();
        drafts.MapPost("/{draftId:guid}/variations/retry", async (Guid id, Guid draftId, RetryListingDraftRequest request, ListingPublishService service, CancellationToken ct) =>
                (await service.RetryMissingAsync(id, draftId, request.Version, request.Code, ct)).ToHttpResult())
            .RequirePermission("marketplaces.publish").WithName("RetryChannelListingDraftVariations").Produces<ListingPublishPreviewDto>();

        var categories = api.MapGroup("/marketplaces/accounts/{id:guid}/categories").WithTags("Canais de venda").RequireModule("marketplaces");
        categories.MapGet(string.Empty, async (Guid id, string? parent, ListingSpecService service, CancellationToken ct) =>
                (await service.ChildrenAsync(id, parent, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelCategories").Produces<ChannelCategoryListDto>();
        categories.MapGet("/search", async (Guid id, string? q, ListingSpecService service, CancellationToken ct) =>
                (await service.SearchAsync(id, q, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("SearchChannelCategories").Produces<ChannelCategoryListDto>();
        return api;
    }
}
