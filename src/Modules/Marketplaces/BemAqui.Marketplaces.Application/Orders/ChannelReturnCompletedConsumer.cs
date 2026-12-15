using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// MKT-00k2 CA 14: a devolução de venda do pedido foi concluída por uma pessoa no Vendas. As tarefas "Receber a devolução" abertas do pedido do canal fecham
/// sozinhas (menos no pedido com "Confirmar cancelamento", que volta pelo estorno), com quem e quando (do evento). Nada mais: nenhuma devolução nasce daqui (CA 15). Sem o módulo liberado, nada.
/// </summary>
public sealed class ChannelReturnCompletedConsumer(IMarketplacesDb db, TenantContextHolder tenant) : IIntegrationEventConsumer<OrderSaleReturnCompleted>
{
    public async Task HandleAsync(OrderSaleReturnCompleted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var orderIds = await db.ChannelOrders.AsNoTracking().Where(o => o.SalesOrderId == integrationEvent.SalesOrderId).Select(o => o.Id).ToListAsync(cancellationToken);
        if (orderIds.Count == 0)
        {
            return;
        }

        // Revisão B1: no pedido com "Confirmar cancelamento" a mercadoria volta pelo estorno; a tarefa dele não fecha por esta devolução (a mesma regra da tela).
        var byReversal = await db.ChannelOrderPendings.AsNoTracking()
            .Where(p => orderIds.Contains(p.ChannelOrderId) && p.Kind == ChannelOrderPendingKinds.ConfirmCancellation).Select(p => p.ChannelOrderId).Distinct().ToListAsync(cancellationToken);
        orderIds = [.. orderIds.Where(id => !byReversal.Contains(id))];
        if (orderIds.Count == 0)
        {
            return;
        }

        var open = await db.ChannelOrderIncidents
            .Where(i => orderIds.Contains(i.ChannelOrderId) && i.TaskKind == ChannelIncidentTask.ReceiveReturn && i.TaskDoneAt == null).ToListAsync(cancellationToken);
        var closed = 0;
        foreach (var incident in open)
        {
            closed += incident.CompleteTask(integrationEvent.CompletedBy, integrationEvent.CompletedAt) ? 1 : 0;
        }

        if (closed > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
