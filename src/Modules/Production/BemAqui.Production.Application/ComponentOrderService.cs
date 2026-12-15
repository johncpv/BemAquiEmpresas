using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Engineering.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Production.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Production.Application;

/// <summary>
/// "Gerar OS dos conjuntos" (CFG-05b Parte B, ADR 0061): a partir da BOM liberada de uma OS, as linhas de itens marcados Fabricado viram OS de fabricação
/// próprias, ligadas à OS de origem. O item e a necessidade vêm da BOM no servidor (o cliente manda só o id da linha e a quantidade, B-11); a quantidade
/// vai até a necessidade + 20%. Um nível por vez: a OS do conjunto pode gerar as dos seus conjuntos, até <see cref="ComponentOrderRules.MaxDepth"/>.
/// Não depende do módulo <c>configurator</c>.
/// </summary>
public sealed class ComponentOrderService(
    IProductionDb db, IBoms boms, IItems items, IStockReservations reservations, IStockBalances balances, IStandardBoms standardBoms, FabricationOrderService fabrication)
{
    public const string ComponentIndex = "ux_production_orders_component";

    private static readonly ProductionOrderStatus[] Closed = [ProductionOrderStatus.Completed, ProductionOrderStatus.Cancelled];

    /// <summary>Prévia (B-1): necessidade, disponível, o que falta, as OS do conjunto já ligadas e a quantidade sugerida de cada linha fabricada.</summary>
    public async Task<Result<ComponentOrderPreview>> PreviewAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await FindAsync(orderId, cancellationToken);
        if (order is null)
        {
            return InstallationOrderService.NotFound();
        }

        var bom = await boms.ReleasedForOrderAsync(orderId, cancellationToken);
        if (bom is null)
        {
            return new ComponentOrderPreview(order.Id, order.Number, false, null, []);
        }

        var made = await MadeAsync(bom, cancellationToken);
        if (made.Count == 0)
        {
            return new ComponentOrderPreview(order.Id, order.Number, true, bom.Revision, []);
        }

        var itemIds = made.Select(m => m.Item.Id).Distinct().ToList();
        var reserved = (await reservations.ForOrderAsync(orderId, cancellationToken)).Where(r => r.Status != ReservationState.Released)
            .GroupBy(r => r.ItemId).ToDictionary(g => g.Key, g => g.Sum(r => r.Reserved + r.Issued));
        var free = (await balances.GetAsync(itemIds, null, cancellationToken)).GroupBy(b => b.ItemId).ToDictionary(g => g.Key, g => g.Sum(b => Math.Max(b.Available, 0m)));
        var existing = await ChildrenAsync(orderId, cancellationToken);
        var structures = await standardBoms.ReleasedForItemsAsync(itemIds, cancellationToken);
        var lines = made.Select(m =>
        {
            var mine = existing.Where(c => c.ProductId == m.Item.Id && c.Status != ProductionOrderStatus.Cancelled).OrderBy(c => c.Number, StringComparer.Ordinal).ToList();
            var open = mine.Where(c => !Closed.Contains(c.Status)).Sum(c => c.Quantity.GetValueOrDefault());
            var covered = reserved.GetValueOrDefault(m.Item.Id);
            var available = free.GetValueOrDefault(m.Item.Id);
            var shortage = ComponentOrderRules.Shortage(m.Required, covered, available);
            return new ComponentOrderCandidate(m.BomLineId, m.Item.Id, m.Item.Code, m.Item.Name, m.Item.UnitCode, m.Required, covered, available, shortage, open,
                mine.Select(Ref).ToList(), ComponentOrderRules.Suggested(shortage, open),
                ComponentOrderRules.MaxQuantity(m.Required, mine.Sum(c => c.Quantity.GetValueOrDefault())), structures.ContainsKey(m.Item.Id));
        }).ToList();
        return new ComponentOrderPreview(order.Id, order.Number, true, bom.Revision, lines);
    }

    /// <summary>
    /// "Gerar N OS" (B-2) e "Gerar o complemento" (B-4): uma OS por linha escolhida, na mesma transação, no mesmo projeto, com a OS de origem, o
    /// produto e a quantidade. OS do conjunto aberta para a mesma origem e item: 409 <c>component_order_exists</c> com o número (sem o complemento).
    /// Duas gerações juntas: o índice único deixa uma, a outra recebe o mesmo 409.
    /// </summary>
    public async Task<Result<ComponentOrderGenerated>> GenerateAsync(Guid orderId, ComponentOrderGenerateInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        // Trava a OS de origem (SELECT … FOR UPDATE) antes de conferir a situação: um cancelamento simultâneo espera esta geração ou é visto aqui.
        // xmin é coluna de sistema (token de concorrência): o SELECT * não a traz, por isso vai explícita.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var parent = await db.ProductionOrders.FromSql($"SELECT *, xmin FROM production.production_orders WHERE id = {orderId} FOR UPDATE")
            .FirstOrDefaultAsync(cancellationToken);
        if (parent is null || parent.Type != ProductionOrderType.Fabrication)
        {
            return InstallationOrderService.NotFound();
        }

        if (Closed.Contains(parent.Status))
        {
            return Error.Conflict("production_order_closed", "OS concluída ou cancelada não gera OS dos conjuntos.");
        }

        var requested = input.Lines ?? [];
        if (requested.Count is 0 or > 100)
        {
            return InstallationTemplateService.Invalid("lines", "Escolha de 1 a 100 conjuntos.");
        }

        if (await DepthAsync(parent, cancellationToken) >= ComponentOrderRules.MaxDepth)
        {
            return InstallationTemplateService.Invalid("lines", $"Esta OS já está no {ComponentOrderRules.MaxDepth}º nível de conjuntos. Gere os conjuntos dela à mão.");
        }

        var bom = await boms.ReleasedForOrderAsync(orderId, cancellationToken);
        if (bom is null)
        {
            return Error.Conflict("bom_not_released", "Libere a BOM desta OS antes de gerar as OS dos conjuntos.");
        }

        // Duas linhas da BOM com o mesmo item fabricado são um conjunto só (a necessidade somada); qualquer das linhas escolhe o grupo.
        var made = (await MadeAsync(bom, cancellationToken)).SelectMany(m => m.LineIds.Select(id => (id, m))).ToDictionary(x => x.id, x => x.m);
        var existing = await ChildrenAsync(orderId, cancellationToken);
        var plan = new List<(MadeLine Line, decimal Quantity, short Seq)>();
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        for (var i = 0; i < requested.Count; i++)
        {
            var line = requested[i];
            if (!made.TryGetValue(line.BomLineId, out var source) || plan.Any(p => p.Line.Item.Id == source.Item.Id))
            {
                errors.TryAdd($"lines[{i}].bomLineId", ["Escolha uma linha de item fabricado da BOM liberada desta OS."]);
                continue;
            }

            var mine = existing.Where(c => c.ProductId == source.Item.Id && c.Status != ProductionOrderStatus.Cancelled).ToList();
            var open = mine.Where(c => !Closed.Contains(c.Status)).ToList();
            if (open.Count > 0 && !input.Complement)
            {
                var numbers = string.Join(", ", open.Select(c => c.Number).Order(StringComparer.Ordinal));
                return Error.Conflict("component_order_exists", $"O conjunto {source.Item.Code} – {source.Item.Name} já está na {numbers}. Para a diferença, gere o complemento.") with
                {
                    Data = new Dictionary<string, object?> { ["orderNumber"] = open[0].Number, ["orderId"] = open[0].Id, ["bomLineId"] = line.BomLineId },
                };
            }

            // O teto é da linha inteira: desconta as OS do conjunto abertas e concluídas (não canceladas), para o limite não ser furado em sequência.
            var max = ComponentOrderRules.MaxQuantity(source.Required, mine.Sum(c => c.Quantity.GetValueOrDefault()));
            if (line.Quantity <= 0m || line.Quantity > max || decimal.Round(line.Quantity, 4) != line.Quantity)
            {
                errors.TryAdd($"lines[{i}].quantity", [line.Quantity <= 0m ? "Informe uma quantidade maior que zero." : ComponentOrderRules.TooMuch(max, source.Item.UnitCode)]);
                continue;
            }

            plan.Add((source, line.Quantity, ComponentOrderRules.NextSeq(existing.Where(c => c.ProductId == source.Item.Id).Select(c => c.ComponentSeq ?? (short)1))));
        }

        if (errors.Count > 0)
        {
            return Error.Validation("validation", errors.First().Value[0], errors);
        }

        var created = new List<ProductionOrder>();
        foreach (var (line, quantity, seq) in plan)
        {
            created.Add(await fabrication.CreateComponentAsync(parent, line.Item.Id, quantity, line.BomLineId, seq, cancellationToken));
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ComponentIndex))
        {
            return Error.Conflict("component_order_exists", "Outra pessoa gerou a OS deste conjunto agora. Recarregue.");
        }

        foreach (var order in created)
        {
            await fabrication.NotifyComponentWithoutRoutingAsync(order, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new ComponentOrderGenerated(created.Count, created.Select(Ref).ToList());
    }

    /// <summary>
    /// Bloco "OS dos conjuntos" (B-5 e B-6): as OS dos conjuntos desta OS com a etapa atual, a previsão de término do plano e o aviso quando ela passa do
    /// início da próxima etapa desta OS (ADR 0061 §3).
    /// </summary>
    public async Task<Result<ComponentOrdersView>> ListAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await FindAsync(orderId, cancellationToken);
        if (order is null)
        {
            return InstallationOrderService.NotFound();
        }

        var bom = await boms.ReleasedForOrderAsync(orderId, cancellationToken);
        var fabricated = bom is null ? 0 : (await MadeAsync(bom, cancellationToken)).Count;
        var children = (await ChildrenAsync(orderId, cancellationToken)).OrderBy(c => c.Number, StringComparer.Ordinal).ToList();
        var ids = children.Select(c => c.Id).Append(orderId).ToList();
        var steps = (await db.ProductionOrderSteps.AsNoTracking().Where(s => ids.Contains(s.OrderId)).OrderBy(s => s.Sequence)
            .Select(s => new { s.OrderId, s.Code, s.Name, s.Status }).ToListAsync(cancellationToken)).ToLookup(s => s.OrderId);
        var forecasts = (await db.ScheduleStepForecastsView.Where(f => ids.Contains(f.ProductionOrderId))
            .Select(f => new { f.ProductionOrderId, f.PlannedStart, f.PlannedEnd, f.NoForecastReason }).ToListAsync(cancellationToken)).ToLookup(f => f.ProductionOrderId);
        var parentStart = forecasts[orderId].Where(f => f.PlannedStart != null).Select(f => f.PlannedStart).Min();
        var products = (await items.FindAsync(children.Where(c => c.ProductId != null).Select(c => c.ProductId!.Value).Distinct().ToList(), cancellationToken)).ToDictionary(i => i.Id);
        var rows = children.Select(c =>
        {
            var mine = steps[c.Id].ToList();
            var index = FabricationRules.CurrentIndex(mine.Select(s => s.Status).ToList());
            var plan = forecasts[c.Id].ToList();
            var reason = plan.FirstOrDefault(f => f.NoForecastReason is not null)?.NoForecastReason;
            var end = reason is null && plan.Count > 0 ? plan.Max(f => f.PlannedEnd) : null;
            var product = c.ProductId is { } p ? products.GetValueOrDefault(p) : null;
            var open = !Closed.Contains(c.Status);
            return new ComponentOrderRow(c.Id, c.Number, c.ProductId, product?.Code, product?.Name, c.Quantity.GetValueOrDefault(), c.Status.ToString(), mine.Select(s => s.Code ?? string.Empty).ToList(),
                index, index < 0 ? null : mine[index].Name, end, reason, open && end is { } e && parentStart is { } s0 && e >= s0, c.ComponentSeq ?? 1);
        }).ToList();
        var parent = order.ParentOrderId is { } parentId ? await db.ProductionOrders.AsNoTracking().Where(o => o.Id == parentId).Select(o => o.Number).FirstOrDefaultAsync(cancellationToken) : null;
        return new ComponentOrdersView(order.Id, order.ParentOrderId, parent, bom is not null, fabricated, rows, rows.Count(r => r.Status is not ("Completed" or "Cancelled")),
            await DepthAsync(order, cancellationToken));
    }

    private async Task<ProductionOrder?> FindAsync(Guid id, CancellationToken ct) =>
        await db.ProductionOrders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id && o.Type == ProductionOrderType.Fabrication, ct);

    private async Task<List<ProductionOrder>> ChildrenAsync(Guid parentId, CancellationToken ct) =>
        await db.ProductionOrders.AsNoTracking().Where(o => o.ParentOrderId == parentId).ToListAsync(ct);

    /// <summary>Item fabricado da BOM liberada: a primeira linha (a que fica gravada na OS do conjunto), todas as linhas do item e a necessidade somada.</summary>
    private sealed record MadeLine(Guid BomLineId, IReadOnlyList<Guid> LineIds, ItemSummary Item, decimal Required);

    /// <summary>
    /// Linhas da BOM liberada cujo item está marcado Fabricado (fora Serviço e excluído), pelo <c>IItems</c>, agrupadas por item: duas linhas com o
    /// mesmo conjunto somam a necessidade e geram uma OS só (o mesmo <c>component_seq</c> e número por item).
    /// </summary>
    private async Task<List<MadeLine>> MadeAsync(ReleasedBomInfo bom, CancellationToken ct)
    {
        var found = (await items.FindAsync(bom.Lines.Select(l => l.ItemId).Distinct().ToList(), ct)).ToDictionary(i => i.Id);
        return bom.Lines.Where(l => l.RequiredQty > 0m && found.GetValueOrDefault(l.ItemId) is { SupplyMode: SupplyMode.Make, IsDeleted: false } i && i.Type != ItemType.Service)
            .GroupBy(l => l.ItemId)
            .Select(g => new MadeLine(g.First().BomLineId, g.Select(l => l.BomLineId).ToList(), found[g.Key], g.Sum(l => l.RequiredQty))).ToList();
    }

    /// <summary>Nível da OS na cadeia de conjuntos: 0 na OS de item, 1 no conjunto, 2 no conjunto do conjunto…</summary>
    private async Task<int> DepthAsync(ProductionOrder order, CancellationToken ct)
    {
        var depth = 0;
        var parent = order.ParentOrderId;
        while (parent is { } id && depth <= ComponentOrderRules.MaxDepth)
        {
            depth++;
            parent = await db.ProductionOrders.AsNoTracking().Where(o => o.Id == id).Select(o => o.ParentOrderId).FirstOrDefaultAsync(ct);
        }

        return depth;
    }

    private static ComponentOrderRef Ref(ProductionOrder o) => new(o.Id, o.Number, o.Quantity.GetValueOrDefault(), o.Status.ToString());
}
