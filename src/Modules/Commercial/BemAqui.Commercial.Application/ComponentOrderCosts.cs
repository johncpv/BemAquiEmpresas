using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Inventory.Contracts;
using BemAqui.Production.Contracts;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Custo da OS do conjunto no projeto (CFG-05b, ADR 0061 §4, adendo à ADR 0025): apontamentos e baixas ou devoluções de material de OS de conjunto
/// não cancelada não entram na razão <c>commercial.project_costs</c>; o custo dela vai para o estoque na conclusão e chega ao projeto uma vez, pela
/// baixa do conjunto na OS de origem. Consultado na hora do evento pelo <see cref="IProductionOrders"/> (a OS do conjunto existe antes de qualquer
/// apontamento nela).
/// </summary>
public static class ComponentOrderCosts
{
    /// <summary>Verdadeiro quando o lançamento é de OS de conjunto ainda não cancelada: fica fora do projeto.</summary>
    public static async Task<bool> DeferredAsync(IProductionOrders orders, Guid? productionOrderId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(orders);
        return productionOrderId is { } id && id != Guid.Empty
            && await orders.FindAsync(id, ct) is { ParentOrderId: not null, Status: not ProductionOrderState.Cancelled };
    }
}

/// <summary>
/// OS do conjunto cancelada (ADR 0061 §4, decisão 6 do PO): o material baixado e devolvido nela, que tinha ficado fora do projeto, entra no
/// realizado pelas fontes de sempre (<c>Labor</c>, <c>StockIssue</c>/<c>StockReturn</c>), uma vez (regra do <c>seq</c> e índice único), sem
/// <c>is_backfill</c>. OS de item de projeto: nada muda.
/// </summary>
public sealed class ComponentOrderCancelledConsumer(
    ICommercialDb db, IStockMovements movements, IProjectProductionCosts productionCosts, IProductionOrders orders, TimeProvider clock) : IIntegrationEventConsumer<ProductionOrderCancelled>
{
    public async Task HandleAsync(ProductionOrderCancelled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.ParentOrderId is null)
        {
            return;
        }

        // As horas pelo mesmo caminho do consumidor ao vivo: a OS já está cancelada, então o lançamento entra.
        // O valor vem pronto do lançamento (custo do cargo, snapshot): o Commercial não recebe quem apontou (CAD-04a CA 8), daí Guid.Empty.
        var labor = new LaborCostConsumer(db, clock, orders);
        foreach (var fact in await productionCosts.LaborCostsForOrderAsync(integrationEvent.ProductionOrderId, cancellationToken))
        {
            await labor.HandleAsync(new LaborEntryClosed(fact.LaborEntryId, fact.ProductionOrderId, integrationEvent.ProjectId, fact.StepId, Guid.Empty, 0, fact.Version, 0m,
                fact.Amount, fact.OccurredOn), cancellationToken);
        }

        foreach (var fact in await movements.ProjectMovementsForOrderAsync(integrationEvent.ProductionOrderId, cancellationToken))
        {
            await MaterialCostLedger.RecordAsync(db, fact, backfill: false, clock, cancellationToken);
        }
    }
}
