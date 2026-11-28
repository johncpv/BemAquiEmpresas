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
        return api;
    }
}
