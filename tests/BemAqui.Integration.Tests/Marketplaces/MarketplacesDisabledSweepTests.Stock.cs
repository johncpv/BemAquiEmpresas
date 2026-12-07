using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Host.Persistence;
using BemAqui.Inventory.Application;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-00f CA 1: sem interessado registrado (o host de produção de hoje), a bateria de movimentos (entrada, saída, transferência, ajuste, reserva de OS,
    /// reserva e liberação de pedido, baixa do balcão e do pedido, devolução) deixa saldos e reservas como antes, publica os avisos de sempre (o custo médio)
    /// e nenhum aviso de disponível.
    /// </summary>
    private async Task StockWithoutInterestAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var (item, l1, l2) = await _harness.WithDbAsync(tenant, async db =>
            {
                var unit = await db.Units.Where(u => u.Code == "UN").Select(u => u.Id).FirstAsync();
                var created = new Item { Type = ItemType.RawMaterial, Code = "SWP-" + Guid.NewGuid().ToString("N")[..8], Name = "Peça varredura", UnitId = unit, Ncm = "84313110", CreatedAt = DateTimeOffset.UtcNow };
                var first = new Location { Code = "SWA-" + Guid.NewGuid().ToString("N")[..6], Name = "Varredura 1", CreatedAt = DateTimeOffset.UtcNow };
                var second = new Location { Code = "SWB-" + Guid.NewGuid().ToString("N")[..6], Name = "Varredura 2", CreatedAt = DateTimeOffset.UtcNow };
                db.Items.Add(created);
                db.Locations.AddRange(first, second);
                await db.SaveChangesAsync();
                return (created.Id, first.Id, second.Id);
            });

            async Task StepAsync(Func<IServiceProvider, Task> step)
            {
                await using var scope = await _harness.ScopeAsync(tenant);
                scope.ServiceProvider.GetRequiredService<StockAvailabilityInterestCache>().HasInterested.Should().BeFalse("ninguém registrou interesse");
                var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync();
                await step(scope.ServiceProvider);
                await db.SaveChangesAsync();
                await transaction.CommitAsync();
            }

            static async Task PostAsync(IServiceProvider sp, params StockPosting[] postings) =>
                (await sp.GetRequiredService<IStockMovements>().PostManyAsync(postings)).IsSuccess.Should().BeTrue();

            var transfer = Guid.NewGuid();
            var order = new ReservationOrder(Guid.NewGuid(), Guid.NewGuid());
            var salesOrder = Guid.NewGuid();
            await StepAsync(sp => PostAsync(sp, new StockPosting(StockMovementType.Receipt, item, l1, null, 10m, 10m, StockSources.GoodsReceipt, Guid.NewGuid())));
            await StepAsync(sp => PostAsync(sp, new StockPosting(StockMovementType.Issue, item, l1, null, -1m, null, StockSources.ManualPosting, Guid.NewGuid())));
            await StepAsync(sp => PostAsync(sp,
                new StockPosting(StockMovementType.Transfer, item, l1, null, -2m, null, StockSources.ManualPosting, transfer, Leg: 1),
                new StockPosting(StockMovementType.Transfer, item, l2, null, 2m, null, StockSources.ManualPosting, transfer, Leg: 2)));
            await StepAsync(sp => PostAsync(sp, new StockPosting(StockMovementType.Adjustment, item, l1, null, 1m, null, StockSources.Adjustment, Guid.NewGuid())));
            await StepAsync(async sp =>
            {
                var allocator = sp.GetRequiredService<ReservationAllocator>();
                await allocator.LockItemAsync(item);
                await allocator.ReconcileAsync(order, item, 2m, null, new ReservationContext("OS da varredura"));
            });
            await StepAsync(async sp =>
            {
                var allocator = sp.GetRequiredService<ReservationAllocator>();
                await allocator.LockItemAsync(item);
                await allocator.ReconcileAsync(order, item, 0m, null, new ReservationContext("OS da varredura", OrderClosed: true));
            });
            await StepAsync(async sp => (await sp.GetRequiredService<ISalesReservations>().ReserveAsync(
                new SourceReservationRequest("SalesOrder", salesOrder, l1, [new SourceReservationLine(item, 3m)], null, "Pedido da varredura"))).Reserved.Should().BeTrue());
            await StepAsync(sp => sp.GetRequiredService<ISalesReservations>().ReleaseAsync("SalesOrder", salesOrder, "Liberado"));
            await StepAsync(async sp => (await sp.GetRequiredService<ISalesReservations>().ReserveAsync(
                new SourceReservationRequest("SalesOrder", salesOrder, l1, [new SourceReservationLine(item, 2m)], null, "Pedido da varredura"))).Reserved.Should().BeTrue());
            await StepAsync(sp => PostAsync(sp, new StockPosting(StockMovementType.Issue, item, l1, null, -1m, null, StockSources.Sale, Guid.NewGuid())));
            await StepAsync(sp => PostAsync(sp, new StockPosting(StockMovementType.Issue, item, l1, null, -2m, null, StockSources.Sale, salesOrder,
                ReservationSourceType: "SalesOrder", ReservationSourceId: salesOrder)));
            await StepAsync(sp => PostAsync(sp, new StockPosting(StockMovementType.Return, item, l1, null, 1m, 10m, StockSources.SaleReturn, Guid.NewGuid())));

            await _harness.WithDbAsync(tenant, async db =>
            {
                var positions = await db.StockPositions.AsNoTracking().Where(p => p.ItemId == item).ToDictionaryAsync(p => p.LocationId);
                (positions[l1].QuantityOnHand, positions[l1].QuantityReserved).Should().Be((6m, 0m));
                (positions[l2].QuantityOnHand, positions[l2].QuantityReserved).Should().Be((2m, 0m));
                (await db.StockMovements.AsNoTracking().CountAsync(m => m.ItemId == item)).Should().Be(8);
                var types = await db.OutboxMessages.AsNoTracking().Select(m => new { m.Type, m.Payload }).ToListAsync();
                types.Should().Contain(m => m.Type == IntegrationEventRegistry.NameOf(typeof(ItemAverageCostChanged)) && m.Payload.Contains(item.ToString()), "os avisos de sempre continuam");
                types.Should().NotContain(m => m.Type == IntegrationEventRegistry.NameOf(typeof(StockAvailabilityChanged)) || m.Type == IntegrationEventRegistry.NameOf(typeof(StockAvailabilityBulkChanged)),
                    "sem interessado, nenhum aviso de disponível");
                return 0;
            });
        }
    }
}
