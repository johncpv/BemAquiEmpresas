using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Fiscal.Domain;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00k2, integração (<c>OrderSaleReturnTests</c> do plano, no harness dos pedidos do canal): a devolução de venda de pedido pago fora. Registrar não muda nada;
/// "Dar entrada" faz a entrada pelo custo da saída no local escolhido, a perda do que não volta, muda a venda e não move dinheiro; parcial, total, limite, repetida e
/// em paralelo; kit por componente; pedido enviado pelo canal; nota autorizada sem nota nova; a tarefa "Receber a devolução" leva a ela e fecha sozinha, e a
/// reconsulta não devolve nada; IDOR, permissão e local de outra empresa; o relatório do caixa não enxerga; o evento só com ids.
/// </summary>
public partial class ChannelCancellationTests
{
    private sealed record Returning(Paid Paid, Guid OrderId, Guid SaleId, Guid SaleLineId, HttpClient Owner, Guid OwnerId);

    /// <summary>Revisão A1: a devolução é do pedido enviado (o pago e não enviado se cancela); o enviado pelo canal fica em Pago e vale como está.</summary>
    private async Task<Returning> ReturningAsync(ChannelOrderFulfillment fulfillment = ChannelOrderFulfillment.Seller, bool ship = true)
    {
        var p = await PaidAsync(A, fulfillment: fulfillment);
        await DrainAsync(A);
        var order = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        var line = await _h.WithDbAsync(A, db => db.SaleLines.AsNoTracking().Where(l => l.SaleId == order.SaleId).Select(l => l.Id).SingleAsync());
        var (ownerId, owner) = await _h.OwnerAsync(A);
        if (ship && fulfillment == ChannelOrderFulfillment.Seller)
        {
            await ShipAsync(owner, order.Id);
        }

        return new Returning(p, order.Id, order.SaleId!.Value, line, owner, ownerId);
    }

    private static string ReturnsUrl(Guid orderId) => $"/api/v1/sales/orders/{orderId}/returns";

    private static Task<HttpResponseMessage> RegisterAsync(HttpClient client, Guid orderId, Guid saleLineId, decimal quantity) =>
        client.PostAsJsonAsync(ReturnsUrl(orderId), new { lines = new[] { new { saleLineId, quantity } } });

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient client, Guid orderId, Guid returnId, object body) =>
        client.PostAsJsonAsync($"{ReturnsUrl(orderId)}/{returnId}/complete", body);

    private static object Restock(Guid saleLineId, Guid? locationId = null) => new { locationId, lines = new[] { new { saleLineId, restock = true } } };

    private Task<SaleStatus> SaleStatusAsync(Guid saleId) => _h.WithDbAsync(A, db => db.Sales.AsNoTracking().Where(s => s.Id == saleId).Select(s => s.Status).SingleAsync());

    private Task<int> OutboxCountAsync(string type) => _h.WithDbAsync(A, db => db.OutboxMessages.AsNoTracking().CountAsync(m => m.Type.Contains(type)));

    // ---- CA 3, 4, 7, 8, 12 e 2: parcial, repetida, perda, limite; custo e local; nenhum dinheiro; receita reduzida; fora do relatório do caixa.

    [Fact]
    public async Task Devolucao_fora_do_caixa_da_entrada_com_custo_no_local_registra_a_perda_e_nao_mexe_no_dinheiro()
    {
        var r = await ReturningAsync();
        var p = r.Paid;
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(18m);
        var receivables = await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().CountAsync());
        var bank = await _h.WithDbAsync(A, db => db.BankEntries.AsNoTracking().CountAsync());
        var cashReturns = await OutboxCountAsync(nameof(SaleReturned));

        // CA 3: a tela vem com a linha, o que pode voltar e o local do pedido.
        var view = await ChannelOrderHarness.JsonAsync(await r.Owner.GetAsync(ReturnsUrl(r.OrderId)));
        view.GetProperty("available").GetBoolean().Should().BeTrue();
        view.GetProperty("lines")[0].GetProperty("returnable").GetDecimal().Should().Be(2m);
        view.GetProperty("defaultLocationId").GetGuid().Should().Be(p.Location);
        view.GetProperty("refundNotice").GetString().Should().Be(OrderSaleReturnService.RefundNotice);

        // CA 7: registrar não muda nada; a segunda em registro é recusada.
        var first = await ChannelOrderHarness.JsonAsync(await RegisterAsync(r.Owner, r.OrderId, r.SaleLineId, 1m));
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(18m, "nada muda antes de \"Dar entrada\"");
        (await SaleStatusAsync(r.SaleId)).Should().Be(SaleStatus.Completed);
        (await ChannelOrderHarness.JsonAsync(await RegisterAsync(r.Owner, r.OrderId, r.SaleLineId, 1m), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(OrderSaleReturnService.InProgressCode);

        // CA 8: a entrada pelo custo da saída (40), no local do pedido; a venda fica parcialmente devolvida; o próximo passo é "Ver repasses".
        var returnId = first.GetProperty("id").GetGuid();
        var done = await ChannelOrderHarness.JsonAsync(await CompleteAsync(r.Owner, r.OrderId, returnId, Restock(r.SaleLineId)));
        (done.GetProperty("message").GetString(), done.GetProperty("nextStep").GetString()).Should().Be((OrderSaleReturnService.EntryDoneMessage, OrderSaleReturnService.ViewPayoutsStep));
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(19m);
        var entry = await _h.WithDbAsync(A, db => db.StockMovements.AsNoTracking().SingleAsync(m => m.SourceType == StockSources.SaleReturn && m.SourceId == returnId));
        (entry.Type, entry.LocationId, entry.Quantity, entry.UnitCost).Should().Be((StockMovementType.Return, p.Location, 1m, 40m));
        (await SaleStatusAsync(r.SaleId)).Should().Be(SaleStatus.PartiallyReturned);

        // CA 5: confirmar de novo devolve a concluída, sem segunda entrada.
        await ChannelOrderHarness.JsonAsync(await CompleteAsync(r.Owner, r.OrderId, returnId, Restock(r.SaleLineId)));
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(19m);

        // CA 7 e 8: a segunda parcial não volta (avariada): entra e sai como perda; a venda fica devolvida e o resumo diz o efeito.
        var second = await ChannelOrderHarness.JsonAsync(await RegisterAsync(r.Owner, r.OrderId, r.SaleLineId, 1m));
        var lost = await ChannelOrderHarness.JsonAsync(await CompleteAsync(r.Owner, r.OrderId, second.GetProperty("id").GetGuid(),
            new { lines = new[] { new { saleLineId = r.SaleLineId, restock = false, lossReason = "Damaged", note = "Caixa amassada" } } }));
        lost.GetProperty("return").GetProperty("effectSummary").GetString().Should().Contain("1 não volta: avariada");
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(19m, "o que não volta é perda, não entra no disponível");
        (await SaleStatusAsync(r.SaleId)).Should().Be(SaleStatus.Returned);

        // CA 4: acima do limite, 422 com o nome do item.
        var over = await RegisterAsync(r.Owner, r.OrderId, r.SaleLineId, 1m);
        over.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await over.Content.ReadAsStringAsync()).Should().Contain("devolva até 0");

        // CA 12: nenhum título, baixa ou lançamento de caixa; nada da devolução do caixa; a receita da venda cai 300 no dia.
        (await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().CountAsync())).Should().Be(receivables);
        (await _h.WithDbAsync(A, db => db.BankEntries.AsNoTracking().CountAsync())).Should().Be(bank);
        (await OutboxCountAsync(nameof(SaleReturned))).Should().Be(cashReturns, "a devolução do caixa (vale, dinheiro, cartão) não acontece");
        var today = BusinessTime.Today(_h.Clock);
        await using (var scope = await _h.ScopeAsync(A))
        {
            var revenue = await scope.ServiceProvider.GetRequiredService<ISalesRevenue>().RevenueAsync(today, today);
            revenue.Where(l => l.Channel == SaleChannel.Marketplace).Sum(l => l.Returns).Should().BeGreaterThanOrEqualTo(300m);

            // CA 2: o relatório de devoluções do caixa não enxerga a devolução fora do caixa.
            var report = await scope.ServiceProvider.GetRequiredService<SaleReturnReportService>().QueryAsync(new SaleReturnFilter(today, today, null));
            report.Value.Rows.Should().NotContain(row => row.Id == returnId);
        }

        // CA 17: o evento leva só ids e quantidades (nada do comprador).
        var payloads = await _h.WithDbAsync(A, db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains(nameof(OrderSaleReturnCompleted))).Select(m => m.Payload).ToListAsync());
        payloads.Should().Contain(x => x.Contains(returnId.ToString(), StringComparison.Ordinal));
        payloads.Should().OnlyContain(x => !x.Contains("COMPRADOR", StringComparison.OrdinalIgnoreCase));
    }

    // ---- CA 5: em paralelo, uma entrada só.

    [Fact]
    public async Task Duas_confirmacoes_ao_mesmo_tempo_fazem_uma_entrada_so()
    {
        var r = await ReturningAsync();
        var registered = await ChannelOrderHarness.JsonAsync(await RegisterAsync(r.Owner, r.OrderId, r.SaleLineId, 2m));
        var id = registered.GetProperty("id").GetGuid();
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => CompleteAsync(r.Owner, r.OrderId, id, Restock(r.SaleLineId))));
        results.Should().OnlyContain(x => x.StatusCode == HttpStatusCode.OK);
        (await OnHandAsync(A, r.Paid.Item, r.Paid.Location)).Should().Be(20m, "a venda baixou 2 e voltaram 2, uma vez");
        (await _h.WithDbAsync(A, db => db.StockMovements.AsNoTracking().CountAsync(m => m.SourceType == StockSources.SaleReturn && m.SourceId == id))).Should().Be(1);
    }

    // ---- CA 10: pedido enviado pelo canal não tem passo de estoque.

    [Fact]
    public async Task Pedido_enviado_pelo_canal_so_reduz_a_venda()
    {
        var r = await ReturningAsync(ChannelOrderFulfillment.Channel);
        var view = await ChannelOrderHarness.JsonAsync(await r.Owner.GetAsync(ReturnsUrl(r.OrderId)));
        (view.GetProperty("withoutStockMovement").GetBoolean(), view.GetProperty("withoutStockNotice").GetString())
            .Should().Be((true, OrderSaleReturnService.WithoutStockNotice));
        var registered = await ChannelOrderHarness.JsonAsync(await RegisterAsync(r.Owner, r.OrderId, r.SaleLineId, 2m));
        var done = await ChannelOrderHarness.JsonAsync(await CompleteAsync(r.Owner, r.OrderId, registered.GetProperty("id").GetGuid(), new { lines = Array.Empty<object>() }));
        done.GetProperty("message").GetString().Should().Be(OrderSaleReturnService.RegisteredMessage);
        (await OnHandAsync(A, r.Paid.Item, r.Paid.Location)).Should().Be(20m, "nada saiu nem volta ao local da conta");
        (await SaleStatusAsync(r.SaleId)).Should().Be(SaleStatus.Returned);
    }

    // ---- CA 9: kit volta pelos componentes; "não volta" por componente.

    [Fact]
    public async Task Kit_volta_pelos_componentes_e_o_que_nao_volta_e_perda()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (_, motor) = await _h.ProductAsync(A, 10);
        var (_, controle) = await _h.ProductAsync(A, 10);
        var (kit, _) = await _h.ProductAsync(A, 0, 300m);
        var (_, owner) = await _h.OwnerAsync(A);
        var version = (await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/catalog/products/{kit}/kit"))).GetProperty("version").GetUInt32();
        await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync($"/api/v1/catalog/products/{kit}/kit",
            new { isKit = true, components = new[] { new { itemId = motor, quantity = 1m }, new { itemId = controle, quantity = 2m } }, version }));
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, kit);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 300m)]);
        await _h.FetchAsync(A, account, id);
        await DrainAsync(A);
        var location = (await _h.ReadyAsync(A)).Location;
        (await OnHandAsync(A, motor, location), await OnHandAsync(A, controle, location)).Should().Be((9m, 8m));
        var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        var line = await _h.WithDbAsync(A, db => db.SaleLines.AsNoTracking().Where(l => l.SaleId == order.SaleId).Select(l => l.Id).SingleAsync());
        await ShipAsync(owner, order.Id);

        var view = await ChannelOrderHarness.JsonAsync(await owner.GetAsync(ReturnsUrl(order.Id)));
        view.GetProperty("lines")[0].GetProperty("kit").GetArrayLength().Should().Be(2);
        var registered = await ChannelOrderHarness.JsonAsync(await RegisterAsync(owner, order.Id, line, 1m));
        var done = await ChannelOrderHarness.JsonAsync(await CompleteAsync(owner, order.Id, registered.GetProperty("id").GetGuid(), new
        {
            lines = new[]
            {
                new { saleLineId = line, restock = true, components = new[] { new { itemId = controle, restock = false, lossReason = "Incomplete" } } },
            },
        }));
        (await OnHandAsync(A, motor, location), await OnHandAsync(A, controle, location)).Should().Be((10m, 8m), "o motor volta; os 2 controles entram e saem como perda");

        // Revisão M1: o resumo é por componente, a linha conta como "volta" e o custo devolvido (margem) é só o do motor.
        var summary = done.GetProperty("return").GetProperty("effectSummary").GetString();
        summary.Should().StartWith("1 unidade volta ao estoque do").And.Contain("2 não voltam: incompleta.");
        var returned = await _h.WithDbAsync(A, db => db.SaleReturnLines.AsNoTracking().SingleAsync(l => l.SaleLineId == line));
        returned.Destination.Should().Be(BemAqui.Sales.Domain.ReturnDestination.Restock);
        var motorCost = await _h.WithDbAsync(A, db => db.SaleStockPostings.AsNoTracking().Where(x => x.SaleId == order.SaleId && x.ItemId == motor).Select(x => x.UnitCost).SingleAsync());
        returned.RestockedCost.Should().Be(Math.Round(motorCost ?? 0m, 2));
    }

    // ---- CA 13: venda com nota autorizada: o passo da nota aparece e nenhuma nota nasce.

    [Fact]
    public async Task Venda_com_nota_mostra_o_passo_da_nota_e_nao_emite_nada()
    {
        var r = await ReturningAsync();
        await InvoiceAsync(A, r.OrderId, OutgoingInvoiceStatus.Authorized, _h.Clock.GetUtcNow());
        var invoices = await _h.WithDbAsync(A, db => db.OutgoingInvoices.AsNoTracking().CountAsync());
        var view = await ChannelOrderHarness.JsonAsync(await r.Owner.GetAsync(ReturnsUrl(r.OrderId)));
        (view.GetProperty("invoice").GetProperty("required").GetBoolean(), view.GetProperty("invoice").GetProperty("status").GetString()).Should().Be((true, "Waiting"));
        var registered = await ChannelOrderHarness.JsonAsync(await RegisterAsync(r.Owner, r.OrderId, r.SaleLineId, 1m));
        var done = await ChannelOrderHarness.JsonAsync(await CompleteAsync(r.Owner, r.OrderId, registered.GetProperty("id").GetGuid(), Restock(r.SaleLineId)));
        done.GetProperty("nextStep").GetString().Should().Be(OrderSaleReturnService.IssueInvoiceStep);
        (await _h.WithDbAsync(A, db => db.OutgoingInvoices.AsNoTracking().CountAsync())).Should().Be(invoices, "esta história não emite nota");
    }

    // ---- CA 14 e 15: a tarefa leva à devolução e fecha sozinha; a reconsulta não devolve nada.

    [Fact]
    public async Task Tarefa_receber_a_devolucao_leva_a_registrar_e_fecha_quando_a_devolucao_e_concluida()
    {
        var r = await ReturningAsync();
        var p = r.Paid;
        p.Script.Orders[p.Id] = p.Script.Orders[p.Id] with
        {
            Incidents = [new(ChannelIncidentKinds.Return, "D" + ChannelOrderHarness.Number(), "Closed", "delivered", 150m, _h.Clock.GetUtcNow().AddHours(-1), _h.Clock.GetUtcNow(), ReturnApproved: true)],
        };
        await _h.FetchAsync(A, p.Account, p.Id);
        await _h.FetchAsync(A, p.Account, p.Id);
        await DrainAsync(A);

        // CA 15: o canal já diz que a mercadoria voltou; nada acontece sozinho.
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(18m);
        (await SaleStatusAsync(r.SaleId)).Should().Be(SaleStatus.Completed);
        var mirror = (await _h.MirrorAsync(A, p.Account, p.Id))!;
        var row = (await ChannelOrderHarness.JsonAsync(await r.Owner.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}/incidents"))).GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("kind").GetString() == ChannelIncidentKinds.Return);
        Actions(row).Should().StartWith(["register_return", "mark_received"]);

        // CA 14: concluída a devolução, a tarefa fecha com quem e quando.
        var registered = await ChannelOrderHarness.JsonAsync(await RegisterAsync(r.Owner, r.OrderId, r.SaleLineId, 2m));
        await ChannelOrderHarness.JsonAsync(await CompleteAsync(r.Owner, r.OrderId, registered.GetProperty("id").GetGuid(), Restock(r.SaleLineId)));
        await DrainAsync(A);
        var incident = await _h.WithDbAsync(A, db => db.ChannelOrderIncidents.AsNoTracking().SingleAsync(i => i.ChannelOrderId == mirror.Id && i.Kind == ChannelIncidentKinds.Return));
        (incident.TaskDoneBy, incident.TaskDoneAt is not null).Should().Be(((Guid?)r.OwnerId, true));
    }

    // ---- CA 6 e 16: venda cancelada, IDOR, permissão e local de outra empresa.

    [Fact]
    public async Task Rotas_da_devolucao_recusam_outra_empresa_sem_permissao_local_alheio_e_venda_cancelada()
    {
        var r = await ReturningAsync();
        var registered = await ChannelOrderHarness.JsonAsync(await RegisterAsync(r.Owner, r.OrderId, r.SaleLineId, 1m));
        var returnId = registered.GetProperty("id").GetGuid();

        // Outra empresa: os mesmos ids respondem 404, como o inexistente.
        var (otherLocation, _, ownerB) = await _h.ReadyAsync(B);
        (await ownerB.GetAsync(ReturnsUrl(r.OrderId))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await RegisterAsync(ownerB, r.OrderId, r.SaleLineId, 1m)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CompleteAsync(ownerB, r.OrderId, returnId, Restock(r.SaleLineId))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CompleteAsync(r.Owner, r.OrderId, Guid.CreateVersion7(), Restock(r.SaleLineId))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Local de outra empresa: 404, e nada muda.
        (await CompleteAsync(r.Owner, r.OrderId, returnId, Restock(r.SaleLineId, otherLocation))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await OnHandAsync(A, r.Paid.Item, r.Paid.Location)).Should().Be(18m);

        // Só ver: registrar e concluir são 403.
        var viewer = await _h.UserAsync(A, "sales.view");
        (await viewer.GetAsync(ReturnsUrl(r.OrderId))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await CompleteAsync(viewer, r.OrderId, returnId, Restock(r.SaleLineId))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await r.Owner.PostAsync($"{ReturnsUrl(r.OrderId)}/{returnId}/discard", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        // Revisão A1: pedido pago e ainda não enviado: 409, a venda se desfaz pelo cancelamento.
        var paid = await ReturningAsync(ship: false);
        var notShipped = await ChannelOrderHarness.JsonAsync(await RegisterAsync(paid.Owner, paid.OrderId, paid.SaleLineId, 1m), HttpStatusCode.Conflict);
        (notShipped.GetProperty("code").GetString(), notShipped.GetProperty("detail").GetString())
            .Should().Be((OrderSaleReturnService.NotAvailableCode, OrderSaleReturnService.NotShippedMessage));
        (await ChannelOrderHarness.JsonAsync(await paid.Owner.GetAsync(ReturnsUrl(paid.OrderId)))).GetProperty("available").GetBoolean().Should().BeFalse();

        // Venda cancelada (cancelada no canal, antes do envio): 409 com o texto da história.
        CancelInChannel(paid.Paid, ChannelCancelOrigin.Channel);
        await _h.FetchAsync(A, paid.Paid.Account, paid.Paid.Id);
        await DrainAsync(A);
        var refused = await ChannelOrderHarness.JsonAsync(await RegisterAsync(paid.Owner, paid.OrderId, paid.SaleLineId, 1m), HttpStatusCode.Conflict);
        (refused.GetProperty("code").GetString(), refused.GetProperty("detail").GetString())
            .Should().Be((OrderSaleReturnService.NotAvailableCode, OrderSaleReturnService.CancelledMessage));
    }
}
