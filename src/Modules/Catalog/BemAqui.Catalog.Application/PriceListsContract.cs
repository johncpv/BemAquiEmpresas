using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>
/// <see cref="IPriceLists"/> (PDV-01 CA 2): as tabelas de preço para a loja do PDV, com a "Balcão" criada no primeiro uso. Só a padrão e as de canal de
/// loja (PDV, Delivery, Loja virtual) servem de tabela da loja (CAT-03a CA 11). Para a conta do canal (MKT-00h CA 4): a padrão e as de canal Marketplace.
/// </summary>
public sealed class PriceListsContract(ICatalogDb db, CatalogDefaults defaults) : IPriceLists
{
    public async Task<IReadOnlyList<PriceListOption>> ActiveAsync(CancellationToken cancellationToken = default)
    {
        await defaults.DefaultPriceListAsync(cancellationToken);
        return await db.PriceLists.AsNoTracking()
            .Where(l => l.IsActive && (l.IsDefault || (l.Kind == PriceListKind.Channel && (l.Channel == PriceChannel.Pos || l.Channel == PriceChannel.Delivery || l.Channel == PriceChannel.Online))))
            .OrderByDescending(l => l.IsDefault).ThenBy(l => l.Name)
            .Select(l => new PriceListOption(l.Id, l.Name, l.IsActive, l.IsDefault, true, false, false)).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PriceListOption>> FindAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return ids.Count == 0
            ? []
            : await db.PriceLists.AsNoTracking().Where(l => ids.Contains(l.Id))
                .Select(l => new PriceListOption(l.Id, l.Name, l.IsActive, l.IsDefault,
                    l.IsDefault || (l.Kind == PriceListKind.Channel && (l.Channel == PriceChannel.Pos || l.Channel == PriceChannel.Delivery || l.Channel == PriceChannel.Online)),
                    l.Kind == PriceListKind.Channel && l.Channel == PriceChannel.Marketplace,
                    l.Kind == PriceListKind.Promotion, l.ValidFrom, l.ValidTo))
                .ToListAsync(cancellationToken);
    }

    public async Task<PriceListOption> DefaultAsync(CancellationToken cancellationToken = default)
    {
        var list = await defaults.DefaultPriceListAsync(cancellationToken);
        return new PriceListOption(list.Id, list.Name, list.IsActive, list.IsDefault, true, false, false);
    }

    public async Task<IReadOnlyList<PriceListOption>> ForMarketplaceAsync(CancellationToken cancellationToken = default)
    {
        await defaults.DefaultPriceListAsync(cancellationToken);
        return await db.PriceLists.AsNoTracking()
            .Where(l => l.IsActive && (l.IsDefault || (l.Kind == PriceListKind.Channel && l.Channel == PriceChannel.Marketplace)))
            .OrderByDescending(l => l.IsDefault).ThenBy(l => l.Name)
            .Select(l => new PriceListOption(l.Id, l.Name, l.IsActive, l.IsDefault, l.IsDefault, !l.IsDefault, false, l.ValidFrom, l.ValidTo)).ToListAsync(cancellationToken);
    }
}
