using BemAqui.Host.Persistence;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Platform.Domain;
using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-00i2 CA 1 e 2: "reserva e expiração de hoje". Sem quem chame o contrato, a reserva de pedido continua tudo ou nada (falta não reserva nada), o job de
    /// expiração roda como antes, nenhum pedido ganha frete, entrega, "Vendido sem saldo" ou "sem movimento de estoque", e nenhuma venda tem frete nem fica sem
    /// baixa: as colunas novas ficam no padrão e o total dos pedidos existentes é o de antes (subtotal − descontos).
    /// </summary>
    private async Task ReservationAndExpiryAsTodayAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var (item, location) = await _harness.WithDbAsync(tenant, async db =>
            {
                var unit = await db.Units.Where(u => u.Code == "UN").Select(u => u.Id).FirstAsync();
                var created = new Item { Type = ItemType.RawMaterial, Code = "SWR-" + Guid.NewGuid().ToString("N")[..8], Name = "Peça reserva", UnitId = unit, Ncm = "84313110", CreatedAt = DateTimeOffset.UtcNow };
                var place = new Location { Code = "SWR-" + Guid.NewGuid().ToString("N")[..6], Name = "Varredura reserva", CreatedAt = DateTimeOffset.UtcNow };
                db.Items.Add(created);
                db.Locations.Add(place);
                await db.SaveChangesAsync();
                return (created.Id, place.Id);
            });

            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync();
                (await scope.ServiceProvider.GetRequiredService<IStockMovements>()
                    .PostAsync(new StockPosting(StockMovementType.Receipt, item, location, null, 1m, 10m, StockSources.GoodsReceipt, Guid.NewGuid()))).IsSuccess.Should().BeTrue();
                var outcome = await scope.ServiceProvider.GetRequiredService<ISalesReservations>()
                    .ReserveAsync(new SourceReservationRequest(SalesOrderRules.SourceType, Guid.NewGuid(), location, [new SourceReservationLine(item, 2m)], null, "Pedido da varredura"));
                outcome.Reserved.Should().BeFalse("o ReserveAsync continua tudo ou nada");
                await transaction.CommitAsync();
            }

            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                await scope.ServiceProvider.GetRequiredService<SalesOrderService>().ExpireAsync();
            }

            await _harness.WithDbAsync(tenant, async db =>
            {
                (await db.StockPositions.AsNoTracking().Where(p => p.ItemId == item).Select(p => p.QuantityReserved).SingleAsync()).Should().Be(0m);
                (await db.SalesOrders.AsNoTracking().CountAsync(o => o.ShippingAmount != 0 || o.ShipBy != null || o.SoldWithoutStock || o.StockHandling != null || o.ShipToCity != null
                    || o.ShipToZip != null || o.ShipToStreet != null)).Should().Be(0, "nenhum pedido ganha frete, entrega ou marca sem o módulo");
                (await db.SalesOrders.AsNoTracking().CountAsync(o => o.Total != o.Subtotal - o.DiscountTotal)).Should().Be(0, "o total dos pedidos é o de antes");
                (await db.Sales.AsNoTracking().CountAsync(s => s.ShippingAmount != 0 || s.WithoutStockMovement)).Should().Be(0, "nenhuma venda com frete ou sem baixa");
                (await db.SalesOrderTransitions.AsNoTracking().CountAsync(t => t.Action == "delivery")).Should().Be(0);
                return 0;
            });
        }
    }
}
