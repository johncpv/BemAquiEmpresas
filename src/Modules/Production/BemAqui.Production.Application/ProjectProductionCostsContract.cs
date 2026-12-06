using BemAqui.BuildingBlocks.Time;
using BemAqui.HR.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Production.Domain;
using BemAqui.Production.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Production.Application;

/// <summary>
/// <see cref="IProjectProductionCosts"/> (DSH-02 CA 12 e 14): minutos da última versão do custo do apontamento (histórico da PRD-04), centro
/// de trabalho da etapa e o nome pelo <see cref="IEmployees"/>; NC das OS do projeto com o custo estimado.
/// </summary>
public sealed class ProjectProductionCostsContract(IProductionDb db, IEmployees employees, ProductionParametersService parameters, FinishedGoods goods, IStockMovements stock)
    : IProjectProductionCosts
{
    /// <summary>
    /// "Em conjuntos (em produção)" (CFG-05b, ADR 0061 §4): o custo apurado (horas + material, o mesmo da conclusão) das OS de conjunto do projeto. A aberta
    /// conta inteira; a concluída, na proporção do conjunto que a OS de origem ainda não baixou (o que já baixou está no realizado, pelo custo médio).
    /// OS de conjunto com a OS de origem cancelada fica de fora: o custo já voltou ao projeto ou está no estoque.
    /// </summary>
    public async Task<ProjectComponentCost> ComponentsInProgressAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var components = await db.ProductionOrders.AsNoTracking()
            .Where(o => o.ProjectId == projectId && o.Type == ProductionOrderType.Fabrication && o.ParentOrderId != null && o.Status != ProductionOrderStatus.Cancelled
                && db.ProductionOrders.Any(p => p.Id == o.ParentOrderId && p.Status != ProductionOrderStatus.Cancelled))
            .ToListAsync(cancellationToken);
        if (components.Count == 0)
        {
            return new ProjectComponentCost(0, 0m);
        }

        var issued = new Dictionary<(Guid Parent, Guid Item), decimal>();
        foreach (var parent in components.Where(o => o.Status == ProductionOrderStatus.Completed).Select(o => o.ParentOrderId!.Value).Distinct())
        {
            foreach (var line in (await stock.CostByOrderAsync(parent, cancellationToken)).Lines)
            {
                issued[(parent, line.ItemId)] = line.Quantity;
            }
        }

        var produced = components.Where(o => o.Status == ProductionOrderStatus.Completed && o.ProductId != null)
            .GroupBy(o => (o.ParentOrderId!.Value, o.ProductId!.Value)).ToDictionary(g => g.Key, g => g.Sum(o => o.Quantity.GetValueOrDefault()));
        var total = 0m;
        var count = 0;
        foreach (var order in components)
        {
            var cost = (await goods.CostAsync(order, cancellationToken)).Total;
            var share = 1m;
            if (order.Status == ProductionOrderStatus.Completed)
            {
                var key = (order.ParentOrderId!.Value, order.ProductId.GetValueOrDefault());
                share = ComponentOrderRules.PendingShare(produced.GetValueOrDefault(key), issued.GetValueOrDefault(key));
            }

            if (share > 0m && cost != 0m)
            {
                total += cost * share;
                count++;
            }
        }

        return new ProjectComponentCost(count, Math.Round(total, 2, MidpointRounding.AwayFromZero));
    }

    public async Task<IReadOnlyList<LaborCostFact>> LaborCostsForOrderAsync(Guid productionOrderId, CancellationToken cancellationToken = default)
    {
        var entries = await db.LaborEntries.AsNoTracking().Where(e => e.OrderId == productionOrderId && e.EndedAt != null && e.CostVersion > 0)
            .Select(e => new { e.Id, e.OrderId, e.OrderStepId, e.EmployeeId, e.CostVersion, e.Cost, e.EndedAt }).ToListAsync(cancellationToken);
        return entries.Select(e => new LaborCostFact(e.Id, e.OrderId, e.OrderStepId, e.EmployeeId, e.CostVersion, e.Cost,
            DateOnly.FromDateTime(BusinessTime.ToBusiness(e.EndedAt!.Value).DateTime))).ToList();
    }

    public async Task<IReadOnlyList<LaborEntryCostInfo>> LaborEntriesAsync(IReadOnlyCollection<Guid> laborEntryIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(laborEntryIds);
        if (laborEntryIds.Count == 0)
        {
            return [];
        }

        var ids = laborEntryIds.Distinct().ToArray();
        var entries = await db.LaborEntries.AsNoTracking().Where(e => ids.Contains(e.Id)).Select(e => new { e.Id, e.OrderId, e.OrderStepId }).ToListAsync(cancellationToken);
        var orderIds = entries.Select(e => e.OrderId).Distinct().ToArray();
        var stepIds = entries.Select(e => e.OrderStepId).Distinct().ToArray();
        var orders = await db.ProductionOrders.AsNoTracking().Where(o => orderIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Number, cancellationToken);
        var steps = await db.ProductionOrderSteps.AsNoTracking().Where(s => stepIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.WorkCenterId, cancellationToken);
        var history = await db.LaborCostHistory.AsNoTracking().Where(h => ids.Contains(h.LaborEntryId)).Select(h => new { h.LaborEntryId, h.CostVersion, h.Minutes }).ToListAsync(cancellationToken);
        var minutes = history.GroupBy(h => h.LaborEntryId).ToDictionary(g => g.Key, g => g.MaxBy(h => h.CostVersion)!.Minutes);
        var centerIds = steps.Values.Where(c => c != null).Select(c => c!.Value).Distinct().ToArray();
        var centers = await db.WorkCenters.AsNoTracking().Where(c => centerIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        return entries.Select(e =>
        {
            var center = steps.GetValueOrDefault(e.OrderStepId);
            return new LaborEntryCostInfo(e.Id, e.OrderId, orders.GetValueOrDefault(e.OrderId, string.Empty), center, center is { } c ? centers.GetValueOrDefault(c) : null, minutes.GetValueOrDefault(e.Id));
        }).ToList();
    }

    public async Task<IReadOnlyList<LaborEntryWorkerInfo>> LaborWorkersAsync(IReadOnlyCollection<Guid> laborEntryIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(laborEntryIds);
        if (laborEntryIds.Count == 0)
        {
            return [];
        }

        var ids = laborEntryIds.Distinct().ToArray();
        var rows = await db.LaborEntries.AsNoTracking().Where(e => ids.Contains(e.Id)).Select(e => new { e.Id, e.EmployeeId, e.HourlyCostSnapshot }).ToListAsync(cancellationToken);
        var names = (await employees.FindAsync(rows.Select(r => r.EmployeeId).Distinct().ToList(), cancellationToken)).ToDictionary(e => e.Id, e => e.Name);
        // Custo-hora por apontamento só com o parâmetro "custo-hora por apontamento" ligado (decisão do PO de 22/10/2026); desligado, só o nome.
        var showRate = await parameters.ShowLaborEntryCostAsync(cancellationToken);
        return rows.Select(r => new LaborEntryWorkerInfo(r.Id, names.GetValueOrDefault(r.EmployeeId, string.Empty), showRate ? r.HourlyCostSnapshot : null)).ToList();
    }

    public async Task<ProjectNonConformityCost> NonConformitiesAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var costs = await db.NonConformities.AsNoTracking()
            .Where(n => db.ProductionOrders.Any(o => o.Id == n.OrderId && o.ProjectId == projectId))
            .Select(n => n.Cost)
            .ToListAsync(cancellationToken);
        return new ProjectNonConformityCost(costs.Count, costs.Sum(c => c ?? 0m));
    }
}
