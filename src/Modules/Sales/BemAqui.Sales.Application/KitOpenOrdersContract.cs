using BemAqui.Catalog.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// <see cref="IKitOpenOrders"/> (CAT-09, revisão M3): pedido de venda não cancelado com linha do kit e reserva ativa de algum item. A reserva do pedido
/// é dos componentes (o pedido explode o kit), então qualquer reserva ativa do pedido conta.
/// </summary>
public sealed class KitOpenOrdersContract(ISalesDb db, ISalesReservations reservations) : IKitOpenOrders
{
    public async Task<bool> HasActiveReservationsAsync(Guid kitItemId, CancellationToken cancellationToken = default)
    {
        var orderIds = await db.SalesOrders.AsNoTracking()
            .Where(o => o.Status != SalesOrderStatus.Cancelled && db.SalesOrderLines.Any(l => l.OrderId == o.Id && l.ItemId == kitItemId))
            .Select(o => o.Id).ToListAsync(cancellationToken);
        foreach (var orderId in orderIds)
        {
            if ((await reservations.ForSourceAsync(SalesOrderRules.SourceType, orderId, cancellationToken)).Any(r => r.Status == ReservationState.Active))
            {
                return true;
            }
        }

        return false;
    }
}
