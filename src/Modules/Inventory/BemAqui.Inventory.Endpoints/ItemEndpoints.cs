using BemAqui.BuildingBlocks.Export;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Inventory.Application;
using BemAqui.Inventory.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Inventory.Endpoints;

/// <summary>Itens, unidades, categorias e garantia padrão (CAD-02a). Módulo <c>inventory</c> com as três camadas de acesso (CA 22).</summary>
internal static partial class ItemEndpoints
{
    public static IEndpointRouteBuilder MapItemEndpoints(this IEndpointRouteBuilder api)
    {
        var inventory = api.MapGroup("/inventory").WithTags("Estoque").RequireModule("inventory");
        MapItems(inventory.MapGroup("/items"));
        MapUnits(inventory.MapGroup("/units"));
        MapCategories(inventory.MapGroup("/categories"));
        MapItemLinks(inventory);
        inventory.MapGet("/warranty-defaults", async (WarrantyDefaultService service, CancellationToken ct) => Results.Ok(await service.ListAsync(ct)))
            .RequirePermission("inventory.view").WithName("ListWarrantyDefaults").Produces<IReadOnlyList<WarrantyDefaultDetail>>();
        inventory.MapPut("/warranty-defaults/{itemType}", async (ItemType itemType, WarrantyDefaultInput input, WarrantyDefaultService service, CancellationToken ct) =>
                (await service.UpdateAsync(itemType, input, ct)).ToHttpResult())
            .RequirePermission("inventory.edit").WithName("UpdateWarrantyDefault").Produces<WarrantyDefaultDetail>();
        return api;
    }

    private static void MapItems(RouteGroupBuilder items)
    {
        items.MapGet(string.Empty, async (string? q, ItemType? type, Guid? categoryId, bool? includeInactive, SupplyMode? supplyMode, int? page, int? pageSize, string? sort, ItemService service, CancellationToken ct) =>
                Results.Ok(await service.ListAsync(new ItemListQuery(q, type, categoryId, includeInactive == true, supplyMode), new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize, sort).Normalize(), ct)))
            .RequirePermission("inventory.view").WithName("ListItems").Produces<PagedList<ItemListItem>>();
        // EXP-05 CA 18: a lista em Excel com a busca, os filtros e a ordem da tela.
        items.MapGet("/export", (string? format, string? q, ItemType? type, Guid? categoryId, bool? includeInactive, SupplyMode? supplyMode, string? sort, HttpContext http, ItemService service,
                ListExportService export, CancellationToken ct) =>
                export.ExportAsync(http, format, (max, c) => ItemExports.LoadAsync(service, new ItemListQuery(q, type, categoryId, includeInactive == true, supplyMode), sort, max, c), ct))
            .RequirePermission("inventory.view").WithName("ExportItems");
        // CFG-05a CA 3 e 12: "Marcar como fabricado / comprado" em lote (até 500), com prévia; só inventory.edit, com limite de uso.
        items.MapPost("/supply-mode/preview", async (SupplyModeBatchInput input, ItemService service, CancellationToken ct) => (await service.PreviewSupplyModeAsync(input, ct)).ToHttpResult())
            .RequirePermission("inventory.edit").RequireRateLimiting(ItemService.SupplyModeRateLimitPolicy).WithName("PreviewItemsSupplyMode").Produces<SupplyModeBatchPreview>();
        items.MapPost("/supply-mode", async (SupplyModeBatchInput input, ItemService service, CancellationToken ct) => (await service.ApplySupplyModeAsync(input, ct)).ToHttpResult())
            .RequirePermission("inventory.edit").RequireRateLimiting(ItemService.SupplyModeRateLimitPolicy).WithName("ApplyItemsSupplyMode").Produces<SupplyModeBatchResult>();
        items.MapGet("/search", async (string? q, ItemService service, CancellationToken ct) => Results.Ok(await service.SearchHitsAsync(q, ct)))
            .RequirePermission("inventory.view").WithName("SearchItems").Produces<IReadOnlyList<ItemSearchHit>>();
        items.MapGet("/{id:guid}", async (Guid id, ItemService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("inventory.view").WithName("GetItem").Produces<ItemDetail>();
        items.MapPost(string.Empty, async (ItemInput input, ItemService service, CancellationToken ct) =>
                (await service.CreateAsync(input, ct)).ToHttpResult(saved => Results.Created("/api/v1/inventory/items/" + saved.Id, saved)))
            .RequirePermission("inventory.create").WithName("CreateItem").Produces<ItemDetail>(StatusCodes.Status201Created);
        items.MapPut("/{id:guid}", async (Guid id, ItemInput input, ItemService service, CancellationToken ct) => (await service.UpdateAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("inventory.edit").WithName("UpdateItem").Produces<ItemDetail>();
        items.MapPost("/{id:guid}/inactivate", async (Guid id, ItemService service, CancellationToken ct) => (await service.SetActiveAsync(id, false, ct)).ToHttpResult())
            .RequirePermission("inventory.edit").WithName("InactivateItem").Produces<ItemDetail>();
        items.MapPost("/{id:guid}/reactivate", async (Guid id, ItemService service, CancellationToken ct) => (await service.SetActiveAsync(id, true, ct)).ToHttpResult())
            .RequirePermission("inventory.edit").WithName("ReactivateItem").Produces<ItemDetail>();
        items.MapDelete("/{id:guid}", async (Guid id, ItemService service, CancellationToken ct) => (await service.DeleteAsync(id, ct)).ToHttpResult())
            .RequirePermission("inventory.delete").WithName("DeleteItem");
        // REC-01a CA 1: marcar o item de Serviço como plano de assinatura.
        items.MapPut("/{id:guid}/recurring", async (Guid id, ItemRecurringInput input, ItemService service, CancellationToken ct) =>
                (await service.SetRecurringAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("inventory.edit").WithName("SetItemRecurring").Produces<ItemDetail>();
    }
}
