using BemAqui.Catalog.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Links;

namespace BemAqui.Marketplaces.Application.Stock;

/// <summary>
/// Seção <c>Marketplaces:PublishedStock</c> (MKT-00g1): o corte do grupo "caem mais da metade", o limite de lote da prévia (S-4: acima dele, só quem tem
/// <c>marketplaces.approve</c> liga; a MKT-00g2 move o limite para o parâmetro do disjuntor) e o tamanho máximo de página da prévia. Técnicos, sem número de canal.
/// </summary>
public sealed class PublishedStockOptions
{
    public const string Section = "Marketplaces:PublishedStock";

    /// <summary>"Caem mais da metade": queda maior que este percentual do que o canal mostra hoje.</summary>
    public int DropPercent { get; set; } = 50;

    /// <summary>Limite de lote do primeiro envio (S-4): acima dele, ligar "Enviar estoque" exige <c>marketplaces.approve</c>.</summary>
    public int BatchLimit { get; set; } = 200;

    public int MaxPageSize { get; set; } = 100;
}

/// <summary>
/// Os números de um produto no local da conta, como o bloco "O que o canal enxerga" mostra: físico, reservado e disponível (produto simples) ou, para o kit, os kits
/// inteiros pelo menor componente e o componente que limita. Produto não encontrado ou inativo vem com <c>Active</c> falso (o alvo vai a zero).
/// </summary>
public sealed record StockFigures(
    Guid ProductId, string ProductCode, string ProductName, bool Active, bool IsKit, decimal? OnHand, decimal? Reserved, decimal Available, string? LimitingCode,
    string? LimitingName, decimal? LimitingAvailable);

/// <summary>
/// Lê o disponível dos produtos no local <b>na hora</b>, só pelos contratos públicos (ADR 0006): o produto pelo Catálogo (<c>ISellableProducts</c>, via
/// <see cref="LinkCatalog"/>), a composição do kit por <c>IKits</c>, os saldos por <c>IStockBalances</c> (físico − reservado) e o kit por <c>KitStock.Available</c>.
/// Uma leitura de saldos para todos os itens e componentes. Nunca grava nada.
/// </summary>
public sealed class PublishedStockCalculator(LinkCatalog catalog, IKits kits, IStockBalances balances, IItems items)
{
    public async Task<IReadOnlyDictionary<Guid, StockFigures>> FiguresAsync(IReadOnlyCollection<Guid> productIds, Guid locationId, CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<Guid, StockFigures>();
        if (productIds.Count == 0)
        {
            return result;
        }

        var products = await catalog.FindAsync(productIds, cancellationToken);
        var kitItems = products.Values.Where(p => p.IsKit).Select(p => p.ItemId).Distinct().ToList();
        var compositions = kitItems.Count == 0 ? new Dictionary<Guid, KitComposition>() : await kits.ForItemsAsync(kitItems, cancellationToken);
        var componentIds = compositions.Values.SelectMany(c => c.Components).Where(c => c.Stock).Select(c => c.ItemId).ToHashSet();
        var itemIds = products.Values.Where(p => !p.IsKit).Select(p => p.ItemId).Concat(componentIds).Distinct().ToList();
        var positions = itemIds.Count == 0 ? [] : await balances.GetAsync(itemIds, locationId, cancellationToken);
        var byItem = positions.GroupBy(p => p.ItemId).ToDictionary(g => g.Key, g => (OnHand: g.Sum(p => p.OnHand), Reserved: g.Sum(p => p.Reserved), Available: g.Sum(p => p.Available)));
        var names = componentIds.Count == 0 ? new Dictionary<Guid, ItemSummary>() : (await items.FindAsync(componentIds, cancellationToken)).ToDictionary(i => i.Id);

        foreach (var id in productIds.Distinct())
        {
            if (!products.TryGetValue(id, out var product))
            {
                result[id] = new StockFigures(id, "—", "Produto excluído", false, false, null, null, 0m, null, null, null);
                continue;
            }

            if (product.IsKit && compositions.TryGetValue(product.ItemId, out var composition))
            {
                var kit = KitStock.Available(composition.Components, item => byItem.TryGetValue(item, out var b) ? b.Available : 0m);
                ItemSummary? limiting = kit.LimitingItemId is { } limitingId ? names.GetValueOrDefault(limitingId) : null;
                decimal? limitingAvailable = kit.LimitingItemId is { } li ? (byItem.TryGetValue(li, out var lb) ? lb.Available : 0m) : null;
                result[id] = new StockFigures(id, product.Code, product.Name, product.IsActive, true, null, null, kit.Available,
                    limiting?.Code ?? (kit.LimitingItemId is null ? null : "—"), limiting?.Name ?? (kit.LimitingItemId is null ? null : "Item removido"), limitingAvailable);
                continue;
            }

            var own = byItem.TryGetValue(product.ItemId, out var found) ? found : (OnHand: 0m, Reserved: 0m, Available: 0m);
            result[id] = new StockFigures(id, product.Code, product.Name, product.IsActive, product.IsKit, own.OnHand, own.Reserved, own.Available, null, null, null);
        }

        return result;
    }
}
