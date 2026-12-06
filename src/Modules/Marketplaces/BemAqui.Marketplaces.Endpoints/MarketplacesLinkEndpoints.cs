using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Export;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>"Vincular" (MKT-00e2 CA 10): o anúncio, a variação (obrigatória no anúncio com variações), o produto e a quantidade por unidade vendida, como texto (inteiro de 1 ao teto).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LinkListingRequest(Guid ListingId, Guid? VariationId, Guid ProductId, string? UnitsPerSale)
{
    internal LinkItemInput ToInput() => new(ListingId, VariationId, ProductId, UnitsPerSale);
}

/// <summary>"Trocar vínculo" (CA 13): o produto, a quantidade e a versão do vínculo lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChangeLinkRequest(Guid ProductId, string? UnitsPerSale, uint Version);

/// <summary>"Desvincular" (CA 13): a versão do vínculo lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UnlinkRequest(uint Version);

/// <summary>"Vincular N anúncios" do lote de sugestões (CA 8): os vínculos sugeridos marcados na prévia.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApplySuggestionsRequest(IReadOnlyList<Guid> LinkIds);

/// <summary>"Vincular N anúncios" da planilha (CA 16): os itens da prévia, conferidos de novo no servidor.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApplySheetRequest(IReadOnlyList<LinkListingRequest> Items);

/// <summary>
/// Rotas do vínculo de anúncios (MKT-00e2), com as três camadas: ver, contagens e exportar com <c>marketplaces.view</c>; vincular, trocar, desvincular, sugestões,
/// desfazer e importar planilha com <c>marketplaces.edit</c> (revisão §7). A conta, o anúncio, a variação e o vínculo vêm do id da URL, no banco do tenant: de outra
/// conta ou de outra empresa, 404 (IDOR). Exportar e a prévia da planilha têm limite de taxa. Nada aqui chama o canal.
/// </summary>
internal static class MarketplacesLinkEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesLinkEndpoints(this IEndpointRouteBuilder api)
    {
        var accounts = api.MapGroup("/marketplaces/accounts/{id:guid}/links").WithTags("Canais de venda").RequireModule("marketplaces");
        accounts.MapPost(string.Empty, async (Guid id, LinkListingRequest request, ListingLinkService service, CancellationToken ct) =>
                (await service.LinkAsync(id, request.ToInput(), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("LinkChannelListing").Produces<ListingLinkDto>();
        accounts.MapPut("/{linkId:guid}", async (Guid id, Guid linkId, ChangeLinkRequest request, ListingLinkService service, CancellationToken ct) =>
                (await service.ChangeAsync(id, linkId, request.ProductId, request.UnitsPerSale, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("ChangeChannelListingLink").Produces<ListingLinkDto>();
        accounts.MapPost("/{linkId:guid}/unlink", async (Guid id, Guid linkId, UnlinkRequest request, ListingLinkService service, CancellationToken ct) =>
                (await service.UnlinkAsync(id, linkId, request.Version, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("UnlinkChannelListing");
        accounts.MapPost("/suggestions/preview", async (Guid id, ListingLinkService service, CancellationToken ct) => (await service.PreviewSuggestionsAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesSheetPolicy.Name).WithName("PreviewChannelLinkSuggestions").Produces<SuggestionPreviewDto>();
        accounts.MapPost("/suggestions/apply", async (Guid id, ApplySuggestionsRequest request, ListingLinkService service, CancellationToken ct) =>
                (await service.ApplySuggestionsAsync(id, request.LinkIds ?? [], ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("ApplyChannelLinkSuggestions").Produces<LinkBatchResult>();
        accounts.MapPost("/batches/{batchId:guid}/undo", async (Guid id, Guid batchId, ListingLinkService service, CancellationToken ct) =>
                (await service.UndoBatchAsync(id, batchId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("UndoChannelLinkBatch").Produces<LinkUndoResult>();
        accounts.MapGet("/export", async (Guid id, LinkSheetService service, CancellationToken ct) =>
            {
                var file = await service.ExportAsync(id, ct);
                return file.IsFailure ? file.Error!.ToProblem() : Results.File(file.Value.Content, XlsxTabularExporter.XlsxContentType, file.Value.FileName);
            })
            .RequirePermission("marketplaces.view").RequireRateLimiting(MarketplacesSheetPolicy.Name).WithName("ExportChannelListingLinks");
        accounts.MapPost("/sheet/preview", async (Guid id, IFormFile file, LinkSheetService service, IOptions<ListingLinkOptions> options, CancellationToken ct) =>
                await ReadFileAsync(file, options.Value.MaxSheetBytes, ct) is { } content
                    ? (await service.PreviewAsync(id, content, ct)).ToHttpResult()
                    : Error.Validation(LinkSheetService.InvalidFileCode, $"A planilha passa de {options.Value.MaxSheetBytes / (1024 * 1024)} MB. Divida em arquivos menores.").ToProblem())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesSheetPolicy.Name).DisableAntiforgery().WithName("PreviewChannelLinkSheet").Produces<SheetPreviewDto>();
        accounts.MapPost("/sheet/apply", async (Guid id, ApplySheetRequest request, LinkSheetService service, CancellationToken ct) =>
                (await service.ApplyAsync(id, (request.Items ?? []).Select(i => i.ToInput()).ToList(), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("ApplyChannelLinkSheet").Produces<LinkBatchResult>();

        var links = api.MapGroup("/marketplaces").WithTags("Canais de venda").RequireModule("marketplaces");
        links.MapGet("/links/summary", async (ListingLinkService service, CancellationToken ct) => Results.Ok(await service.SummaryAsync(ct)))
            .RequirePermission("marketplaces.view").WithName("GetChannelLinkSummary").Produces<LinkSummaryDto>();
        links.MapGet("/products", async (string? q, ListingLinkService service, CancellationToken ct) => Results.Ok(await service.SearchProductsAsync(q, ct)))
            .RequirePermission("marketplaces.edit").WithName("SearchChannelLinkProducts").Produces<IReadOnlyList<LinkProductOption>>();
        links.MapGet("/products/{productId:guid}/links", async (Guid productId, ListingLinkService service, CancellationToken ct) => Results.Ok(await service.ProductLinksAsync(productId, ct)))
            .RequirePermission("marketplaces.view").WithName("GetProductChannelLinks").Produces<ProductLinksDto>();
        return api;
    }

    /// <summary>Lê o arquivo em memória até o teto; passou, nulo (nunca vai para disco e o nome do arquivo não é usado).</summary>
    private static async Task<byte[]?> ReadFileAsync(IFormFile file, long max, CancellationToken ct)
    {
        if (file.Length > max)
        {
            return null;
        }

        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > max)
            {
                return null;
            }
        }

        return buffer.ToArray();
    }
}
