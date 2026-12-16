using System.Net;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Inventory;

/// <summary>
/// Correções da revisão do deadlock de 16/12/2026 (M1): o lançamento manual numerava a MOV antes de travar o item. Cada teste aquece o host da
/// classe com um lançamento igual em outro item antes da corrida: o primeiro request de um host novo monta as rotas e leva segundos.
/// </summary>
public partial class StockTests
{
    [Fact]
    public async Task Entrada_manual_espera_o_recebimento_do_mesmo_item_sem_deadlock()
    {
        var (_, warehouse) = await ActorAsync("warehouse");
        var (item, location) = (await ItemAsync(), await LocationAsync());
        await OkAsync(await warehouse.SendAsync(Command($"{Base}/manual-postings", Manual("Receipt", await ItemAsync(), location, 1m, 10m))), HttpStatusCode.Created);

        var response = await ItemLockRace.ReceiveWhileBlockedAsync(ScopeAsync, item, location, 2m, 10m,
            () => warehouse.SendAsync(Command($"{Base}/manual-postings", Manual("Receipt", item, location, 3m, 10m))));

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        (await StateAsync(item, location)).Should().Be((5m, 10m));
    }

    [Fact]
    public async Task Saldo_inicial_espera_o_recebimento_do_mesmo_item_sem_deadlock()
    {
        var (_, warehouse) = await ActorAsync("warehouse");
        var (item, other, location) = (await ItemAsync(), await ItemAsync(), await LocationAsync());
        var opening = await LocationAsync();
        object Line(Guid id) => new { itemId = id, locationId = opening, quantity = 4m, unitId = (Guid?)null, unitCost = 10m, lotNumber = (string?)null };
        await OkAsync(await warehouse.SendAsync(Command($"{Base}/opening-balances/batch", new { cutoffDate = Iso(Today), lines = new[] { Line(await ItemAsync()) } })), HttpStatusCode.Created);

        var response = await ItemLockRace.ReceiveWhileBlockedAsync(ScopeAsync, item, location, 2m, 10m,
            () => warehouse.SendAsync(Command($"{Base}/opening-balances/batch", new { cutoffDate = Iso(Today), lines = new[] { Line(other), Line(item) } })));

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        (await StateAsync(item, opening)).OnHand.Should().Be(4m);
        (await StateAsync(item, location)).OnHand.Should().Be(2m);
    }
}
