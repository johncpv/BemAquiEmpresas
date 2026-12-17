using BemAqui.Integration.Tests.Inventory;
using BemAqui.Inventory.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Production;

/// <summary>
/// Correções da revisão do deadlock de 16/12/2026 (M2): a requisição baixava o item A (com a MOV presa) e só na reconciliação do fim travava os
/// outros itens da BOM; o recebimento de um deles (B), com B travado e esperando a MOV, fechava o ciclo.
/// </summary>
public partial class FabricationOrdersTests
{
    [Fact]
    public async Task Requisicao_de_um_componente_espera_o_recebimento_de_outro_da_BOM_sem_deadlock()
    {
        var (owner, order, _, _) = await BomOrderAsync(quantity: 2m);
        var (_, engineer) = await ActorAsync("engineering");
        var steel = await MaterialAsync("Chapa " + Guid.NewGuid().ToString("N")[..4]);
        var bolt = await MaterialAsync("Parafuso " + Guid.NewGuid().ToString("N")[..4]);
        await ReceiveStockAsync(steel, 20m, 100m);
        await ReleasedBomAsync(engineer, order, BomLine(steel, 6m), BomLine(bolt, 2m));
        await DrainOutboxAsync();
        var draft = await OkAsync(await owner.GetAsync($"{Inventory}/production-orders/{order}/requisitions/draft"));
        var line = draft.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("itemId").GetGuid() == steel);
        var dock = await WithDbAsync(async db =>
        {
            var location = new Location { Code = Unique("L"), Name = "Doca " + Guid.NewGuid().ToString("N")[..4], CreatedAt = DateTimeOffset.UtcNow };
            db.Locations.Add(location);
            await db.SaveChangesAsync();
            return location.Id;
        });
        var (_, warehouse) = await ActorAsync("warehouse");

        var response = await ItemLockRace.ReceiveWhileBlockedAsync(ScopeAsync, bolt, dock, 4m, 5m, () => IssueAsync(warehouse, order, null, ReqLine(line, 12m)));

        (await CreatedAsync(response)).GetProperty("status").GetString().Should().Be("Completed");
        var movements = await MovementsOfAsync(order);
        movements.Should().ContainSingle(m => m.ItemId == steel && m.Quantity == -12m);
        (await WithDbAsync(db => db.StockPositions.AsNoTracking().Where(p => p.ItemId == bolt && p.LocationId == dock).Select(p => p.QuantityOnHand).SingleAsync())).Should().Be(4m);
    }
}
