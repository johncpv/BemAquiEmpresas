using System.Net.Http.Json;
using BemAqui.Inventory.Contracts;
using BemAqui.Pos.Application;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Pos;

/// <summary>
/// CAT-09 (revisão de segurança): kit vendido no caixa. A composição fica na linha já na ingestão (M4) e a baixa segue ela mesmo com a composição trocada
/// depois; a devolução parcial, repetida, volta os componentes da composição gravada; o tipo da perna é fixo e a nova tentativa não duplica (B3).
/// </summary>
public partial class PosTests
{
    private async Task<Guid> ItemOfAsync(Guid product) => await WithDbAsync(db => db.Products.Where(p => p.Id == product).Select(p => p.ItemId).SingleAsync());

    private static async Task SaveKitAsync(HttpClient owner, Guid product, params (Guid Item, decimal Quantity)[] components)
    {
        var version = (await OkAsync(await owner.GetAsync($"/api/v1/catalog/products/{product}/kit"))).GetProperty("version").GetUInt32();
        await OkAsync(await owner.PutAsJsonAsync($"/api/v1/catalog/products/{product}/kit",
            new { isKit = true, components = components.Select(c => new { itemId = c.Item, quantity = c.Quantity }), version }));
    }

    [Fact]
    public async Task Kit_no_caixa_baixa_pela_composicao_gravada_e_devolucao_parcial_repetida_volta_os_componentes_sem_duplicar()
    {
        var (owner, till) = await TillAsync(true, "pos.return");
        using var device = till.Device;
        var op = Operator(await PinTokenAsync(till.Device, till.OperatorId, OwnPin), till.Device);
        var motor = await ItemOfAsync(await ProductAsync(owner, Unique("Motor "), 300m));
        var controle = await ItemOfAsync(await ProductAsync(owner, Unique("Controle "), 25m));
        await SaveKitAsync(owner, till.ProductId, (motor, 1m), (controle, 2m));

        var now = DateTimeOffset.UtcNow;
        var session = Guid.CreateVersion7();
        var lineId = Guid.CreateVersion7();
        var (saleId, sale) = SaleOf(till, session, now, fixedLineId: lineId);
        var open = Seal(till, PosEventIngestion.CashKind, OpenCash(till, session, now.AddMinutes(-1)), now.AddMinutes(-1));
        var sold = Seal(till, PosEventIngestion.SaleKind, sale, now);
        Outcomes(await OkAsync(await PostEventsAsync(till.Device, new { events = new[] { open, sold } })))[IdOf(sold)].Should().Be("Accepted");

        // M4: a composição já está na linha antes da baixa; trocar o kit agora não muda o que sai.
        (await WithDbAsync(db => db.SaleLines.AsNoTracking().SingleAsync(l => l.Id == lineId))).KitComponents
            .Should().BeEquivalentTo(new[] { new SaleLineKitComponent(motor, 1m), new SaleLineKitComponent(controle, 2m) });
        await SaveKitAsync(owner, till.ProductId, (motor, 3m));
        await DrainOutboxAsync();
        var issued = await WithDbAsync(db => db.StockShortfalls.AsNoTracking().Where(s => s.SourceId == saleId).ToDictionaryAsync(s => s.ItemId, s => s.Quantity));
        issued.Should().BeEquivalentTo(new Dictionary<Guid, decimal> { [motor] = 2m, [controle] = 4m }, "2 kits × composição gravada (sem saldo, tudo vira falta)");

        // Devolução parcial de 1 kit e, depois, do outro (avariado): cada uma volta 1 motor e 2 controles, pela composição gravada.
        var first = (await OkAsync(await op.PostAsJsonAsync(ReturnsPath, ReturnBody(saleId, lineId, 1, "Restock")))).GetProperty("id").GetGuid();
        await OkAsync(await op.PostAsJsonAsync($"{ReturnsPath}/{first}/approve", new { }));
        var second = (await OkAsync(await op.PostAsJsonAsync(ReturnsPath, ReturnBody(saleId, lineId, 1, "Damaged")))).GetProperty("id").GetGuid();
        await OkAsync(await op.PostAsJsonAsync($"{ReturnsPath}/{second}/approve", new { }));
        var moves = await WithDbAsync(db => db.StockMovements.AsNoTracking().Where(m => m.SourceType == StockSources.SaleReturn && (m.SourceId == first || m.SourceId == second)).ToListAsync());
        moves.Where(m => m.SourceId == first).Select(m => (m.ItemId, m.Quantity)).Should().BeEquivalentTo(new[] { (motor, 1m), (controle, 2m) });
        moves.Where(m => m.SourceId == second && m.Quantity > 0).Select(m => (m.ItemId, m.Quantity)).Should().BeEquivalentTo(new[] { (motor, 1m), (controle, 2m) });
        moves.Where(m => m.SourceId == second && m.Quantity < 0).Should().HaveCount(2, "a avaria sai como perda");
        moves.Where(m => m.Quantity > 0).Select(m => m.Type).Should().AllBeEquivalentTo(StockMovementType.Adjustment, "B3: tipo fixo por perna, seja qual for o custo");
        (await WithDbAsync(db => db.Sales.AsNoTracking().SingleAsync(s => s.Id == saleId))).Status.Should().Be(SaleStatus.Returned);

        // B3: a nova tentativa da mesma perna, agora com custo conhecido, devolve o mesmo movimento (a chave inclui o tipo, que não muda).
        var location = moves.First().LocationId;
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var retry = await scope.ServiceProvider.GetRequiredService<IStockMovements>().PostAsync(
                new StockPosting(StockMovementType.Adjustment, motor, location, null, 1m, 50m, StockSources.SaleReturn, first, 100_001));
            retry.IsSuccess.Should().BeTrue();
            retry.Value.Replayed.Should().BeTrue();
            await transaction.CommitAsync();
        }

        (await WithDbAsync(db => db.StockMovements.CountAsync(m => m.SourceType == StockSources.SaleReturn && m.SourceId == first))).Should().Be(2);
    }
}
