using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Catalog.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// Consumidor do estoque da venda (VND-01 CA 9 e 10, PDV-05). Roda na transação do handler (outbox + inbox, ADR 0006), nunca no caminho do caixa:
/// cada item sai do local da venda pelo <see cref="IStockMovements"/>, com origem <see cref="StockSource"/> e rastreio até a venda, e o custo
/// unitário da baixa (<c>decimal(18,6)</c>) vai para a linha. Idempotente: a inbox, a chave do motor (<c>Sale</c>, id da venda, perna, tipo) e a
/// falta única por venda e item impedem a segunda baixa, e uma venda já baixada não é tocada.
/// <list type="bullet">
/// <item>Canal sem caixa: a regra de saldo nunca negativo continua (ADR 0023); sem saldo, nada sai e a baixa fica com falta.</item>
/// <item>Venda do caixa (com sessão, PDV-05, opção B da PP-02): a mercadoria já saiu da loja, então a venda nunca é recusada; sai o que há em
/// saldo e o restante vira falta aberta no Estoque (<see cref="IStockShortfalls"/>), que o estoquista regulariza em Estoque → Divergências.
/// O motor e o <c>CHECK</c> do saldo não mudam.</item>
/// <item>Kit (CAT-09): a linha do kit é explodida nos componentes de estoque (quantidade × quantidade por kit), somados às linhas do mesmo item, e a
/// composição usada fica na linha. Venda sem kit gera exatamente as pernas de antes.</item>
/// </list>
/// </summary>
public sealed class SaleStockConsumer(
    ISalesDb db, IStockMovements movements, IStockBalances balances, IStockShortfalls shortfalls, IItems items, IItemCosts costs, ISalesReservations reservations,
    IKits kits, TimeProvider clock)
    : IIntegrationEventConsumer<SaleCompleted>, IIntegrationEventConsumer<SaleCancelled>, IIntegrationEventConsumer<StockShortfallApplied>
{
    /// <summary>Origem dos movimentos de venda no estoque (<c>inventory.stock_movements.source_type</c>).</summary>
    public const string StockSource = StockSources.Sale;

    public async Task HandleAsync(SaleCompleted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var sale = await db.Sales.FirstOrDefaultAsync(s => s.Id == integrationEvent.SaleId, cancellationToken);
        if (sale is null || sale.StockStatus != SaleStockStatus.Pending || !ReturnRules.Done.Contains(sale.Status))
        {
            return;
        }

        var lines = await db.SaleLines.Where(l => l.SaleId == sale.Id && l.ItemId != null).OrderBy(l => l.LineNumber).ToListAsync(cancellationToken);
        // CAT-09 (revisão M4): a linha de kit baixa pela composição gravada na conclusão da venda; nova tentativa usa sempre a gravada. Só linha sem
        // composição gravada (venda anterior à gravação na conclusão) busca a de agora, e a grava.
        var bare = lines.Where(l => l.KitComponents is null).Select(l => l.ItemId!.Value).Distinct().ToList();
        var kitOf = bare.Count == 0 ? new Dictionary<Guid, KitComposition>() : await kits.ForItemsAsync(bare, cancellationToken);
        foreach (var line in lines.Where(l => l.KitComponents is null && kitOf.ContainsKey(l.ItemId!.Value)))
        {
            line.KitComponents = kitOf[line.ItemId!.Value].Components.Where(c => c.Stock).Select(c => new SaleLineKitComponent(c.ItemId, c.Quantity)).ToList();
        }

        var demand = Demand(lines);
        if (sale.WithoutStockMovement)
        {
            // MKT-00i2 (A-6): a mercadoria saiu do centro de quem vendeu: nada sai do estoque da empresa e nenhuma falta é estacionada. O custo da linha é o
            // médio do item no momento (para a margem). Revisão B8: custo médio zero (item sem entrada) não vira custo: a linha fica sem custo e a venda aparece
            // "Sem custo", nunca com margem de 100%.
            var averages = await costs.KnownAverageCostsAsync(demand.Select(d => d.ItemId).Distinct().ToList(), cancellationToken);
            SetLineCosts(lines, averages.Where(a => a.Value > 0).ToDictionary(a => a.Key, a => a.Value));
            sale.StockStatus = SaleStockStatus.NotRequired;
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        // Serviço (item do tipo Serviço) não tem estoque: sai da baixa e fica sem custo.
        var info = (await items.FindAsync(demand.Select(d => d.ItemId).Distinct().ToList(), cancellationToken)).ToDictionary(i => i.Id);
        demand = demand.Where(d => info.GetValueOrDefault(d.ItemId)?.Type != ItemType.Service).ToList();
        if (demand.Count == 0)
        {
            sale.StockStatus = SaleStockStatus.NotRequired;
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        // Uma perna por item (somando as linhas do mesmo item), na ordem do primeiro aparecimento: a perna é a chave de idempotência no motor.
        var perItem = demand.GroupBy(d => d.ItemId).Select((g, i) => (ItemId: g.Key, Leg: i + 1, Quantity: SaleRules.Quantity(g.Sum(d => d.Quantity)))).ToList();
        var now = clock.GetUtcNow();
        var postings = perItem.Select(p => new SaleStockPosting
        {
            SaleId = sale.Id, ItemId = p.ItemId, LocationId = sale.StockLocationId ?? Guid.Empty, Quantity = p.Quantity, CreatedAt = now,
        }).ToList();

        if (sale.CashSessionId is not null)
        {
            await PostFromRegisterAsync(sale, lines, perItem, postings, info, now, null, cancellationToken);
            return;
        }

        // MKT-00i2 (revisão A1): o pedido pago fora já foi vendido no canal; como no caixa, a venda nunca fica estacionada inteira. Sai o reservado e o
        // disponível, e o resto vira falta aberta no Estoque; quando a falta é aplicada (StockShortfallApplied), a baixa fecha e a separação libera.
        if (sale.SourceType == SalesOrderRules.SourceType && sale.SourceId is { } externalOrder
            && await db.SalesOrders.AsNoTracking().AnyAsync(o => o.Id == externalOrder && o.PaidExternally, cancellationToken))
        {
            await PostFromRegisterAsync(sale, lines, perItem, postings, info, now, await HeldAsync(sale, externalOrder, cancellationToken), cancellationToken);
            return;
        }

        var blocked = Blocked(sale, perItem.Select(p => info.GetValueOrDefault(p.ItemId)).OfType<ItemSummary>().ToList());
        if (blocked is not null)
        {
            Park(sale, postings, SaleStockPostingStatus.Blocked, blocked);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        var available = (await balances.GetAsync(perItem.Select(p => p.ItemId).ToList(), sale.StockLocationId, cancellationToken)).ToDictionary(a => a.ItemId, a => a.Available);
        // VND-02a CA 22: a venda do pedido de venda consome a própria reserva; o reservado para ela conta como disponível.
        if (sale.SourceType == SalesOrderRules.SourceType && sale.SourceId is { } orderId)
        {
            foreach (var (itemId, quantity) in await HeldAsync(sale, orderId, cancellationToken))
            {
                available[itemId] = available.GetValueOrDefault(itemId) + quantity;
            }
        }

        var missing = perItem.Where(p => available.GetValueOrDefault(p.ItemId) < p.Quantity).ToList();
        if (missing.Count > 0)
        {
            Park(sale, postings, SaleStockPostingStatus.Shortfall, "Saldo insuficiente no local da venda: " + missing.Count + " item(ns).");
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        var requests = perItem.Select(p => Issue(sale, p.ItemId, p.Leg, p.Quantity)).ToList();
        var posted = await movements.PostManyAsync(requests, cancellationToken);
        if (posted.IsFailure)
        {
            // Saldo mudou entre a leitura e a baixa (outra venda, outro documento): a transação do handler é desfeita e o outbox tenta de novo.
            throw new InvalidOperationException("Baixa da venda " + sale.Number + " recusada: " + posted.Error!.Message);
        }

        var unitCosts = new Dictionary<Guid, decimal>();
        for (var i = 0; i < perItem.Count; i++)
        {
            postings[i].StockMovementId = posted.Value[i].MovementId;
            postings[i].UnitCost = posted.Value[i].AverageCostAfter;
            postings[i].Status = SaleStockPostingStatus.Posted;
            unitCosts[perItem[i].ItemId] = posted.Value[i].AverageCostAfter;
        }

        SetLineCosts(lines, unitCosts);
        db.SaleStockPostings.AddRange(postings);
        sale.StockStatus = SaleStockStatus.Posted;
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Venda cancelada: primeiro a falta aberta da venda fecha sem movimento (o que nunca saiu não volta; a baixa já aplicada é estornada pelo
    /// Estoque), depois cada baixa feita volta ao estoque por estorno do próprio movimento (ADR 0023 §4), uma vez só (PDV-05 CA 9).
    /// </summary>
    public async Task HandleAsync(SaleCancelled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var sale = await db.Sales.FirstOrDefaultAsync(s => s.Id == integrationEvent.SaleId, cancellationToken);
        if (sale is null)
        {
            return;
        }

        var postings = await db.SaleStockPostings.Where(p => p.SaleId == sale.Id && p.Status != SaleStockPostingStatus.Reversed).ToListAsync(cancellationToken);
        // Um estorno por item, cada um numerado: os itens da venda são travados todos antes do primeiro (ADR 0023 §3, deadlock de 16/12/2026).
        if (postings.Count > 0)
        {
            await movements.LockItemsAsync(postings.Select(p => p.ItemId).ToList(), cancellationToken);
        }

        var cancelled = await shortfalls.CancelSourceAsync(StockSource, sale.Id, cancellationToken);
        if (cancelled.IsFailure)
        {
            throw new InvalidOperationException("Cancelamento da falta da venda " + sale.Number + " recusado: " + cancelled.Error!.Message);
        }

        foreach (var posting in postings)
        {
            if (posting is { Status: SaleStockPostingStatus.Posted or SaleStockPostingStatus.Shortfall, StockMovementId: { } movementId })
            {
                var reversed = await movements.ReverseAsync(new StockReversal(movementId, StockSource, sale.Id, "Venda " + sale.Number + " cancelada"), cancellationToken);
                if (reversed.IsFailure)
                {
                    throw new InvalidOperationException("Estorno da baixa da venda " + sale.Number + " recusado: " + reversed.Error!.Message);
                }

                posting.ReversalMovementId = reversed.Value.MovementId;
            }

            posting.ShortfallQuantity = 0;
            posting.Status = SaleStockPostingStatus.Reversed;
        }

        if (sale.StockStatus is SaleStockStatus.Posted or SaleStockStatus.Shortfall or SaleStockStatus.Pending)
        {
            sale.StockStatus = SaleStockStatus.Reversed;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// A falta da venda foi aplicada no Estoque (PDV-05 CA 6B): a linha da baixa deixa de ter falta e, sem nenhuma falta na venda, a venda fica
    /// baixada. Se nada tinha saído antes, o custo da linha passa a ser o da baixa aplicada.
    /// </summary>
    public async Task HandleAsync(StockShortfallApplied integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.SourceType != StockSource)
        {
            return;
        }

        var posting = await db.SaleStockPostings.FirstOrDefaultAsync(
            p => p.SaleId == integrationEvent.SourceId && p.ItemId == integrationEvent.ItemId && p.Status == SaleStockPostingStatus.Shortfall, cancellationToken);
        var sale = await db.Sales.FirstOrDefaultAsync(s => s.Id == integrationEvent.SourceId, cancellationToken);
        if (posting is null || sale is null)
        {
            return;
        }

        posting.ShortfallQuantity = Math.Max(0, SaleRules.Quantity(posting.ShortfallQuantity - integrationEvent.Quantity));
        if (posting.StockMovementId is null)
        {
            posting.UnitCost = integrationEvent.UnitCost;
            var lines = await db.SaleLines.Where(l => l.SaleId == sale.Id && (l.ItemId == integrationEvent.ItemId || l.KitComponents != null)).ToListAsync(cancellationToken);
            // CAT-09: o kit refaz o custo com o custo de todas as baixas dos componentes.
            var known = await db.SaleStockPostings.Where(p => p.SaleId == sale.Id && p.UnitCost != null && p.Id != posting.Id).ToDictionaryAsync(p => p.ItemId, p => p.UnitCost!.Value, cancellationToken);
            known[integrationEvent.ItemId] = integrationEvent.UnitCost;
            SetLineCosts(lines, known);
        }

        if (posting.ShortfallQuantity == 0)
        {
            posting.Status = SaleStockPostingStatus.Posted;
            posting.Note = null;
        }

        await db.SaveChangesAsync(cancellationToken);
        if (sale.StockStatus == SaleStockStatus.Shortfall
            && !await db.SaleStockPostings.AnyAsync(p => p.SaleId == sale.Id && (p.Status == SaleStockPostingStatus.Shortfall || p.Status == SaleStockPostingStatus.Blocked), cancellationToken))
        {
            sale.StockStatus = SaleStockStatus.Posted;
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>O que está reservado para o pedido de origem da venda, no local da venda, por item.</summary>
    private async Task<Dictionary<Guid, decimal>> HeldAsync(Sale sale, Guid orderId, CancellationToken cancellationToken) =>
        (await reservations.ForSourceAsync(SalesOrderRules.SourceType, orderId, cancellationToken))
            .Where(r => r.Status == ReservationState.Active && r.LocationId == sale.StockLocationId)
            .GroupBy(r => r.ItemId).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));

    /// <summary>
    /// Baixa da venda do caixa (PDV-05 CA 1, 5 e 6B): por item, sai o que o local tem disponível e o restante vira falta aberta no Estoque; nenhuma
    /// exceção de saldo sobe (a venda continua válida). Item com lote ou série, ou venda sem local, fica bloqueado com a venda em falta.
    /// </summary>
    private async Task PostFromRegisterAsync(
        Sale sale, List<SaleLine> lines, List<(Guid ItemId, int Leg, decimal Quantity)> perItem, List<SaleStockPosting> postings, Dictionary<Guid, ItemSummary> info,
        DateTimeOffset now, IReadOnlyDictionary<Guid, decimal>? held, CancellationToken cancellationToken)
    {
        var tracked = perItem.Where(p => sale.StockLocationId is null || info.GetValueOrDefault(p.ItemId) is { TracksLot: true } or { TracksSerial: true })
            .Select(p => p.ItemId).ToHashSet();
        var moving = perItem.Where(p => !tracked.Contains(p.ItemId)).ToList();
        // Deadlock de 16/12/2026: a falta grava em stock_shortfalls, e a FK para o item espera quem tem a linha do item travada (o recebimento, por
        // exemplo) com a numeração MOV da baixa já presa. Todos os itens da baixa (os que saem e os que ficam em falta) são travados antes do primeiro
        // movimento, em ordem de id (ADR 0023 §3); de quebra, o disponível abaixo é lido já com a trava e não muda até o commit.
        if (moving.Count > 0)
        {
            await movements.LockItemsAsync(moving.Select(p => p.ItemId).ToList(), cancellationToken);
        }

        var available = moving.Count == 0
            ? []
            : (await balances.GetAsync(moving.Select(p => p.ItemId).ToList(), sale.StockLocationId, cancellationToken)).ToDictionary(a => a.ItemId, a => a.Available);
        // Pedido pago fora (MKT-00i2): a reserva do próprio pedido conta como disponível e é consumida pela baixa.
        foreach (var (itemId, quantity) in held ?? new Dictionary<Guid, decimal>())
        {
            available[itemId] = available.GetValueOrDefault(itemId) + quantity;
        }

        var split = moving.Select(p =>
            {
                var issued = SaleRules.Quantity(Math.Clamp(available.GetValueOrDefault(p.ItemId), 0, p.Quantity));
                return (p.ItemId, p.Leg, Issued: issued, Missing: SaleRules.Quantity(p.Quantity - issued));
            })
            .ToList();

        var issuing = split.Where(s => s.Issued > 0).ToList();
        var posted = await movements.PostManyAsync(issuing.Select(s => Issue(sale, s.ItemId, s.Leg, s.Issued)).ToList(), cancellationToken);
        if (posted.IsFailure)
        {
            // O saldo mudou entre a leitura e a baixa: a transação do handler é desfeita e o outbox tenta de novo, com o saldo novo.
            throw new InvalidOperationException("Baixa da venda " + sale.Number + " recusada: " + posted.Error!.Message);
        }

        var results = issuing.Select((s, i) => (s.ItemId, Result: posted.Value[i])).ToDictionary(r => r.ItemId, r => r.Result);
        foreach (var missing in split.Where(s => s.Missing > 0))
        {
            var opened = await shortfalls.OpenAsync(
                new StockShortfallInput(missing.ItemId, sale.StockLocationId!.Value, missing.Missing, StockSource, sale.Id, sale.Number, sale.CompletedAt ?? now), cancellationToken);
            if (opened.IsFailure)
            {
                throw new InvalidOperationException("Falta da venda " + sale.Number + " recusada: " + opened.Error!.Message);
            }
        }

        // Custo da linha (CA 8): o da baixa; sem baixa (nada em saldo), o custo médio vigente do item, que é o que a saída usaria. Item sem entrada com custo (MKT-00n
        // A2): a linha fica sem custo ("Sem custo", nunca margem de 100%) até a divergência ser aplicada, que grava o custo real (StockShortfallApplied).
        var averages = await costs.KnownAverageCostsAsync(split.Where(s => s.Issued == 0).Select(s => s.ItemId).ToList(), cancellationToken);
        var unitCosts = new Dictionary<Guid, decimal>();
        foreach (var posting in postings)
        {
            if (tracked.Contains(posting.ItemId))
            {
                posting.Status = SaleStockPostingStatus.Blocked;
                posting.ShortfallQuantity = posting.Quantity;
                posting.Note = sale.StockLocationId is null ? "Venda sem local de estoque." : "Item com controle de lote ou série: baixe pelo estoque.";
                continue;
            }

            var part = split.Single(s => s.ItemId == posting.ItemId);
            posting.ShortfallQuantity = part.Missing;
            posting.Status = part.Missing > 0 ? SaleStockPostingStatus.Shortfall : SaleStockPostingStatus.Posted;
            posting.Note = part.Missing > 0 ? "Falta de saldo no local: aplique a baixa em Estoque, Divergências." : null;
            if (results.TryGetValue(posting.ItemId, out var result))
            {
                posting.StockMovementId = result.MovementId;
                posting.UnitCost = result.AverageCostAfter;
            }
            else if (averages.TryGetValue(posting.ItemId, out var average))
            {
                posting.UnitCost = average;
            }

            if (posting.UnitCost is { } cost)
            {
                unitCosts[posting.ItemId] = cost;
            }
        }

        SetLineCosts(lines, unitCosts);
        db.SaleStockPostings.AddRange(postings);
        sale.StockStatus = postings.Any(p => p.Status != SaleStockPostingStatus.Posted) ? SaleStockStatus.Shortfall : SaleStockStatus.Posted;
        await db.SaveChangesAsync(cancellationToken);
    }

    private static StockPosting Issue(Sale sale, Guid itemId, int leg, decimal quantity) =>
        new(StockMovementType.Issue, itemId, sale.StockLocationId!.Value, null, -quantity, null, StockSource, sale.Id, leg, At: sale.CompletedAt, Reason: "Venda " + sale.Number,
            SourceNumber: sale.Number, ReservationSourceType: sale.SourceType == SalesOrderRules.SourceType ? SalesOrderRules.SourceType : null,
            ReservationSourceId: sale.SourceType == SalesOrderRules.SourceType ? sale.SourceId : null);

    /// <summary>
    /// O que sai do estoque, linha a linha, na ordem das linhas: a linha comum com o próprio item; a de kit com cada componente gravado (quantidade da
    /// linha × quantidade por kit).
    /// </summary>
    public static List<(Guid ItemId, decimal Quantity)> Demand(IEnumerable<SaleLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.Where(l => l.ItemId is not null).SelectMany(l => l.KitComponents is { } parts
                ? KitStock.Explode(l.Quantity, parts.Select(p => new KitComponentInfo(p.ItemId, p.Quantity, true)))
                : [(l.ItemId!.Value, l.Quantity)])
            .ToList();
    }

    /// <summary>Custo unitário da linha: o da baixa do item; no kit, Σ custo da baixa de cada componente × quantidade por kit (só com todos conhecidos).</summary>
    public static void SetLineCosts(IEnumerable<SaleLine> lines, IReadOnlyDictionary<Guid, decimal> unitCosts)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(unitCosts);
        foreach (var line in lines)
        {
            if (line.KitComponents is { } parts)
            {
                if (parts.Count > 0 && parts.All(p => unitCosts.ContainsKey(p.ItemId)))
                {
                    line.UnitCost = Math.Round(parts.Sum(p => p.Quantity * unitCosts[p.ItemId]), 6, MidpointRounding.AwayFromZero);
                }
            }
            else if (line.ItemId is { } itemId && unitCosts.TryGetValue(itemId, out var cost))
            {
                line.UnitCost = cost;
            }
        }
    }

    /// <summary>Item com lote ou série não sai pelo canal sem dizer qual lote ou série; sem local, nada sai.</summary>
    private static string? Blocked(Sale sale, IReadOnlyCollection<ItemSummary> stockItems)
    {
        if (sale.StockLocationId is null)
        {
            return "Venda sem local de estoque.";
        }

        var tracked = stockItems.Where(i => i.TracksLot || i.TracksSerial).ToList();
        return tracked.Count == 0 ? null : "Item com controle de lote ou série: " + string.Join(", ", tracked.Select(i => i.Code)) + ".";
    }

    private void Park(Sale sale, List<SaleStockPosting> postings, SaleStockPostingStatus status, string note)
    {
        foreach (var posting in postings)
        {
            posting.Status = status;
            posting.Note = note.Length <= 200 ? note : note[..200];
        }

        db.SaleStockPostings.AddRange(postings);
        sale.StockStatus = SaleStockStatus.Shortfall;
    }
}
