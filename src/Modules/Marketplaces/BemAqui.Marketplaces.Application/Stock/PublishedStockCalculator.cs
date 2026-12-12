using BemAqui.Catalog.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Links;

namespace BemAqui.Marketplaces.Application.Stock;

/// <summary>
/// Seção <c>Marketplaces:PublishedStock</c> (MKT-00g1 e MKT-00g2): o corte do grupo "caem mais da metade", o tamanho máximo de página da prévia e os números técnicos
/// do envio. Os limites do disjuntor são <b>da conta</b> (<c>channel_accounts</c>); aqui ficam só os tetos (o limite nunca desliga, CA 19). Sem número de canal.
/// </summary>
public sealed class PublishedStockOptions
{
    public const string Section = "Marketplaces:PublishedStock";

    /// <summary>"Caem mais da metade": queda maior que este percentual do que o canal mostra hoje.</summary>
    public int DropPercent { get; set; } = 50;

    public int MaxPageSize { get; set; } = 100;

    /// <summary>Teto do limite de alta em unidades da conta (CA 19).</summary>
    public int RiseUnitsCeiling { get; set; } = 1000;

    /// <summary>Teto do limite de alta em proporção da conta (CA 19).</summary>
    public decimal RiseFactorCeiling { get; set; } = 10m;

    /// <summary>Teto do limite de lote da conta (CA 19).</summary>
    public int BatchLimitCeiling { get; set; } = 500;

    /// <summary>Teto do limite de queda do preço da conta, em % (MKT-00h CA 19): o limite vai de 1% a este teto e nunca desliga.</summary>
    public int PriceDropLimitCeiling { get; set; } = 90;

    /// <summary>A regra da proporção só vale para altas de pelo menos estas unidades (de 1 para 3 não é "estoque estranho").</summary>
    public int RiseFactorFloorUnits { get; set; } = 10;

    /// <summary>
    /// Janela da rajada (minutos): envios saídos de movimentos, na conta, acima do limite de lote dentro desta janela ficam retidos (causa "Muitos envios em pouco
    /// tempo"). Evita que centenas de movimentos seguidos contornem o limite de lote, um anúncio por vez.
    /// </summary>
    public int BurstWindowMinutes { get; set; } = 10;

    /// <summary>Quantos anúncios a conferência relê no canal por rodada (janela com cursor, S-9). Os que o ERP já sabe que mudaram entram sempre.</summary>
    public int SweepVerifyPerRun { get; set; } = 100;

    /// <summary>A conferência espera a importação dos pedidos terminar no máximo isto (minutos); depois segue só com as correções para baixo (CA 12).</summary>
    public int OrdersWaitMinutes { get; set; } = 10;

    /// <summary>De quanto em quanto tempo a conferência espera a importação dos pedidos (segundos).</summary>
    public int OrdersWaitStepSeconds { get; set; } = 20;

    /// <summary>
    /// Validade da fase da conferência (revisão B5, minutos): uma fase "esperando os pedidos" mais velha que isto (conferência interrompida) não vale; a
    /// conferência recomeça pelos pedidos.
    /// </summary>
    public int SweepPhaseValidMinutes { get; set; } = 30;

    /// <summary>A importação dos pedidos está atrasada quando a última varredura de pedidos terminou há mais que isto (minutos) (CA 12).</summary>
    public int OrdersLateMinutes { get; set; } = 90;

    /// <summary>Alvo do movimento à chamada, em segundos, no percentil 95 (CA 8: <c>Marketplaces:PublishedStock:TargetSeconds</c>).</summary>
    public int TargetSeconds { get; set; } = 60;

    /// <summary>Janela da medida do tempo do envio (minutos), para a Saúde.</summary>
    public int LatencyWindowMinutes { get; set; } = 60;

    /// <summary>Quanto tempo o histórico de envios fica (dias).</summary>
    public int HistoryRetentionDays { get; set; } = 90;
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
