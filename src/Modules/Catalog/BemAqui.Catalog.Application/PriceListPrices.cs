using BemAqui.Catalog.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>
/// Preço efetivo de produtos em tabelas (CAT-03a): a linha da própria tabela (preço fixo ou exceção) e, na derivada, o preço da base com a regra
/// (± % ou ± R$ e o arredondamento). Uma conta só para o resolvedor, a consulta rápida, a vitrine e o feed do caixa: a derivada nunca tem dois valores.
/// </summary>
public sealed class PriceListPrices(ICatalogDb db)
{
    /// <summary>Preço por (tabela, produto); par sem preço fica fora.</summary>
    public async Task<Dictionary<(Guid ListId, Guid ProductId), decimal>> ForAsync(
        IReadOnlyCollection<PriceList> lists, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lists);
        ArgumentNullException.ThrowIfNull(productIds);
        var result = new Dictionary<(Guid, Guid), decimal>();
        if (lists.Count == 0 || productIds.Count == 0)
        {
            return result;
        }

        var ids = lists.Select(l => l.Id)
            .Concat(lists.Where(l => l.RuleKind == PriceRuleKind.BaseList && l.BaseListId is not null).Select(l => l.BaseListId!.Value))
            .Distinct().ToList();
        var products = productIds.Distinct().ToList();
        var own = (await db.PriceListItems.AsNoTracking()
                .Where(i => ids.Contains(i.PriceListId) && products.Contains(i.ProductId) && i.MinQuantity == 1m)
                .Select(i => new { i.PriceListId, i.ProductId, i.Price })
                .ToListAsync(cancellationToken))
            .ToDictionary(i => (i.PriceListId, i.ProductId), i => i.Price);
        foreach (var list in lists)
        {
            foreach (var product in products)
            {
                if (Effective(list, product, own) is { } price)
                {
                    result[(list.Id, product)] = price;
                }
            }
        }

        return result;
    }

    /// <summary>Preço efetivo com as linhas já lidas (a da tabela, senão a derivada da base).</summary>
    public static decimal? Effective(PriceList list, Guid productId, IReadOnlyDictionary<(Guid, Guid), decimal> rows)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.TryGetValue((list.Id, productId), out var own))
        {
            return own;
        }

        return list.RuleKind == PriceRuleKind.BaseList && list.BaseListId is { } baseId && rows.TryGetValue((baseId, productId), out var basePrice)
            ? PriceListRules.Derive(basePrice, list)
            : null;
    }
}
