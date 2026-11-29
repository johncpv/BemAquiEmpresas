using BemAqui.Catalog.Contracts;
using BemAqui.Pricing.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Application;

/// <summary>
/// O que o orçamento lê de fora para formar o preço (PRC-03, ADR 0006): a ficha e o custo vivo pelo contrato do Pricing, o arredondamento da política e
/// o preço da tabela pelo resolvedor do Catálogo (CAT-03a: canal Venda direta e o cliente do orçamento). Sem política, nada: o orçamento segue como
/// antes (CA 1).
/// </summary>
public sealed class QuotePricingSource(IItemPricing itemPricing, IPricingPolicy policy, ISellableProducts products, IPriceResolver resolver)
{
    public Task<ItemPricingSnapshot?> ForItemAsync(Guid itemId, CancellationToken ct) => itemPricing.ForItemAsync(itemId, ct);

    public Task<IReadOnlyList<LiveUnitCost>> LiveUnitCostsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken ct) => itemPricing.LiveUnitCostsAsync(itemIds, ct);

    /// <summary>Arredondamento da política; centavo sem política.</summary>
    public async Task<PriceRounding> RoundingAsync(CancellationToken ct) => (await policy.CurrentAsync(ct))?.Rounding ?? PriceRounding.Cent;

    /// <summary>
    /// Preço do item na tabela (PRC-03 CA 5, CAT-03a CA 8): o do produto ativo ligado ao item, pelo resolvedor (promoção &gt; cliente &gt; Venda direta
    /// &gt; padrão). Com mais de um produto ligado e preços diferentes, nenhum (o sugerido vale). Sem tabela nova, é o preço e a versão da padrão de antes.
    /// </summary>
    public async Task<ResolvedPrice?> ListPriceAsync(Guid itemId, Guid? customerId, CancellationToken ct)
    {
        var links = await products.ItemLinksAsync(null, [itemId], ct);
        if (links.Count == 0)
        {
            return null;
        }

        var found = (await products.FindManyAsync(links.Select(l => l.ProductId).Distinct().ToList(), ct)).Where(p => p.IsActive && p.ItemId == itemId).ToList();
        if (found.Count == 0)
        {
            return null;
        }

        var resolved = await resolver.ResolveAsync(found.Select(p => p.ProductId).ToList(), new PriceContext(SalesChannel.DirectSale, customerId), ct);
        var prices = resolved.Values.GroupBy(r => r.Price).ToList();
        return prices.Count == 1 ? prices[0].OrderBy(r => r.ProductId).First() : null;
    }
}
