using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Inventory.Application;

/// <summary>OS dona da reserva: o projeto vai no aviso de falta.</summary>
public sealed record ReservationOrder(Guid ProductionOrderId, Guid ProjectId);

/// <summary>Linha da BOM vigente que pede o item: id da linha, revisão e quando a BOM foi liberada.</summary>
public sealed record ReservationLineSource(Guid? BomLineId, int Revision, DateTimeOffset? ReleasedAt);

/// <summary>
/// Por quem a reserva mudou (CA 18): a origem legível, a marca da recomposição (D3) e se a OS está fechada (cancelada ou
/// concluída: a reserva fica <c>Released</c>).
/// </summary>
public sealed record ReservationContext(string Origin, bool IsBackfill = false, bool OrderClosed = false);

/// <summary>Parte da baixa da requisição num local (EST-03): quanto sai do reservado da OS e o total baixado (reservado + excedente).</summary>
public sealed record ReservationIssue(Guid LocationId, decimal FromReserved, decimal Total);

/// <summary>Reserva reduzida pelo inventário abaixo do reservado (EST-05): a OS, o projeto e quanto saiu do reservado (virou falta).</summary>
public sealed record ReservationReduction(Guid ProductionOrderId, Guid ProjectId, decimal Quantity);

/// <summary>
/// Quem escreve a reserva e o reservado da posição (EST-02, ADR 0023 §2, §3 e §6). O chamador já travou a linha do item
/// (<see cref="LockItemAsync"/>, a mesma trava do motor, em ordem crescente de <c>item_id</c>); aqui a posição do item é travada
/// (<c>SELECT … FOR UPDATE</c>), o plano puro (<see cref="ReservationPlanner"/>) leva a reserva até o alvo e o
/// <c>quantity_reserved</c> da posição muda na mesma transação. As reservas de um item só são lidas e mudadas com a trava do item:
/// duas reconciliações que disputam o mesmo saldo ficam em fila e a soma reservada nunca passa do físico (CA 7). Grava o histórico
/// (CA 18) e publica <see cref="StockShortageChanged"/> quando a falta da OS no item muda (só aviso, no outbox: sai depois do commit).
/// Não salva: quem chama é dono da transação e do <c>SaveChanges</c>.
/// </summary>
public sealed class ReservationAllocator(IInventoryDb db, IEventPublisher events, TimeProvider clock, StockAvailabilityNotifier availability)
{
    /// <summary>Trava a linha do item, inclusive excluído (a reserva de item excluído ainda é liberada).</summary>
    public async Task LockItemAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM inventory.items WHERE id = {itemId} FOR UPDATE").ToListAsync(cancellationToken);

    /// <summary>Leva as reservas da OS no item até o alvo (CA 1, 3 a 6, 8 e 9). O que for liberado completa as faltas de outras OS.</summary>
    public async Task ReconcileAsync(
        ReservationOrder order, Guid itemId, decimal target, ReservationLineSource? line, ReservationContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(context);
        var positions = await LockPositionsAsync(itemId, cancellationToken);
        var rows = await RowsAsync(itemId, order.ProductionOrderId, cancellationToken);
        var (priority, usable) = await PriorityAsync(positions, rows, cancellationToken);
        var shortageLocation = await DefaultLocationAsync(cancellationToken) ?? priority.FirstOrDefault();
        if (shortageLocation == Guid.Empty)
        {
            return;
        }

        var available = positions.Where(p => usable.Contains(p.LocationId)).ToDictionary(p => p.LocationId, p => p.QuantityOnHand - p.QuantityReserved);
        var plan = ReservationPlanner.Plan(target, Slots(rows), priority, available, shortageLocation);
        var freed = Apply(order, itemId, rows, plan, positions, line, context, completing: false);
        foreach (var location in freed)
        {
            await CompleteLockedAsync(itemId, location, null, order.ProductionOrderId, context with { OrderClosed = false, IsBackfill = false }, positions, cancellationToken);
        }
    }

    /// <summary>
    /// Material novo no local (CA 11, pontos 28 e 29): completa as faltas do item, primeiro a OS que originou a compra e depois a
    /// BOM liberada há mais tempo, até acabar o disponível do local.
    /// </summary>
    public async Task CompleteAsync(Guid itemId, Guid locationId, Guid? originOrderId, string origin, CancellationToken cancellationToken = default)
    {
        var positions = await LockPositionsAsync(itemId, cancellationToken);
        await CompleteLockedAsync(itemId, locationId, originOrderId, null, new ReservationContext(origin), positions, cancellationToken);
    }

    /// <summary>
    /// Baixa pela requisição (EST-03 CA 2 e 3, ADR 0023 §1): o chamador já travou o item; aqui a posição é travada, cada parte tira do
    /// reservado da reserva da OS no local (<c>FromReserved</c>, nunca acima do reservado) e soma tudo ao baixado; o material extra ou
    /// de outro local ganha uma linha só com o baixado (a reconciliação mostra o "Baixado acima da BOM"). Devolve as posições
    /// travadas, já com o reservado novo, para o chamador conferir o disponível do excedente antes do motor.
    /// </summary>
    public async Task<IReadOnlyList<StockPosition>> IssueAsync(
        ReservationOrder order, Guid itemId, IReadOnlyList<ReservationIssue> parts, string origin, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(parts);
        var positions = await LockPositionsAsync(itemId, cancellationToken);
        var rows = await RowsAsync(itemId, order.ProductionOrderId, cancellationToken);
        var before = rows.Sum(r => r.Shortage);
        var now = clock.GetUtcNow();
        foreach (var part in parts.GroupBy(p => p.LocationId))
        {
            var row = rows.FirstOrDefault(r => r.LocationId == part.Key) ?? AddRow(order, itemId, part.Key, origin, now, rows);
            var take = Math.Min(row.Quantity, part.Sum(p => p.FromReserved));
            if (take > 0)
            {
                ApplyReserved(positions.First(p => p.LocationId == part.Key), -take);
            }

            row.Quantity -= take;
            row.QuantityIssued += part.Sum(p => p.Total);
            Record(order, itemId, row, ReservationChangeKind.Issued, -take, origin, now);
        }

        PublishShortage(order, itemId, rows, before);
        return positions;
    }

    /// <summary>
    /// Devolução ou estorno da baixa (EST-03 CA 12 e 14): o baixado da OS no item desce (primeiro no local da devolução, depois nos
    /// demais), e a reserva volta a ter necessidade; o motor completa a falta com o material que voltou e a reconciliação leva ao alvo
    /// da BOM vigente (senão o saldo fica livre).
    /// </summary>
    public async Task UnissueAsync(ReservationOrder order, Guid itemId, Guid locationId, decimal quantity, string origin, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        await LockPositionsAsync(itemId, cancellationToken);
        var rows = await RowsAsync(itemId, order.ProductionOrderId, cancellationToken);
        var before = rows.Sum(r => r.Shortage);
        var now = clock.GetUtcNow();
        var left = quantity;
        foreach (var row in rows.Where(r => r.QuantityIssued > 0).OrderBy(r => r.LocationId == locationId ? 0 : 1).ThenByDescending(r => r.QuantityIssued).ToList())
        {
            if (left <= 0)
            {
                break;
            }

            var back = Math.Min(row.QuantityIssued, left);
            row.QuantityIssued -= back;
            left -= back;
            Record(order, itemId, row, ReservationChangeKind.Returned, 0m, origin, now);
        }

        PublishShortage(order, itemId, rows, before);
    }

    /// <summary>
    /// Inventário abaixo do reservado (EST-05, decisão do PO de 23/10/2026): o chamador já travou o item; aqui a posição é travada e o
    /// reservado do item no local desce em <paramref name="excess"/>, primeiro nas OS com a BOM liberada mais recentemente
    /// (<see cref="ReservationPlanner.ReductionOrder"/>). A necessidade fica: a diferença vira falta da OS (histórico <c>Released</c> com a
    /// origem e o aviso <see cref="StockShortageChanged"/>). Devolve o que saiu de cada OS, para o aviso a quem aprova.
    /// </summary>
    public async Task<IReadOnlyList<ReservationReduction>> ReduceForCountAsync(Guid itemId, Guid locationId, decimal excess, string origin, CancellationToken cancellationToken = default)
    {
        var positions = await LockPositionsAsync(itemId, cancellationToken);
        var position = positions.FirstOrDefault(p => p.LocationId == locationId);
        var left = Math.Min(ReservationPlanner.Round(excess), position?.QuantityReserved ?? 0m);
        if (position is null || left <= 0)
        {
            return [];
        }

        var candidates = await db.Reservations.AsNoTracking().Where(r => r.ItemId == itemId && r.LocationId == locationId && r.Quantity > 0)
            .Select(r => new { ProductionOrderId = r.ProductionOrderId!.Value, r.BomReleasedAt }).ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var reductions = new List<ReservationReduction>();
        foreach (var orderId in ReservationPlanner.ReductionOrder(candidates.Select(c => (c.ProductionOrderId, c.BomReleasedAt))))
        {
            if (left <= 0)
            {
                break;
            }

            var rows = await RowsAsync(itemId, orderId, cancellationToken);
            var row = rows.FirstOrDefault(r => r.LocationId == locationId && r.Quantity > 0);
            if (row is null)
            {
                continue;
            }

            var before = rows.Sum(r => r.Shortage);
            var take = Math.Min(row.Quantity, left);
            row.Quantity -= take;
            ApplyReserved(position, -take);
            left -= take;
            var order = new ReservationOrder(orderId, row.ProjectId);
            Record(order, itemId, row, ReservationChangeKind.Released, -take, origin, now);
            PublishShortage(order, itemId, rows, before);
            reductions.Add(new ReservationReduction(orderId, row.ProjectId, take));
        }

        return reductions;
    }

    /// <summary>
    /// Estorno da entrada do conjunto (CFG-05b, ADR 0061 §6): o chamador já travou o item; aqui a posição é travada e, se o disponível livre do
    /// local não cobre <paramref name="quantity"/>, a reserva da OS de origem no local desce na diferença (histórico <c>Released</c>, a falta volta).
    /// Devolve o que ainda falta liberar (0: a entrada pode sair).
    /// </summary>
    public async Task<decimal> ReleaseForReversalAsync(Guid orderId, Guid itemId, Guid locationId, decimal quantity, string origin, CancellationToken cancellationToken = default)
    {
        var positions = await LockPositionsAsync(itemId, cancellationToken);
        var position = positions.FirstOrDefault(p => p.LocationId == locationId);
        if (position is null)
        {
            return ReservationPlanner.Round(Math.Max(quantity, 0m));
        }

        var needed = ReservationPlanner.Round(quantity - Math.Max(position.QuantityOnHand - position.QuantityReserved, 0m));
        if (needed <= 0)
        {
            return 0m;
        }

        var rows = await RowsAsync(itemId, orderId, cancellationToken);
        var row = rows.FirstOrDefault(r => r.LocationId == locationId && r.Quantity > 0);
        if (row is null)
        {
            return needed;
        }

        var before = rows.Sum(r => r.Shortage);
        var take = Math.Min(row.Quantity, needed);
        row.Quantity -= take;
        ApplyReserved(position, -take);
        var order = new ReservationOrder(orderId, row.ProjectId);
        Record(order, itemId, row, ReservationChangeKind.Released, -take, origin, clock.GetUtcNow());
        PublishShortage(order, itemId, rows, before);
        return needed - take;
    }

    private Reservation AddRow(ReservationOrder order, Guid itemId, Guid locationId, string origin, DateTimeOffset now, List<Reservation> rows)
    {
        var row = new Reservation
        {
            ItemId = itemId, LocationId = locationId, ProductionOrderId = order.ProductionOrderId, ProjectId = order.ProjectId, Status = ReservationState.Consumed,
            CreatedAt = now, UpdatedAt = now, Origin = origin,
        };
        db.Reservations.Add(row);
        rows.Add(row);
        return row;
    }

    private void Record(ReservationOrder order, Guid itemId, Reservation row, ReservationChangeKind kind, decimal delta, string origin, DateTimeOffset now)
    {
        row.Status = Status(new ReservationSlot(row.LocationId, row.RequestedQuantity, row.Quantity, row.QuantityIssued), orderClosed: false);
        row.Origin = origin;
        row.IsBackfill = false;
        row.UpdatedAt = now;
        db.ReservationChanges.Add(new ReservationChange
        {
            ReservationId = row.Id, ProductionOrderId = order.ProductionOrderId, ItemId = itemId, LocationId = row.LocationId, Kind = kind, QuantityDelta = delta,
            QuantityAfter = row.Quantity, RequestedAfter = row.RequestedQuantity, ShortageAfter = row.Shortage, Origin = origin, At = now,
        });
    }

    private void PublishShortage(ReservationOrder order, Guid itemId, List<Reservation> rows, decimal before)
    {
        var after = rows.Sum(r => r.Shortage);
        if (after != before)
        {
            events.Publish(new StockShortageChanged(itemId, order.ProductionOrderId, order.ProjectId, rows.Select(r => r.BomLineId).FirstOrDefault(id => id is not null), after));
        }
    }

    private async Task CompleteLockedAsync(
        Guid itemId, Guid locationId, Guid? originOrderId, Guid? excludeOrderId, ReservationContext context, List<StockPosition> positions, CancellationToken ct)
    {
        var position = positions.FirstOrDefault(p => p.LocationId == locationId);
        if (position is null || position.QuantityOnHand - position.QuantityReserved <= 0)
        {
            return;
        }

        var waiting = await db.Reservations.AsNoTracking()
            .Where(r => r.ItemId == itemId && r.Status == ReservationState.Active && r.RequestedQuantity > r.Quantity + r.QuantityIssued)
            .Select(r => new { ProductionOrderId = r.ProductionOrderId!.Value, r.ProjectId, r.BomReleasedAt }).ToListAsync(ct);
        var projects = waiting.GroupBy(r => r.ProductionOrderId).ToDictionary(g => g.Key, g => g.First().ProjectId);
        var order = ReservationPlanner.CompletionOrder(waiting.Where(r => r.ProductionOrderId != excludeOrderId).Select(r => (r.ProductionOrderId, r.BomReleasedAt)), originOrderId);
        var defaultLocation = await DefaultLocationAsync(ct);
        foreach (var orderId in order)
        {
            var available = position.QuantityOnHand - position.QuantityReserved;
            if (available <= 0)
            {
                return;
            }

            var rows = await RowsAsync(itemId, orderId, ct);
            var target = rows.Sum(r => r.RequestedQuantity);
            var shortageAt = rows.FirstOrDefault(r => r.Shortage > 0)?.LocationId ?? defaultLocation ?? locationId;
            var plan = ReservationPlanner.Plan(target, Slots(rows), [locationId], new Dictionary<Guid, decimal> { [locationId] = available }, shortageAt);
            Apply(new ReservationOrder(orderId, projects[orderId]), itemId, rows, plan, positions, null, context, completing: true);
        }
    }

    /// <summary>Aplica o plano: reservas, posição, histórico e aviso; devolve os locais em que sobrou disponível (liberação).</summary>
    private List<Guid> Apply(
        ReservationOrder order, Guid itemId, List<Reservation> rows, ReservationPlan plan, List<StockPosition> positions, ReservationLineSource? line,
        ReservationContext context, bool completing)
    {
        var before = rows.Sum(r => r.Shortage);
        var now = clock.GetUtcNow();
        var freed = new List<Guid>();
        foreach (var slot in plan.Slots)
        {
            var row = rows.FirstOrDefault(r => r.LocationId == slot.LocationId);
            if (row is null)
            {
                if (slot.Requested == 0 && slot.Quantity == 0)
                {
                    continue;
                }

                row = new Reservation
                {
                    ItemId = itemId, LocationId = slot.LocationId, ProductionOrderId = order.ProductionOrderId, ProjectId = order.ProjectId, Status = ReservationState.Released,
                    CreatedAt = now, UpdatedAt = now, IsBackfill = context.IsBackfill, Origin = context.Origin,
                };
                db.Reservations.Add(row);
                rows.Add(row);
            }

            var delta = slot.Quantity - row.Quantity;
            var status = Status(slot, context.OrderClosed);
            if (line is not null)
            {
                row.BomLineId = line.BomLineId ?? row.BomLineId;
                row.BomRevision = line.Revision;
                row.BomReleasedAt = line.ReleasedAt;
            }

            if (delta == 0 && slot.Requested == row.RequestedQuantity && status == row.Status)
            {
                continue;
            }

            if (delta != 0)
            {
                ApplyReserved(positions.First(p => p.LocationId == slot.LocationId), delta);
                if (delta < 0)
                {
                    freed.Add(slot.LocationId);
                }
            }

            row.ProjectId = order.ProjectId;
            row.RequestedQuantity = slot.Requested;
            row.Quantity = slot.Quantity;
            row.Status = status;
            row.Origin = context.Origin;
            row.IsBackfill = context.IsBackfill;
            row.UpdatedAt = now;
            db.ReservationChanges.Add(new ReservationChange
            {
                ReservationId = row.Id, ProductionOrderId = order.ProductionOrderId, ItemId = itemId, LocationId = row.LocationId,
                Kind = delta > 0 ? (completing ? ReservationChangeKind.Completed : ReservationChangeKind.Reserved) : delta < 0 ? ReservationChangeKind.Released : ReservationChangeKind.Requested,
                QuantityDelta = delta, QuantityAfter = row.Quantity, RequestedAfter = row.RequestedQuantity, ShortageAfter = row.Shortage, Origin = context.Origin,
                IsBackfill = context.IsBackfill, At = now,
            });
        }

        var after = rows.Sum(r => r.Shortage);
        if (after != before)
        {
            var lineId = line?.BomLineId ?? rows.Select(r => r.BomLineId).FirstOrDefault(id => id is not null);
            events.Publish(new StockShortageChanged(itemId, order.ProductionOrderId, order.ProjectId, lineId, after));
        }

        return freed;
    }

    /// <summary>
    /// Situação depois do plano: com reservado ou falta, <c>Active</c>; senão <c>Released</c> (OS fechada ou alvo zerado), ou
    /// <c>Consumed</c> quando tudo o que pedia já foi baixado (EST-03).
    /// </summary>
    private static ReservationState Status(ReservationSlot slot, bool orderClosed)
    {
        if (slot.Quantity > 0 || slot.Requested > slot.Quantity + slot.Issued)
        {
            return ReservationState.Active;
        }

        return !orderClosed && slot.Issued > 0 ? ReservationState.Consumed : ReservationState.Released;
    }

    private static List<ReservationSlot> Slots(IEnumerable<Reservation> rows) =>
        rows.Select(r => new ReservationSlot(r.LocationId, r.RequestedQuantity, r.Quantity, r.QuantityIssued)).ToList();

    /// <summary>
    /// Reserva de documento (VND-02a CA 9 a 11): leva as reservas do documento no local até o alvo de cada item, tudo ou nada. Trava os itens em
    /// ordem crescente de <c>item_id</c> (a mesma ordem do motor) e as posições; primeiro confere todos os itens (com falta em algum, nada muda e
    /// a falta volta), depois aplica. O reservado da posição muda junto. Não salva: quem chama é dono da transação.
    /// </summary>
    public async Task<SourceReservationOutcome> ReserveForSourceAsync(SourceReservationRequest request, CancellationToken cancellationToken = default) =>
        new((await ReserveSourceCoreAsync(request, partial: false, cancellationToken)).Shortages);

    /// <summary>
    /// Reserva do disponível (MKT-00i2 CA 3): como <see cref="ReserveForSourceAsync"/>, com as mesmas travas na mesma ordem, mas cada item sobe só até o
    /// disponível do local e a falta volta por item (alvo e reservado). Não salva.
    /// </summary>
    public async Task<IReadOnlyList<SourceReservationGap>> ReserveAvailableForSourceAsync(SourceReservationRequest request, CancellationToken cancellationToken = default) =>
        (await ReserveSourceCoreAsync(request, partial: true, cancellationToken)).Gaps;

    private async Task<(List<SourceReservationShortage> Shortages, List<SourceReservationGap> Gaps)> ReserveSourceCoreAsync(
        SourceReservationRequest request, bool partial, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var targets = request.Lines.GroupBy(l => l.ItemId).ToDictionary(g => g.Key, g => ReservationPlanner.Round(g.Sum(l => l.Quantity)));
        var rows = await SourceRowsAsync(request.SourceType, request.SourceId, cancellationToken);
        var itemIds = targets.Keys.Union(rows.Where(r => r.Status == ReservationState.Active).Select(r => r.ItemId)).Distinct().Order().ToList();
        var plan = new List<(Guid ItemId, StockPosition? Position, Reservation? Row, decimal Delta)>();
        var shortages = new List<SourceReservationShortage>();
        var gaps = new List<SourceReservationGap>();
        foreach (var itemId in itemIds)
        {
            await LockItemAsync(itemId, cancellationToken);
            var positions = await LockPositionsAsync(itemId, cancellationToken);
            var position = positions.FirstOrDefault(p => p.LocationId == request.LocationId);
            var row = rows.FirstOrDefault(r => r.ItemId == itemId && r.LocationId == request.LocationId);
            var current = row is { Status: ReservationState.Active } ? row.Quantity : 0m;
            var target = targets.GetValueOrDefault(itemId);
            var delta = target - current;
            var available = position is null ? 0m : position.QuantityOnHand - position.QuantityReserved;
            if (delta > 0 && available < delta)
            {
                if (partial)
                {
                    // MKT-00i2: sobe só o que houver; a falta volta por item (alvo e reservado), nada é recusado.
                    delta = ReservationPlanner.Round(Math.Max(0m, available));
                    gaps.Add(new SourceReservationGap(itemId, target, ReservationPlanner.Round(current + delta)));
                }
                else
                {
                    shortages.Add(new SourceReservationShortage(itemId, delta, Math.Max(0m, available)));
                }
            }

            plan.Add((itemId, position, row, delta));
        }

        if (shortages.Count > 0)
        {
            return (shortages, gaps);
        }

        // Reserva em outro local (o pedido mudou de local): sai inteira.
        var elsewhere = rows.Where(r => r.Status == ReservationState.Active && r.LocationId != request.LocationId).ToList();
        var now = clock.GetUtcNow();
        foreach (var (itemId, position, found, delta) in plan)
        {
            var row = found;
            if (delta == 0)
            {
                if (row is { Status: ReservationState.Active })
                {
                    row.ExpiresAt = request.ExpiresAt;
                }

                continue;
            }

            if (row is null)
            {
                row = new Reservation
                {
                    ItemId = itemId, LocationId = request.LocationId, SourceType = request.SourceType, SourceId = request.SourceId, CreatedAt = now, Origin = CutOrigin(request.Origin),
                };
                db.Reservations.Add(row);
            }

            ApplyReserved(position!, delta);
            row.Quantity = ReservationPlanner.Round(row.Quantity + delta);
            row.RequestedQuantity = targets.GetValueOrDefault(itemId);
            row.Status = row.Quantity > 0 ? ReservationState.Active : ReservationState.Released;
            row.ExpiresAt = row.Status == ReservationState.Active ? request.ExpiresAt : null;
            row.Origin = CutOrigin(request.Origin);
            row.UpdatedAt = now;
        }

        foreach (var row in elsewhere)
        {
            await ReleaseSourceRowAsync(row, request.Origin, now, cancellationToken);
        }

        return (shortages, gaps);
    }

    /// <summary>Libera tudo o que o documento tem reservado (itens em ordem crescente). Idempotente. Não salva.</summary>
    public async Task ReleaseForSourceAsync(string sourceType, Guid sourceId, string origin, CancellationToken cancellationToken = default)
    {
        var rows = await SourceRowsAsync(sourceType, sourceId, cancellationToken);
        var now = clock.GetUtcNow();
        foreach (var row in rows.Where(r => r.Status == ReservationState.Active).OrderBy(r => r.ItemId))
        {
            await LockItemAsync(row.ItemId, cancellationToken);
            await ReleaseSourceRowAsync(row, origin, now, cancellationToken);
        }
    }

    /// <summary>Troca a validade das reservas ativas do documento (nula = sem prazo). Não salva.</summary>
    public async Task SetSourceExpiryAsync(string sourceType, Guid sourceId, DateTimeOffset? expiresAt, CancellationToken cancellationToken = default)
    {
        foreach (var row in (await SourceRowsAsync(sourceType, sourceId, cancellationToken)).Where(r => r.Status == ReservationState.Active))
        {
            row.ExpiresAt = expiresAt;
            row.UpdatedAt = clock.GetUtcNow();
        }
    }

    /// <summary>
    /// A saída da venda consome a reserva do documento (VND-02a CA 22): o motor já travou o item e a posição; o reservado do documento desce até a
    /// quantidade da saída (nunca abaixo de zero) e vira baixado, e o reservado da posição desce junto, antes da conferência do disponível.
    /// </summary>
    public async Task ConsumeForSourceAsync(StockPosition position, string sourceType, Guid sourceId, decimal quantity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(position);
        var row = (await SourceRowsAsync(sourceType, sourceId, cancellationToken))
            .FirstOrDefault(r => r.ItemId == position.ItemId && r.LocationId == position.LocationId && r.Status == ReservationState.Active);
        if (row is null || quantity <= 0)
        {
            return;
        }

        var take = Math.Min(row.Quantity, ReservationPlanner.Round(quantity));
        ApplyReserved(position, -take);
        row.Quantity = ReservationPlanner.Round(row.Quantity - take);
        row.QuantityIssued = ReservationPlanner.Round(row.QuantityIssued + take);
        row.Status = row.Quantity > 0 ? ReservationState.Active : ReservationState.Consumed;
        row.ExpiresAt = row.Status == ReservationState.Active ? row.ExpiresAt : null;
        row.UpdatedAt = clock.GetUtcNow();
    }

    private async Task ReleaseSourceRowAsync(Reservation row, string origin, DateTimeOffset now, CancellationToken ct)
    {
        var positions = await LockPositionsAsync(row.ItemId, ct);
        if (positions.FirstOrDefault(p => p.LocationId == row.LocationId) is { } position && row.Quantity > 0)
        {
            ApplyReserved(position, -row.Quantity);
        }

        row.Quantity = 0;
        row.Status = ReservationState.Released;
        row.ExpiresAt = null;
        row.Origin = CutOrigin(origin);
        row.UpdatedAt = now;
    }

    /// <summary>As reservas do documento (fora do filtro da OS); as já rastreadas sem mudança são relidas.</summary>
    private async Task<List<Reservation>> SourceRowsAsync(string sourceType, Guid sourceId, CancellationToken ct)
    {
        var tracked = db.Reservations.Local.Where(r => r.SourceType == sourceType && r.SourceId == sourceId).ToHashSet();
        var rows = await db.Reservations.IgnoreQueryFilters().Where(r => r.SourceType == sourceType && r.SourceId == sourceId).ToListAsync(ct);
        foreach (var row in rows.Where(r => tracked.Contains(r) && db.Entry(r).State == EntityState.Unchanged))
        {
            await db.Entry(row).ReloadAsync(ct);
        }

        return rows.Union(tracked.Where(r => db.Entry(r).State == EntityState.Added)).ToList();
    }

    private static string CutOrigin(string origin) => origin.Length <= 120 ? origin : origin[..120];

    /// <summary>O único ponto que muda o reservado da posição (MKT-00f CA 14): registra a posição tocada (o disponível de antes) e só então muda.</summary>
    private void ApplyReserved(StockPosition position, decimal delta)
    {
        availability.Touch(position);
        position.ApplyReserved(delta);
    }

    /// <summary>A posição do item em todos os locais, travada; a linha já rastreada sem mudança é relida (ADR 0019 §2).</summary>
    private async Task<List<StockPosition>> LockPositionsAsync(Guid itemId, CancellationToken ct)
    {
        var tracked = db.StockPositions.Local.Where(p => p.ItemId == itemId).ToHashSet();
        var positions = await db.StockPositions.FromSql($"SELECT * FROM inventory.stock_positions WHERE item_id = {itemId} ORDER BY location_id FOR UPDATE").ToListAsync(ct);
        foreach (var position in positions.Where(p => tracked.Contains(p) && db.Entry(p).State == EntityState.Unchanged))
        {
            await db.Entry(position).ReloadAsync(ct);
        }

        return positions;
    }

    private async Task<List<Reservation>> RowsAsync(Guid itemId, Guid orderId, CancellationToken ct)
    {
        var tracked = db.Reservations.Local.Where(r => r.ItemId == itemId && r.ProductionOrderId == orderId).ToHashSet();
        var rows = await db.Reservations.Where(r => r.ItemId == itemId && r.ProductionOrderId == orderId).ToListAsync(ct);
        foreach (var row in rows.Where(r => tracked.Contains(r) && db.Entry(r).State == EntityState.Unchanged))
        {
            await db.Entry(row).ReloadAsync(ct);
        }

        return rows.Union(tracked.Where(r => db.Entry(r).State == EntityState.Added)).ToList();
    }

    /// <summary>Prioridade dos locais (ponto 27, CA 6): o padrão primeiro, depois os demais ativos em ordem de código.</summary>
    private async Task<(List<Guid> Priority, HashSet<Guid> Usable)> PriorityAsync(List<StockPosition> positions, List<Reservation> rows, CancellationToken ct)
    {
        var ids = positions.Select(p => p.LocationId).Union(rows.Select(r => r.LocationId)).ToList();
        var locations = await db.Locations.IgnoreQueryFilters().AsNoTracking().Where(l => ids.Contains(l.Id))
            .Select(l => new { l.Id, l.Code, l.IsDefault, Usable = l.IsActive && !l.IsDeleted }).ToListAsync(ct);
        var priority = locations.OrderBy(l => l.IsDefault && l.Usable ? 0 : l.Usable ? 1 : 2).ThenBy(l => l.Code, StringComparer.Ordinal).Select(l => l.Id).ToList();
        return (priority, locations.Where(l => l.Usable).Select(l => l.Id).ToHashSet());
    }

    private async Task<Guid?> DefaultLocationAsync(CancellationToken ct) =>
        await db.Locations.AsNoTracking().Where(l => l.IsDefault && l.IsActive).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
}
