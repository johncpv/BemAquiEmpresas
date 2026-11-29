using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Contracts;
using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Apoio do plano de assinatura no orçamento (REC-01a CA 2): se o recurso está liberado, o dia de vencimento padrão do tenant (parâmetro
/// <see cref="DueDayKey"/>, 10 sem valor) e a mensalidade da tabela padrão do Catálogo quando o plano tem produto lá.
/// </summary>
public sealed class QuoteSubscriptionPlans(ICommercialDb db, ISellableProducts sellable, TenantContextHolder tenant)
{
    public const string ModuleCode = "subscriptions";

    /// <summary>Parâmetro do tenant (<c>commercial.parameters</c>): dia de vencimento padrão das assinaturas; sem valor, 10.</summary>
    public const string DueDayKey = "subscriptions.default_due_day";

    public bool Released => tenant.Resolved?.IsReleased(ModuleCode) == true;

    public async Task<int> DefaultDueDayAsync(CancellationToken ct)
    {
        var value = await db.CommercialParameters.AsNoTracking().Where(p => p.Key == DueDayKey).Select(p => p.Value).FirstOrDefaultAsync(ct);
        return value is { } v && v >= 1 && v <= 28 ? (int)v : SubscriptionTerms.DefaultDueDay;
    }

    /// <summary>Preço do produto do Catálogo ligado ao item, na tabela padrão (a "tabela do cliente" ainda não existe); null sem produto ou sem preço.</summary>
    public async Task<decimal?> CatalogPriceAsync(Guid itemId, CancellationToken ct)
    {
        var links = await sellable.ItemLinksAsync(null, [itemId], ct);
        if (links.Count == 0)
        {
            return null;
        }

        var products = await sellable.FindManyAsync(links.Select(l => l.ProductId).ToList(), ct);
        return products.Where(p => p.IsActive && p.Price is > 0).OrderBy(p => p.ProductId).Select(p => p.Price).FirstOrDefault();
    }
}
