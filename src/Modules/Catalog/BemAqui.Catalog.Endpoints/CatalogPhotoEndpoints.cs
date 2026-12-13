using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Catalog.Application;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Catalog.Endpoints;

/// <summary>
/// Galeria de fotos do produto (CAT-10b): listar e baixar com <c>catalog.view</c>; enviar, ordenar, marcar variação e excluir com <c>catalog.edit</c>.
/// Tudo pela rota do produto (a rota genérica de anexos recusa o dono <c>ProductPhoto</c>); foto de outro produto responde 404. Sem envio por link.
/// </summary>
internal static class CatalogPhotoEndpoints
{
    public static void MapProductPhotos(this RouteGroupBuilder products)
    {
        products.MapGet("/{id:guid}/photos", async (Guid id, ProductPhotoService photos, CancellationToken ct) => (await photos.GalleryAsync(id, ct)).ToHttpResult())
            .RequirePermission("catalog.view").WithName("GetProductGallery").Produces<ProductGalleryView>();
        products.MapPost("/{id:guid}/photos", async (Guid id, IFormFile file, ProductPhotoService photos, CancellationToken ct) =>
            {
                // Revisão B3: recusa pelo tamanho declarado antes de ler o arquivo para a memória (o corpo já tem teto pelo RequestSizeLimit).
                if (file.Length > ProductPhotoService.MaxBytes)
                {
                    return ProductPhotoService.TooBig().ToProblem();
                }

                await using var content = file.OpenReadStream();
                return (await photos.UploadAsync(id, file.FileName, content, ct))
                    .ToHttpResult(saved => Results.Created($"/api/v1/catalog/products/{id}/photo/{saved.Photo.AttachmentId}", saved));
            })
            .RequirePermission("catalog.edit").DisableAntiforgery().WithName("UploadProductPhoto").Produces<ProductPhotoUploaded>(StatusCodes.Status201Created)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(ProductPhotoService.MaxRequestBytes),
                new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute { MultipartBodyLengthLimit = ProductPhotoService.MaxRequestBytes });
        products.MapPut("/{id:guid}/photos/order", async (Guid id, GalleryOrderInput input, ProductPhotoService photos, CancellationToken ct) =>
                (await photos.ReorderAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("catalog.edit").WithName("ReorderProductPhotos").Produces<ProductGalleryView>()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16 * 1024));
        products.MapPut("/{id:guid}/photos/{photoId:guid}/variant", async (Guid id, Guid photoId, PhotoVariantInput input, ProductPhotoService photos, CancellationToken ct) =>
                (await photos.SetVariantAsync(id, photoId, input, ct)).ToHttpResult())
            .RequirePermission("catalog.edit").WithName("SetProductPhotoVariant").Produces<ProductGalleryView>();
        products.MapDelete("/{id:guid}/photos/{photoId:guid}", async (Guid id, Guid photoId, ProductPhotoService photos, CancellationToken ct) =>
                (await photos.DeleteAsync(id, photoId, ct)).ToHttpResult())
            .RequirePermission("catalog.edit").WithName("DeleteProductPhoto");

        // O arquivo: só o anexo que está na galeria do produto (ou do pai da variação), limpo no antivírus.
        products.MapGet("/{id:guid}/photo/{attachmentId:guid}", async (Guid id, Guid attachmentId, ProductPhotoService photos, HttpContext http, CancellationToken ct) =>
            {
                var result = await photos.DownloadAsync(id, attachmentId, ct);
                if (result.IsFailure)
                {
                    return result.Error!.ToProblem();
                }

                AttachmentEndpoints.ApplyDownloadHeaders(http.Response);
                return Results.File(result.Value.Content, result.Value.ContentType, result.Value.FileName);
            })
            .RequirePermission("catalog.view").WithName("DownloadProductPhoto");
    }
}
