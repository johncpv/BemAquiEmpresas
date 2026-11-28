using BemAqui.Catalog.Contracts;
using BemAqui.Pricing.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Application;

/// <summary>
/// O que o orçamento lê de fora para formar o preço (PRC-03, ADR 0006): a ficha e o custo vivo pelo contrato do Pricing, o arredondamento da política e
/// o preço da tabela padrão pelo Catálogo. Sem política, nada: o orçamento segue como antes (CA 1). A CAT-03a troca a leitura da tabela pelo resolvedor.
/// </summary>
public sealed class QuotePricingSource(IItemPricing itemPricing, IPricingPolicy policy, ISellableProducts products)
{
    public Task<ItemPricingSnapshot?> ForItemAsync(Guid itemId, CancellationToken ct) => itemPricing.ForItemAsync(itemId, ct);

    public Task<IReadOnlyList<LiveUnitCost>> LiveUnitCostsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken ct) => itemPricing.LiveUnitCostsAsync(itemIds, ct);

    /// <summary>Arredondamento da política; centavo sem política.</summary>
    public async Task<PriceRounding> RoundingAsync(CancellationToken ct) => (await policy.CurrentAsync(ct))?.Rounding ?? PriceRounding.Cent;

    /// <summary>
    /// Preço do item na tabela padrão (CA 5): o do produto ativo ligado ao item; com mais de um produto ligado e preços diferentes, nenhum (o sugerido vale).
    /// </summary>
    public async Task<decimal?> ListPriceAsync(Guid itemId, CancellationToken ct)
    {
        var links = await products.ItemLinksAsync(null, [itemId], ct);
        if (links.Count == 0)
        {
            return null;
        }

        var found = await products.FindManyAsync(links.Select(l => l.ProductId).Distinct().ToList(), ct);
        var prices = found.Where(p => p.IsActive && p.ItemId == itemId && p.Price is not null).Select(p => p.Price!.Value).Distinct().ToList();
        return prices.Count == 1 ? prices[0] : null;
    }
}
