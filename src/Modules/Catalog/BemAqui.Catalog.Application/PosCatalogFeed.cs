using BemAqui.BuildingBlocks.Time;
using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using BemAqui.Inventory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>
/// <see cref="IPosCatalogFeed"/> (OFF-01): o produto com códigos de barras, preços das tabelas pedidas e a unidade do item (pelo
/// <see cref="IItems"/>). Custo e margem não entram (CA 12). Inclui desativados e excluídos para o <c>Pos</c> marcar como removidos.
/// </summary>
public sealed class PosCatalogFeed(ICatalogDb db, IItems items, PriceListPrices listPrices, TimeProvider clock) : IPosCatalogFeed
{
    public async Task<IReadOnlyList<PosFeedProduct>> FindAsync(IReadOnlyCollection<Guid> productIds, IReadOnlyCollection<Guid> priceListIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        ArgumentNullException.ThrowIfNull(priceListIds);
        if (productIds.Count == 0)
        {
            return [];
        }

        var ids = productIds.Distinct().ToList();
        var products = await db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(cancellationToken);
        if (products.Count == 0)
        {
            return [];
        }

        var found = products.Select(p => p.Id).ToList();
        var barcodes = (await db.ProductBarcodes.AsNoTracking().Where(b => found.Contains(b.ProductId)).OrderBy(b => b.Gtin).ToListAsync(cancellationToken))
            .ToLookup(b => b.ProductId);
        var lists = priceListIds.Distinct().ToList();
        var listRows = lists.Count == 0 ? [] : await db.PriceLists.AsNoTracking().Where(l => lists.Contains(l.Id)).ToListAsync(cancellationToken);
        var versions = listRows.ToDictionary(l => l.Id, l => l.Version);
        // Revisão M6: a tabela da loja só vale ativa e vigente; fora disso, o caixa vende pela "Balcão" (o preço desce com o id e a versão da tabela
        // da loja, que é a que o aparelho conhece). O caixa usa só a tabela da loja: promoção, cliente e as demais tabelas não descem.
        var today = BusinessTime.Today(clock);
        var fallback = listRows.Any(l => !PriceListRules.IsInForce(l, today))
            ? await db.PriceLists.AsNoTracking().FirstOrDefaultAsync(l => l.IsDefault, cancellationToken)
            : null;
        var sources = listRows.Select(l => PriceListRules.IsInForce(l, today) || fallback is null ? l : fallback).Distinct().ToList();
        // CAT-03a: o preço efetivo (na derivada, o da base com a regra), o mesmo do resolvedor.
        var effective = await listPrices.ForAsync(sources, found, cancellationToken);
        var prices = listRows
            .Select(l => (List: l, Source: PriceListRules.IsInForce(l, today) || fallback is null ? l : fallback))
            .SelectMany(x => found.Where(p => effective.ContainsKey((x.Source.Id, p))).Select(p => (Key: (ListId: x.List.Id, ProductId: p), Value: effective[(x.Source.Id, p)])))
            .ToList();
        var byProduct = prices.Select(p => (PriceListId: p.Key.ListId, ProductId: p.Key.ProductId, Price: p.Value)).ToLookup(i => i.ProductId);
        var units = (await items.FindAsync(products.Select(p => p.ItemId).Distinct().ToList(), cancellationToken)).ToDictionary(i => i.Id);
        return products.Select(p => new PosFeedProduct(
            p.Id,
            p.VariantOfProductId,
            p.SaleName,
            units.GetValueOrDefault(p.ItemId)?.UnitCode ?? string.Empty,
            p.ItemId,
            p.IsWeighable,
            p.Plu,
            p.IsActive && !p.IsDeleted && p.SellablePos && !p.HasVariants,
            barcodes[p.Id].Select(b => new PosFeedBarcode(b.Gtin, b.PackQuantity)).ToList(),
            byProduct[p.Id].Where(i => versions.ContainsKey(i.PriceListId)).OrderBy(i => i.PriceListId)
                .Select(i => new PosFeedPrice(i.PriceListId, i.Price, versions[i.PriceListId])).ToList(),
            units.GetValueOrDefault(p.ItemId)?.Code)).ToList();
    }

    public async Task<IReadOnlyList<Guid>> SellableIdsAsync(Guid? after, int take, CancellationToken cancellationToken = default)
    {
        var query = db.Products.AsNoTracking().Where(p => p.IsActive && p.SellablePos && !p.HasVariants);
        if (after is { } last)
        {
            query = query.Where(p => p.Id > last);
        }

        return await query.OrderBy(p => p.Id).Select(p => p.Id).Take(Math.Clamp(take, 1, 5000)).ToListAsync(cancellationToken);
    }
}
