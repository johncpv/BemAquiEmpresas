using BemAqui.Production.Domain;

namespace BemAqui.Production.Application;

/// <summary>
/// Criação da OS do conjunto (CFG-05b B-2, ADR 0061 §1): OS de fabricação comum, sem item de projeto, ligada à OS de origem e à linha da BOM liberada
/// dela, com as etapas do roteiro sugerido pela mesma regra de hoje, só pelo produto (o roteiro do item de projeto é do produto vendido, não do conjunto).
/// Quem valida a BOM, a quantidade e a concorrência é o <see cref="ComponentOrderService"/>; aqui só monta e anexa ao contexto.
/// </summary>
public sealed partial class FabricationOrderService
{
    internal async Task<ProductionOrder> CreateComponentAsync(ProductionOrder parent, Guid productId, decimal quantity, Guid bomLineId, short seq, CancellationToken ct)
    {
        var order = new ProductionOrder
        {
            Number = await numbers.NextAsync(InstallationOrderService.DocType, ct), Type = ProductionOrderType.Fabrication, ProjectId = parent.ProjectId,
            ContractId = parent.ContractId, ProjectItemId = null, ParentOrderId = parent.Id, ParentBomLineId = bomLineId, ComponentSeq = seq, ProductId = productId,
            Quantity = quantity, Priority = parent.Priority, CreatedAt = clock.GetUtcNow(), CreatedBy = currentUser.UserId,
        };
        db.ProductionOrders.Add(order);
        await board.ChangedAsync(order.Id, ct);
        if (await SuggestAsync(null, productId, ct) is { } routing)
        {
            order.RoutingTemplateId = routing.Id;
            AddSteps(order, routing.Steps.Select(s => new FabricationStepDraft(null, s.Sequence, s.Name, s.Code, s.WorkCenterId, s.StandardHours, s.IsQualityStep, s.RequiresApproval,
                s.Checklist.OrderBy(c => c.Sequence).Select(c => c.Text).ToList())).ToList());
        }

        return order;
    }

    /// <summary>Aviso "OS sem roteiro" da OS do conjunto, o mesmo da OS de item (CA 4, R-PRP-5).</summary>
    internal async Task NotifyComponentWithoutRoutingAsync(ProductionOrder order, CancellationToken ct)
    {
        if (order.RoutingTemplateId is null && await projects.FindAsync(order.ProjectId, ct) is { } project)
        {
            await NotifyNoRoutingAsync(order, project, ct);
        }
    }
}
