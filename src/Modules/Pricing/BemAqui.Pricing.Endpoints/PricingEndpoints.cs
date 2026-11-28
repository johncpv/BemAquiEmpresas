using BemAqui.BuildingBlocks.Web;
using BemAqui.Pricing.Application;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Pricing.Endpoints;

/// <summary>
/// Precificação (PRC-01): módulo <c>pricing</c> (403 <c>module_not_released</c>), ler com <c>pricing.view</c> (que inclui ver custo) e gravar com
/// <c>pricing.edit</c>. Respostas sem cache (a política é sigilo comercial).
/// </summary>
internal static class PricingEndpoints
{
    public static IEndpointRouteBuilder MapPricingEndpoints(this IEndpointRouteBuilder api)
    {
        var root = api.MapGroup("/pricing").WithTags("Precificação").RequireModule(PricingPolicyContract.Module)
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });

        root.MapGet("/policy", async (PricingPolicyService service, CancellationToken ct) => Results.Ok(await service.GetAsync(ct)))
            .RequirePermission("pricing.view").WithName("GetPricingPolicy").Produces<PricingPolicyView>();
        root.MapPut("/policy", async (PricingPolicyInput input, PricingPolicyService service, CancellationToken ct) => (await service.SaveAsync(input, ct)).ToHttpResult())
            .RequirePermission("pricing.edit").WithName("SavePricingPolicy").Produces<PricingPolicySaved>();
        // Exemplo vivo (CA 7): o mesmo motor do servidor, sem gravar; a tela chama enquanto a pessoa digita.
        root.MapPost("/policy/preview", (PricingPolicyInput input) => PricingPolicyService.Preview(input).ToHttpResult())
            .RequirePermission("pricing.view").WithName("PreviewPricingPolicy").Produces<PricingExample>();

        root.MapGet("/category-rules", async (PricingCategoryRuleService service, CancellationToken ct) => Results.Ok(await service.ListAsync(ct)))
            .RequirePermission("pricing.view").WithName("ListPricingCategoryRules").Produces<IReadOnlyList<PricingCategoryRuleView>>();
        root.MapGet("/category-rules/categories", async (PricingCategoryRuleService service, CancellationToken ct) => Results.Ok(await service.CategoryOptionsAsync(ct)))
            .RequirePermission("pricing.view").WithName("ListPricingCategories").Produces<IReadOnlyList<PricingCategoryOption>>();
        root.MapPut("/category-rules/{categoryId:guid}", async (Guid categoryId, PricingCategoryRuleInput input, PricingCategoryRuleService service, CancellationToken ct) =>
                (await service.SaveAsync(categoryId, input, ct)).ToHttpResult())
            .RequirePermission("pricing.edit").WithName("SavePricingCategoryRule").Produces<PricingCategoryRuleView>();
        root.MapDelete("/category-rules/{categoryId:guid}", async (Guid categoryId, PricingCategoryRuleService service, CancellationToken ct) =>
                (await service.RemoveAsync(categoryId, ct)).ToHttpResult())
            .RequirePermission("pricing.edit").WithName("RemovePricingCategoryRule");

        // PRC-02: ficha de custo do item (ler e prévia com pricing.view, que já é "ver custo"; gravar com pricing.edit).
        root.MapGet("/items/{itemId:guid}/cost-sheet", async (Guid itemId, CostSheetService service, CancellationToken ct) => (await service.GetAsync(itemId, ct)).ToHttpResult())
            .RequirePermission("pricing.view").WithName("GetItemCostSheet").Produces<CostSheetView>();
        root.MapPut("/items/{itemId:guid}/cost-sheet", async (Guid itemId, CostSheetInput input, CostSheetService service, CancellationToken ct) =>
                (await service.SaveAsync(itemId, input, ct)).ToHttpResult())
            .RequirePermission("pricing.edit").WithName("SaveItemCostSheet").Produces<CostSheetView>();
        root.MapPost("/items/{itemId:guid}/cost-sheet/preview", async (Guid itemId, CostSheetInput input, CostSheetService service, CancellationToken ct) =>
                (await service.PreviewAsync(itemId, input, ct)).ToHttpResult())
            .RequirePermission("pricing.view").WithName("PreviewItemCostSheet").Produces<CostSheetView>();

        var options = root.MapGroup("/options");
        options.MapGet("/items", async (string? q, PricingLookups service, CancellationToken ct) => Results.Ok(await service.ItemsAsync(q, ct)))
            .RequirePermission("pricing.view").WithName("ListPricingItems").Produces<IReadOnlyList<PricingItemOption>>();
        options.MapGet("/positions", async (PricingLookups service, CancellationToken ct) => Results.Ok(await service.PositionsAsync(ct)))
            .RequirePermission("pricing.view").WithName("ListPricingPositions").Produces<IReadOnlyList<PricingPositionOption>>();
        options.MapGet("/work-centers", async (PricingLookups service, CancellationToken ct) => Results.Ok(await service.WorkCentersAsync(ct)))
            .RequirePermission("pricing.view").WithName("ListPricingWorkCenters").Produces<IReadOnlyList<PricingWorkCenterOption>>();
        options.MapGet("/installers", async (string? q, PricingLookups service, CancellationToken ct) => Results.Ok(await service.InstallersAsync(q, ct)))
            .RequirePermission("pricing.view").WithName("ListPricingInstallers").Produces<IReadOnlyList<PricingPartyOption>>();
        return api;
    }
}
