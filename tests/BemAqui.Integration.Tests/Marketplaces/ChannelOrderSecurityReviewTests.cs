using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00j2, revisão de segurança do PR #435 (integração com Testcontainers e o conector de teste; nenhum canal real): o pedido do carrinho cancelado antes e
/// depois do pedido de venda (A1), as tarifas do carrinho por pedido (M1), o carrinho misto (M2), as pendências que pedem ação e fecham com o pedido de venda
/// cancelado (M3) e a reserva do espelho liberada na recusa e na varredura (M4).
/// </summary>
public class ChannelOrderSecurityReviewTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private static string Key(string seller, string id) => ChannelOrderHarness.Channel + ":" + seller + ":" + id;

    private Task<int> LinesAsync(Guid salesOrderId) => _h.WithDbAsync(A, db => db.SalesOrderLines.AsNoTracking().CountAsync(l => l.OrderId == salesOrderId));

    private async Task FollowUpAsync(Func<ChannelOrderFollowUp, Task> action)
    {
        await using var scope = await _h.ScopeAsync(A);
        await action(scope.ServiceProvider.GetRequiredService<ChannelOrderFollowUp>());
    }

    private static async Task<JsonElement> PendingAsync(HttpClient client, Guid orderId, string kind)
    {
        var page = await ChannelOrderHarness.JsonAsync(await client.GetAsync($"/api/v1/marketplaces/pendings?channelOrderId={orderId}"));
        return page.GetProperty("items").EnumerateArray().Single(p => p.GetProperty("kind").GetString() == kind);
    }

    // ---- A1 e M3: o pedido cancelado antes da importação sai das linhas e dos valores; cancelado depois, abre "Cancelamento parcial no canal" (MKT-00k1 CA 11) sem editar o pedido de venda,
    // a pendência pede ação (não aceita "visto") e fecha quando o pedido de venda é cancelado.

    [Fact]
    public async Task Pedido_do_carrinho_cancelado_antes_sai_do_pedido_de_venda_e_depois_abre_cancelamento_parcial_sem_editar()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 30);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var cart = "C" + ChannelOrderHarness.Number();
        var ids = Enumerable.Range(0, 3).Select(_ => ChannelOrderHarness.Number()).ToList();
        foreach (var id in ids)
        {
            // Não pago: o pedido de venda fica aberto e pode ser cancelado no Vendas.
            script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], ChannelOrderStatus.PendingPayment, cartId: cart) with { CartMembers = ids };
        }

        script.Orders[ids[2]] = script.Orders[ids[2]] with { Status = ChannelOrderStatus.Cancelled };
        await _h.FetchAsync(A, account, ids[0]);

        var mirror = (await _h.MirrorAsync(A, account, cart))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported);
        mirror.Members.Single(m => m.ExternalId == ids[2]).Status.Should().Be(ChannelOrderStatus.Cancelled);
        var order = (await _h.SalesOrderAsync(A, Key(seller, cart)))!;
        (await LinesAsync(order.Id)).Should().Be(2, "o pedido cancelado antes da importação não entra");
        order.Total.Should().Be(200m);
        var hashBefore = mirror.RawHash;

        // Depois do pedido de venda: o segundo pedido é cancelado no canal.
        script.Orders[ids[1]] = script.Orders[ids[1]] with { Status = ChannelOrderStatus.Cancelled };
        await _h.FetchAsync(A, account, ids[0]);

        var after = (await _h.MirrorAsync(A, account, cart))!;
        after.RawHash.Should().NotBe(hashBefore, "a situação de cada pedido do carrinho entra no hash");
        after.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.PartialCancellation);
        var partial = after.Pendings.Single(p => p.Kind == ChannelOrderPendingKinds.PartialCancellation && p.ResolvedAt is null);
        partial.Detail.Should().Contain(ids[1]);
        partial.Amount.Should().Be(100m, "o valor do pedido cancelado do carrinho");
        (await _h.WithDbAsync(A, db => db.ChannelOrderIncidents.AsNoTracking().CountAsync(i => i.ChannelOrderId == mirror.Id && i.Kind == ChannelIncidentKinds.PartialCancellation)))
            .Should().Be(1, "vira ocorrência com o valor");
        (await LinesAsync(order.Id)).Should().Be(2, "o pedido de venda não é editado");
        (await _h.SalesOrderAsync(A, Key(seller, cart)))!.Total.Should().Be(200m);
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().AnyAsync(e => e.AccountId == account && e.Kind == HealthKinds.OrderCancelledInChannel
            && e.Reference == cart && e.Severity == HealthSeverity.Critical && e.ResolvedAt == null))).Should().BeTrue();

        // M3: pede ação; "Marcar como visto" não fecha.
        var (_, owner) = await _h.OwnerAsync(A);
        var pending = await PendingAsync(owner, mirror.Id, ChannelOrderPendingKinds.PartialCancellation);
        pending.GetProperty("actions").EnumerateArray().Select(a => a.GetString()).Should().Equal("view_incidents", "view_order");
        var seen = await owner.PostAsync($"/api/v1/marketplaces/pendings/{pending.GetProperty("id").GetGuid()}/seen", null);
        seen.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await seen.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("pending_needs_action");

        // Cancelado o pedido de venda, a varredura fecha a pendência. A tela do Vendas recusa cancelar pedido de canal (o cancelamento vem do canal, MKT-00k1):
        // aqui a situação é gravada direto, como o fluxo do canal fará.
        var current = (await _h.SalesOrderAsync(A, Key(seller, cart)))!;
        var refused = await owner.PostAsJsonAsync($"/api/v1/sales/orders/{current.Id}/cancel", new { reason = "Cancelado no canal", version = current.Version });
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, "pedido de canal só é cancelado pelo canal");
        await FollowUpAsync(f => f.SettleCancelledSalesAsync());
        (await _h.MirrorAsync(A, account, cart))!.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.PartialCancellation, "o pedido de venda segue aberto");
        await _h.WithDbAsync(A, db => db.SalesOrders.Where(o => o.Id == current.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, BemAqui.Sales.Contracts.SalesOrderStatus.Cancelled)));
        await FollowUpAsync(f => f.SettleCancelledSalesAsync());
        (await _h.MirrorAsync(A, account, cart))!.OpenPendingKinds().Should().NotContain(ChannelOrderPendingKinds.PartialCancellation);
    }

    // ---- M1: as tarifas do carrinho são lidas por pedido e somadas; duas comissões não viram "tarifa repetida".

    [Fact]
    public async Task Tarifas_do_carrinho_sao_lidas_por_pedido_e_o_titulo_sai_pelo_liquido_do_carrinho()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 30);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var cart = "C" + ChannelOrderHarness.Number();
        var ids = Enumerable.Range(0, 2).Select(_ => ChannelOrderHarness.Number()).ToList();
        var payout = BusinessTime.Today(_h.Clock);
        foreach (var (id, commission, days) in new[] { (ids[0], 12m, 5), (ids[1], 18m, 9) })
        {
            script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], cartId: cart) with { CartMembers = ids };
            script.Fees[id] = new ChannelFeesData("BRL", 100m,
                [new ChannelFeeData(ChannelFeeKinds.Commission, commission, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource)], payout.AddDays(days));
        }

        await _h.FetchAsync(A, account, ids[0]);

        var mirror = (await _h.MirrorAsync(A, account, cart))!;
        (mirror.FeesState, mirror.FeesExpected, mirror.GrossExpected, mirror.ExpectedPayoutDate)
            .Should().Be((ChannelOrderFeesState.Informed, (decimal?)30m, (decimal?)200m, (DateOnly?)payout.AddDays(9)), "a tarifa de cada pedido, somadas; o repasse mais tardio");
        var fees = await _h.WithDbAsync(A, db => db.ChannelOrderFees.AsNoTracking().Where(f => f.ChannelOrderId == mirror.Id).ToListAsync());
        fees.Select(f => (f.ExternalRef, f.Amount)).Should().BeEquivalentTo([(ids[0] + ":" + ChannelFeeKinds.Commission, 12m), (ids[1] + ":" + ChannelFeeKinds.Commission, 18m)]);
        var order = (await _h.SalesOrderAsync(A, Key(seller, cart)))!;
        var receivable = await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking()
            .SingleAsync(r => r.Origin == BemAqui.SharedKernel.DocumentOrigin.MarketplaceOrder && r.OriginId == order.Id));
        (receivable.GrossAmount, receivable.ExpectedFee, receivable.Amount).Should().Be(((decimal?)200m, (decimal?)30m, 170m));
    }

    // ---- M2: carrinho misto (parte do centro do canal, parte do vendedor) fica no espelho com a pendência clara; nunca decide por um deles.

    [Fact]
    public async Task Carrinho_misto_fica_no_espelho_com_a_pendencia_e_sem_reserva()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, item) = await _h.ProductAsync(A, 10);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var cart = "C" + ChannelOrderHarness.Number();
        var ids = Enumerable.Range(0, 2).Select(_ => ChannelOrderHarness.Number()).ToList();
        script.Orders[ids[0]] = _h.Order(ids[0], seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], cartId: cart) with { CartMembers = ids };
        script.Orders[ids[1]] = _h.Order(ids[1], seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], cartId: cart, fulfillment: ChannelOrderFulfillment.Channel)
            with { CartMembers = ids };

        await _h.FetchAsync(A, account, ids[1]);

        var mirror = (await _h.MirrorAsync(A, account, cart))!;
        (mirror.ImportState, mirror.SalesOrderId, mirror.Fulfillment, mirror.MirrorReservedAt)
            .Should().Be((ChannelOrderImportState.MirrorOnly, (Guid?)null, ChannelOrderFulfillment.Mixed, (DateTimeOffset?)null));
        mirror.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.MixedFulfillment);
        (await _h.SalesOrderAsync(A, Key(seller, cart))).Should().BeNull();
        (await _h.MirrorReservedAsync(A, mirror.Id, item)).Should().Be(0m);
        var (_, owner) = await _h.OwnerAsync(A);
        (await PendingAsync(owner, mirror.Id, ChannelOrderPendingKinds.MixedFulfillment)).GetProperty("actions").EnumerateArray().Select(a => a.GetString())
            .Should().Equal("new_sales_order", "view_order");
    }

    // ---- M4: a recusa depois de "Aguardando vínculo" libera a reserva do espelho na mesma transação; a varredura libera quando a importação é desligada.

    [Fact]
    public async Task Recusa_depois_de_aguardando_vinculo_e_importacao_desligada_liberam_a_reserva_do_espelho()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (location, _, _) = await _h.ReadyAsync(A);
        var (product, item) = await _h.ProductAsync(A, 10);
        var linked = "L" + ChannelOrderHarness.Number();
        var unlinked = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, linked, product);
        await _h.WithDbAsync(A, async db =>
        {
            db.Listings.Add(Listing.Create(account, new ListingSnapshot(unlinked, "Cadeira sem vínculo", null, null, ListingStatus.Active, ListingFulfillment.Seller, false, 50m, 5m,
                null, null, []), "h", false, _h.Clock.GetUtcNow()));
            return await db.SaveChangesAsync();
        });
        var reservedBefore = await _h.ReservedAsync(A, item, location);
        var rejected = ChannelOrderHarness.Number();
        var stranded = ChannelOrderHarness.Number();
        foreach (var id in new[] { rejected, stranded })
        {
            script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(linked, 2m, 100m), ChannelOrderHarness.Line(unlinked, 1m, 50m)], ChannelOrderStatus.PendingPayment);
            await _h.FetchAsync(A, account, id);
        }

        var first = (await _h.MirrorAsync(A, account, rejected))!;
        var second = (await _h.MirrorAsync(A, account, stranded))!;
        (await _h.MirrorReservedAsync(A, first.Id, item)).Should().Be(2m);
        (await _h.MirrorReservedAsync(A, second.Id, item)).Should().Be(2m);
        first.MirrorReservedAt.Should().NotBeNull();

        // A releitura recusada (moeda fora do real): o espelho fica "Recusado" e a reserva sai junto.
        script.Orders[rejected] = script.Orders[rejected] with { Currency = "USD" };
        await _h.FetchAsync(A, account, rejected);
        var afterReject = (await _h.MirrorAsync(A, account, rejected))!;
        afterReject.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.InputRejected);
        afterReject.MirrorReservedAt.Should().BeNull();
        (await _h.MirrorReservedAsync(A, first.Id, item)).Should().Be(0m, "a recusa libera a reserva do espelho");

        // Importação desligada: a varredura libera a reserva que ficou.
        await _h.WithDbAsync(A, async db =>
        {
            var row = await db.ChannelAccounts.SingleAsync(a => a.Id == account);
            row.SetImportOrders(false, Guid.NewGuid(), _h.Clock.GetUtcNow()).IsSuccess.Should().BeTrue();
            return await db.SaveChangesAsync();
        });
        await FollowUpAsync(f => f.ReleaseStrandedAsync());
        (await _h.MirrorReservedAsync(A, second.Id, item)).Should().Be(0m, "a varredura libera a reserva do espelho parado");
        (await _h.MirrorAsync(A, account, stranded))!.MirrorReservedAt.Should().BeNull();
        (await _h.ReservedAsync(A, item, location)).Should().Be(reservedBefore, "nenhuma reserva do espelho ficou presa");
    }
}
