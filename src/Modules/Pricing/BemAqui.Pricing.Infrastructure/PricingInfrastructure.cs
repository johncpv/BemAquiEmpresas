using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Pricing.Application;
using BemAqui.Pricing.Contracts;
using BemAqui.Pricing.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Pricing.Infrastructure;

public static class PricingInfrastructure
{
    /// <summary>
    /// Precificação (PRC-01, ADR 0055): política e exceções por categoria (auditadas no módulo <c>pricing</c>), o contrato <see cref="IPricingPolicy"/>
    /// e o estado "aguardando configuração" do menu.
    /// </summary>
    public static IServiceCollection AddPricingInfrastructure(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<PricingPolicyService>();
        services.TryAddScoped<PricingCategoryRuleService>();
        services.TryAddScoped<MinimumReductionAlerts>();
        services.TryAddScoped<CostSheetEvaluator>();
        services.TryAddScoped<CostSheetService>();
        services.TryAddScoped<PricingLookups>();
        services.TryAddScoped<PricingPolicyContract>();
        services.TryAddScoped<IPricingPolicy>(sp => sp.GetRequiredService<PricingPolicyContract>());
        services.TryAddScoped<ItemPricingContract>();
        services.TryAddScoped<IItemPricing>(sp => sp.GetRequiredService<ItemPricingContract>());
        services.TryAddScoped<IMinimumPrices>(sp => sp.GetRequiredService<ItemPricingContract>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IModuleSetupState, PricingPolicyContract>());
        // PRC-05: fila e job do recálculo, consumidores dos gatilhos e "Preços a revisar".
        services.TryAddScoped<IPriceRecalcJobs, HangfirePriceRecalcJobs>();
        services.TryAddScoped<PriceRecalcTrigger>();
        services.TryAddScoped<PriceRecalcProcessor>();
        services.TryAddScoped<PriceRecalcConsumers>();
        services.TryAddScoped<PriceReviewService>();
        services.AddAuditableEntity<PriceReview>("pricing");
        services.AddAuditableEntity<PricingPolicy>("pricing");
        services.AddAuditableEntity<PricingCategoryRule>("pricing");
        services.AddAuditableEntity<CostSheet>("pricing");
        services.AddAuditableEntity<CostSheetLine>("pricing");
        return services;
    }
}
