using BemAqui.Pricing.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace BemAqui.Pricing.Application;

/// <summary>Dados do módulo Pricing (ADR 0006): os handlers do módulo só enxergam estas tabelas (schema <c>pricing</c>).</summary>
public interface IPricingDb
{
    DbSet<PricingPolicy> PricingPolicies { get; }

    DbSet<PricingCategoryRule> PricingCategoryRules { get; }

    DbSet<CostSheet> CostSheets { get; }

    DbSet<CostSheetLine> CostSheetLines { get; }

    DbSet<ItemPrice> ItemPrices { get; }

    DbSet<PriceReview> PriceReviews { get; }

    DbSet<PriceRecalcRequest> PriceRecalcRequests { get; }

    DbSet<PriceRecalcSchedule> PriceRecalcSchedules { get; }

    /// <summary>Transação e SQL da fila (PRC-05: <c>ON CONFLICT</c> e <c>FOR UPDATE SKIP LOCKED</c>), sempre no schema <c>pricing</c>.</summary>
    Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade Database { get; }

    /// <summary>Para refazer o lote do recálculo depois de um conflito de versão (revisão de segurança B1).</summary>
    ChangeTracker ChangeTracker { get; }

    EntityEntry<TEntity> Entry<TEntity>(TEntity entity)
        where TEntity : class;

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Schema do módulo.</summary>
public static class PricingSchema
{
    public const string Name = "pricing";
}
