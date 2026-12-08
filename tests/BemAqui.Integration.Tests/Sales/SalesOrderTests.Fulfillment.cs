using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Finance.BillingSlipFixture;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>
/// VND-02b-1, integração: separar (sem estoque), enviar e entregar; entrega no balcão; separar duplo (<c>xmin</c>); cancelamento no separado com estorno,
/// devolução no título e estoque de volta; enviado recusa; a venda do pedido recusa o cancelamento direto; o caminho de sistema do canal; a lista de
/// separação sem dado pessoal; o evento sem rastreio e a tradução para os avisos.
/// </summary>
public sealed partial class SalesOrderTests
{
    private const string Tracking = "TRK123456789BR";

    private static async Task<JsonElement> PickAsync(HttpClient client, JsonElement order) =>
        await Ok(await client.PostAsJsonAsync($"{Orders}/{Id(order)}/pick", new { version = Version(order) }));

    /// <summary>Pedido pago à mão (dinheiro), com a baixa da venda já feita.</summary>
    private async Task<JsonElement> PaidAsync(Setup s, Guid product, decimal quantity)
    {
        var open = await Ok(await ConfirmAsync(s.Owner, await DraftAsync(s, product, quantity)));
        var paid = await Ok(await s.Owner.SendAsync(Post($"{Orders}/{Id(open)}/payments", new { paymentMethodId = s.Cash, version = Version(open) })));
        await DrainAsync();
        return await Ok(await s.Owner.GetAsync($"{Orders}/{Id(paid)}"));
    }

    private Task<int> MovementsAsync(Guid item) => fixture.QueryAsync(db => db.StockMovements.CountAsync(m => m.ItemId == item));

    [Fact]
    public async Task Separar_enviar_e_entregar_sem_mexer_no_estoque_e_sem_rastreio_no_evento()
    {
        var s = await SetupAsync();
        var (product, item) = await ProductAsync(s.Location, 5);
        var paid = await PaidAsync(s, product, 2);
        paid.GetProperty("nextStep").GetString().Should().Be("Pick");
        paid.GetProperty("fulfillment").GetProperty("canPick").GetBoolean().Should().BeTrue();
        (await OnHandAsync(item, s.Location)).Should().Be(3m);
        var movements = await MovementsAsync(item);

        // CA 3: a lista de separação sai em PDF e o modelo não tem nenhum dado do cliente.
        var pdf = await s.Owner.GetAsync($"{Orders}/{Id(paid)}/picking-list.pdf");
        pdf.StatusCode.Should().Be(HttpStatusCode.OK, await pdf.Content.ReadAsStringAsync());
        pdf.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        (await s.Owner.GetAsync($"{Orders}/{Guid.NewGuid()}/picking-list.pdf")).StatusCode.Should().Be(HttpStatusCode.NotFound, "outro tenant ou inexistente: 404 igual");
        await using (var scope = await fixture.ScopeAsync())
        {
            var model = (await scope.ServiceProvider.GetRequiredService<SalesOrderPickingListService>().ModelAsync(Id(paid))).Value;
            model.OrderNumber.Should().Be(paid.GetProperty("number").GetString());
            model.Location.Should().Be("Loja pedidos");
            model.Lines.Should().ContainSingle().Which.Quantity.Should().Be(2m);
            typeof(PickingListModel).GetProperties().Select(p => p.Name.ToLowerInvariant())
                .Should().NotContain(n => n.Contains("customer") || n.Contains("document") || n.Contains("phone") || n.Contains("address") || n.Contains("party"));
            JsonSerializer.Serialize(model).Should().NotContain(paid.GetProperty("customerName").GetString()!);
        }

        // CA 1: separar não grava movimento de estoque.
        var picked = await PickAsync(s.Owner, paid);
        picked.GetProperty("status").GetString().Should().Be("Picked");
        picked.GetProperty("nextStep").GetString().Should().Be("IssueInvoice", "VND-02b-2: separado vai para Para emitir nota");
        picked.GetProperty("fulfillment").GetProperty("pickedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        await DrainAsync();
        (await MovementsAsync(item)).Should().Be(movements, "a baixa foi na venda");
        (await OnHandAsync(item, s.Location)).Should().Be(3m);

        // CA 6 e 9: envio com rastreio; o rastreio fica no pedido (sales.view) e fora do evento.
        var counter = await s.Owner.PostAsJsonAsync($"{Orders}/{Id(picked)}/ship", new { version = Version(picked), shippingMethod = "CounterPickup" });
        (await Ok(counter, HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString().Should().Contain("Entregar no balcão");
        var shipped = await Ok(await s.Owner.PostAsJsonAsync($"{Orders}/{Id(picked)}/ship",
            new { version = Version(picked), shippingMethod = "Carrier", trackingCode = Tracking, withoutInvoiceReason = "Nota sai na semana que vem" }));
        shipped.GetProperty("status").GetString().Should().Be("Shipped");
        shipped.GetProperty("fulfillment").GetProperty("trackingCode").GetString().Should().Be(Tracking);
        shipped.GetProperty("fulfillment").GetProperty("withoutInvoiceReason").GetString().Should().Be("Nota sai na semana que vem");
        var payloads = await fixture.QueryAsync(db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains("OrderShipped") || m.Type.Contains("OrderPicked"))
            .Select(m => m.Payload).ToListAsync());
        payloads.Where(p => p.Contains(Id(paid).ToString(), StringComparison.Ordinal)).Should().HaveCount(2);
        payloads.Should().NotContain(p => p.Contains(Tracking, StringComparison.Ordinal), "CA 9: rastreio fora do evento");

        // CA 6: confirmar entrega; CA 11: enviado ou entregue não cancela.
        var delivered = await Ok(await s.Owner.PostAsJsonAsync($"{Orders}/{Id(shipped)}/deliver", new { version = Version(shipped) }));
        delivered.GetProperty("status").GetString().Should().Be("Delivered");
        delivered.GetProperty("timeline").EnumerateArray().Select(t => t.GetProperty("action").GetString()).Should().ContainInOrder("pick", "ship", "deliver");
        var refused = await s.Owner.PostAsJsonAsync($"{Orders}/{Id(delivered)}/cancel", new { reason = "Cliente desistiu", version = Version(delivered), refundedOutside = true });
        var problem = await Ok(refused, HttpStatusCode.Conflict);
        problem.GetProperty("detail").GetString().Should().Be("Este pedido já foi enviado: faça a devolução.");
        (await OrderAsync(Id(paid))).Status.Should().Be(SalesOrderStatus.Delivered);
        await DrainAsync();

        // CA 14 e 15: a tradução vai ao catálogo (sales.view), só com os campos permitidos e sem rastreio.
        // A1 (LGPD): pedido do balcão não tem aplicativo dono e não gera aviso; com dono, o aviso leva o OwnerAppId do aplicativo que criou o pedido.
        var captured = new CapturingPublisher();
        var appId = Guid.CreateVersion7();
        await using (var scope = await fixture.ScopeAsync())
        {
            var webhooks = new SalesOrderWebhooks(scope.ServiceProvider.GetRequiredService<ISalesDb>(), captured);
            var backoffice = await OrderAsync(Id(paid));
            await webhooks.HandleAsync(new OrderPicked(backoffice.Id, backoffice.Number, backoffice.Origin, null, null, SalesOrderStatus.Picked, backoffice.Total, DateTimeOffset.UtcNow), CancellationToken.None);
            captured.Messages.Should().BeEmpty("sem aplicativo dono, falha fechada");
            await scope.ServiceProvider.GetRequiredService<ISalesDb>().SalesOrders.Where(o => o.Id == backoffice.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.SourceAppId, appId));
            var order = await OrderAsync(Id(paid));
            var at = DateTimeOffset.UtcNow;
            await webhooks.HandleAsync(new OrderPicked(order.Id, order.Number, order.Origin, null, null, SalesOrderStatus.Picked, order.Total, at), CancellationToken.None);
            await webhooks.HandleAsync(new OrderShipped(order.Id, order.Number, order.Origin, null, null, SalesOrderStatus.Shipped, order.Total, at, SalesOrderShippingMethod.Carrier),
                CancellationToken.None);
            await webhooks.HandleAsync(new OrderDelivered(order.Id, order.Number, order.Origin, null, null, SalesOrderStatus.Delivered, order.Total, at, SalesOrderShippingMethod.Carrier),
                CancellationToken.None);
        }

        captured.Messages.Select(m => m.Type).Should().Equal("sales_order.picked", "sales_order.shipped", "sales_order.delivered");
        foreach (var message in captured.Messages)
        {
            var definition = BemAqui.BuildingBlocks.Webhooks.OutboundWebhookCatalog.Find(message.Type)!;
            definition.Scope.Should().Be("sales.view");
            message.Data.Keys.Should().BeSubsetOf(definition.Fields);
            JsonSerializer.Serialize(message.Data).Should().NotContain(Tracking);
        }

        captured.Messages[1].Data["status"].Should().Be("shipped");
        captured.Messages.Should().OnlyContain(m => m.OwnerAppId == appId);
    }

    [Fact]
    public async Task Entrega_no_balcao_e_separar_duplo_so_um_passa()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 4);

        // CA 4: dois "Separar" ao mesmo tempo, na mesma versão: só um passa; o outro recebe a transição inválida.
        var paid = await PaidAsync(s, product, 1);
        var body = new { version = Version(paid) };
        var results = await Task.WhenAll(s.Owner.PostAsJsonAsync($"{Orders}/{Id(paid)}/pick", body), s.Owner.PostAsJsonAsync($"{Orders}/{Id(paid)}/pick", body));
        results.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        var loser = await Ok(results.Single(r => r.StatusCode != HttpStatusCode.OK), HttpStatusCode.Conflict);
        loser.GetProperty("code").GetString().Should().Be(SalesOrderService.TransitionCode);
        loser.GetProperty("detail").GetString().Should().Be("Este pedido está separado e não pode ser separado.");
        (await fixture.QueryAsync(db => db.SalesOrderTransitions.CountAsync(t => t.OrderId == Id(paid) && t.Action == "pick"))).Should().Be(1);

        // CA 7: entregar no balcão leva do separado direto ao entregue.
        var picked = await Ok(await s.Owner.GetAsync($"{Orders}/{Id(paid)}"));
        var delivered = await Ok(await s.Owner.PostAsJsonAsync($"{Orders}/{Id(picked)}/deliver", new { version = Version(picked), atCounter = true, withoutInvoiceReason = "Cliente retirou sem nota" }));
        delivered.GetProperty("status").GetString().Should().Be("Delivered");
        delivered.GetProperty("fulfillment").GetProperty("shippingMethod").GetString().Should().Be("CounterPickup");
        await DrainAsync();
        (await fixture.QueryAsync(db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains("OrderDelivered")).ToListAsync())).Count(m => m.Payload.Contains(Id(paid).ToString(), StringComparison.Ordinal)).Should().Be(1);

        // Confirmar entrega fora da máquina (pago sem separar).
        var other = await PaidAsync(s, product, 1);
        var wrong = await s.Owner.PostAsJsonAsync($"{Orders}/{Id(other)}/deliver", new { version = Version(other) });
        (await Ok(wrong, HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(SalesOrderService.TransitionCode);
    }

    [Fact]
    public async Task Falta_na_baixa_da_venda_bloqueia_o_separar()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 3);
        var paid = await PaidAsync(s, product, 2);
        var saleId = paid.GetProperty("saleId").GetGuid();
        await fixture.QueryAsync(db => db.SaleStockPostings.Where(p => p.SaleId == saleId).ExecuteUpdateAsync(u => u.SetProperty(p => p.ShortfallQuantity, 1m)));

        // CA 2: a linha mostra a falta e "Separado" fica bloqueado com o motivo.
        var detail = await Ok(await s.Owner.GetAsync($"{Orders}/{Id(paid)}"));
        detail.GetProperty("lines")[0].GetProperty("shortage").GetDecimal().Should().Be(1m);
        detail.GetProperty("problems").EnumerateArray().Select(p => p.GetString()).Should().Contain("PickShortage");
        detail.GetProperty("fulfillment").GetProperty("canPick").GetBoolean().Should().BeFalse();
        detail.GetProperty("fulfillment").GetProperty("pickBlockedReason").GetString().Should().Contain("prioridade na próxima entrada");
        var refused = await s.Owner.PostAsJsonAsync($"{Orders}/{Id(detail)}/pick", new { version = Version(detail) });
        (await Ok(refused, HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(SalesOrderService.PickShortageCode);
        (await OrderAsync(Id(paid))).Status.Should().Be(SalesOrderStatus.Paid);
    }

    [Fact]
    public async Task Cancelar_separado_exige_aprovacao_estorna_venda_devolve_no_titulo_e_estoque_volta()
    {
        var s = await SetupAsync();
        var (product, item) = await ProductAsync(s.Location, 5);
        var (order, charge) = await ChargedAsync(s, product, 2);
        charge.Pay(200m, Today);
        await ReconcileAsync();
        await DrainAsync();
        var paid = await Ok(await s.Owner.GetAsync($"{Orders}/{Id(order)}"));
        paid.GetProperty("status").GetString().Should().Be("Paid");
        var picked = await PickAsync(s.Owner, paid);
        (await OnHandAsync(item, s.Location)).Should().Be(3m);

        // CA 10: sem sales.approve, 403; sem "Já devolvi", 422.
        var (_, seller) = await fixture.ActorAsync(owner: false, "sales.view", "sales.create", "sales.edit");
        var forbidden = await seller.PostAsJsonAsync($"{Orders}/{Id(picked)}/cancel", new { reason = "Cliente desistiu", version = Version(picked), refundedOutside = true });
        (await Ok(forbidden, HttpStatusCode.Forbidden)).GetProperty("code").GetString().Should().Be("forbidden");
        var missing = await s.Owner.PostAsJsonAsync($"{Orders}/{Id(picked)}/cancel", new { reason = "Cliente desistiu", version = Version(picked), refundedOutside = false });
        (await Ok(missing, HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString().Should().Contain("Já devolvi o valor ao cliente");

        // CA 10 e 11: com a aprovação e a caixa, a mesma regra do pago: venda estornada, devolução contra o título (caixa líquido zero) e estoque de volta.
        var cancelled = await Ok(await s.Owner.PostAsJsonAsync($"{Orders}/{Id(picked)}/cancel", new { reason = "Cliente desistiu", version = Version(picked), refundedOutside = true }));
        cancelled.GetProperty("status").GetString().Should().Be("Cancelled");
        cancelled.GetProperty("timeline").EnumerateArray().Last().GetProperty("action").GetString().Should().Be("cancel_paid");
        await DrainAsync();
        var final = await OrderAsync(Id(order));
        (await fixture.QueryAsync(db => db.Sales.AsNoTracking().SingleAsync(x => x.Id == final.SaleId))).Status.Should().Be(SaleStatus.Cancelled);
        var receivable = await fixture.QueryAsync(db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == final.ReceivableId));
        receivable.RefundedAt.Should().NotBeNull();
        (await fixture.QueryAsync(db => db.FinancialTransactions.Where(t => t.ReceivableId == receivable.Id).SumAsync(t => t.Amount))).Should().Be(0m, "entrada e devolução: líquido zero");
        (await OnHandAsync(item, s.Location)).Should().Be(5m, "o estorno da venda devolve o estoque");
    }

    [Fact]
    public async Task Venda_do_pedido_recusa_cancelamento_direto_e_aplicativo_nao_cancela_o_separado()
    {
        var s = await SetupAsync();
        var (product, item) = await ProductAsync(s.Location, 6);

        // CA 13 (A2): a venda nascida do pedido só se cancela pelo pedido; nada muda.
        var paid = await PaidAsync(s, product, 1);
        var saleId = paid.GetProperty("saleId").GetGuid();
        var direct = await s.Owner.PostAsJsonAsync($"/api/v1/sales/{saleId}/cancel", new { reason = "Tentativa direta", capturedRefundedOutside = true });
        var problem = await Ok(direct, HttpStatusCode.Conflict);
        problem.GetProperty("code").GetString().Should().Be(SaleService.CancelViaOrderCode);
        problem.GetProperty("detail").GetString().Should().Be($"Cancele pelo pedido {paid.GetProperty("number").GetString()}.");
        await DrainAsync();
        (await fixture.QueryAsync(db => db.Sales.AsNoTracking().SingleAsync(x => x.Id == saleId))).Status.Should().NotBe(SaleStatus.Cancelled);
        (await OrderAsync(Id(paid))).Status.Should().Be(SalesOrderStatus.Paid);
        (await OnHandAsync(item, s.Location)).Should().Be(5m);

        // CA 11: o aplicativo (mesmo dono do pedido) não cancela pedido pago nem separado; a rota de integração traduz para "cancele no ERP".
        var app = new SalesOrderActor(SalesOrderOrigin.Api, s.OwnerId, Guid.NewGuid(), "Sistema de teste");
        await using var scope = await fixture.ScopeAsync();
        var service = scope.ServiceProvider.GetRequiredService<SalesOrderService>();
        var created = await service.CreateAsync(new SalesOrderInput(s.Customer, [new SalesOrderLineInput(product, 1)], StockLocationId: s.Location, ExternalId: "EXT-" + Guid.NewGuid().ToString("N")[..8]), app);
        var confirmed = await service.ConfirmAsync(created.Value.Id, new SalesOrderConfirmInput(created.Value.Version), app);
        confirmed.IsSuccess.Should().BeTrue(confirmed.Error?.Message);
        var appPaid = await Ok(await s.Owner.SendAsync(Post($"{Orders}/{confirmed.Value.Id}/payments", new { paymentMethodId = s.Cash, version = confirmed.Value.Version })));
        await DrainAsync(); // a baixa de estoque da venda sai pelo outbox; separar só depois dela
        appPaid = await Ok(await s.Owner.GetAsync($"{Orders}/{Id(appPaid)}"));
        var appPicked = await PickAsync(s.Owner, appPaid);
        await using var fresh = await fixture.ScopeAsync(); // o escopo de cima ainda guarda o pedido como estava antes do pagamento
        var byApp = await fresh.ServiceProvider.GetRequiredService<SalesOrderService>().CancelAsync(appPicked.GetProperty("id").GetGuid(), new SalesOrderCancelInput("Cliente desistiu", Version(appPicked), RefundedOutside: true), app);
        byApp.Error!.Type.Should().Be(BemAqui.SharedKernel.ErrorType.Forbidden);
        (await OrderAsync(Id(appPicked))).Status.Should().Be(SalesOrderStatus.Picked);
    }

    [Fact]
    public async Task Cancelamento_do_canal_pelo_caminho_de_sistema_estorna_sem_aprovacao()
    {
        var s = await SetupAsync();
        var (product, item) = await ProductAsync(s.Location, 4);
        var channelApp = Guid.NewGuid();
        var channel = new SalesOrderActor(SalesOrderOrigin.Marketplace, s.OwnerId, channelApp, "Canal de teste");
        Guid orderId;
        await using (var scope = await fixture.ScopeAsync())
        {
            var service = scope.ServiceProvider.GetRequiredService<SalesOrderService>();
            var created = await service.CreateAsync(new SalesOrderInput(s.Customer, [new SalesOrderLineInput(product, 2)], StockLocationId: s.Location, ExternalId: "CNL-" + Guid.NewGuid().ToString("N")[..8]), channel);
            var confirmed = await service.ConfirmAsync(created.Value.Id, new SalesOrderConfirmInput(created.Value.Version), channel);
            confirmed.IsSuccess.Should().BeTrue(confirmed.Error?.Message);
            orderId = confirmed.Value.Id;
            await Ok(await s.Owner.SendAsync(Post($"{Orders}/{orderId}/payments", new { paymentMethodId = s.Cash, version = confirmed.Value.Version })));
        }

        await DrainAsync();
        await PickAsync(s.Owner, await Ok(await s.Owner.GetAsync($"{Orders}/{orderId}")));
        (await OnHandAsync(item, s.Location)).Should().Be(2m);

        // CA 12: sem sales.approve e sem "Já devolvi"; o canal é o autor na linha do tempo.
        await using (var scope = await fixture.ScopeAsync())
        {
            var contract = scope.ServiceProvider.GetRequiredService<ISalesOrderChannelCancellation>();
            // B2: outro aplicativo recebe o mesmo 404 de pedido inexistente, e o pedido não muda.
            (await contract.CancelFromChannelAsync(orderId, Guid.NewGuid(), "Tentativa de outro canal", "Outro canal")).Error!.Type.Should().Be(BemAqui.SharedKernel.ErrorType.NotFound);
            (await contract.CancelFromChannelAsync(orderId, null, "Tentativa sem aplicativo", "Outro canal")).Error!.Type.Should().Be(BemAqui.SharedKernel.ErrorType.NotFound);
            (await OrderAsync(orderId)).Status.Should().Be(SalesOrderStatus.Picked);
            var result = await contract.CancelFromChannelAsync(orderId, channelApp, "Comprador cancelou no canal", "Canal de teste (sistema)");
            result.IsSuccess.Should().BeTrue(result.Error?.Message);
            result.Value.Should().Be(SalesOrderStatus.Cancelled);

            // Pedido de pessoa não é cancelado pelo canal.
            var mine = await PaidAsync(s, product, 1);
            (await contract.CancelFromChannelAsync(Id(mine), null, "Tentativa do canal", "Canal")).Error!.Type.Should().Be(BemAqui.SharedKernel.ErrorType.Forbidden);
        }

        await DrainAsync();
        var last = await fixture.QueryAsync(db => db.SalesOrderTransitions.AsNoTracking().Where(t => t.OrderId == orderId).OrderByDescending(t => t.At).FirstAsync());
        (last.Action, last.ActorLabel, last.ActorId, last.Origin).Should().Be(("cancel_paid", "Canal de teste (sistema)", (Guid?)null, SalesOrderOrigin.Marketplace));
        var sale = await fixture.QueryAsync(db => db.Sales.AsNoTracking().SingleAsync(x => x.SourceId == orderId));
        sale.Status.Should().Be(SaleStatus.Cancelled);
        (await OnHandAsync(item, s.Location)).Should().Be(3m, "o estorno devolve as 2 do canal; a venda de 1 do outro pedido continua");
    }

    [Fact]
    public async Task Baixa_com_lote_ou_serie_e_venda_sem_baixa_ainda_impedem_o_separar_com_o_motivo()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 5);

        // M1: item com lote ou série fica Blocked na baixa; separar pede o lote/série e o botão mostra o motivo.
        var blocked = await PaidAsync(s, product, 1);
        var saleId = blocked.GetProperty("saleId").GetGuid();
        await fixture.QueryAsync(db => db.SaleStockPostings.Where(p => p.SaleId == saleId).ExecuteUpdateAsync(u => u.SetProperty(p => p.Status, SaleStockPostingStatus.Blocked)));
        var detail = await Ok(await s.Owner.GetAsync($"{Orders}/{Id(blocked)}"));
        detail.GetProperty("fulfillment").GetProperty("canPick").GetBoolean().Should().BeFalse();
        detail.GetProperty("fulfillment").GetProperty("pickBlockedReason").GetString().Should().Be($"Informe o lote ou a série na baixa da venda {blocked.GetProperty("number").GetString()}.");
        var refused = await Ok(await s.Owner.PostAsJsonAsync($"{Orders}/{Id(detail)}/pick", new { version = Version(detail) }), HttpStatusCode.Conflict);
        refused.GetProperty("code").GetString().Should().Be(SalesOrderService.PickLotRequiredCode);
        (await OrderAsync(Id(blocked))).Status.Should().Be(SalesOrderStatus.Paid);

        // M1: venda sem nenhuma linha de baixa (o outbox ainda não rodou): aguarde.
        var waiting = await PaidAsync(s, product, 1);
        var waitingSale = waiting.GetProperty("saleId").GetGuid();
        await fixture.QueryAsync(db => db.SaleStockPostings.Where(p => p.SaleId == waitingSale).ExecuteDeleteAsync());
        var waitingDetail = await Ok(await s.Owner.GetAsync($"{Orders}/{Id(waiting)}"));
        waitingDetail.GetProperty("fulfillment").GetProperty("canPick").GetBoolean().Should().BeFalse();
        waitingDetail.GetProperty("fulfillment").GetProperty("pickBlockedReason").GetString().Should().Be(SalesOrderService.PickAwaitingStockMessage);
        var waitRefused = await Ok(await s.Owner.PostAsJsonAsync($"{Orders}/{Id(waitingDetail)}/pick", new { version = Version(waitingDetail) }), HttpStatusCode.Conflict);
        waitRefused.GetProperty("code").GetString().Should().Be(SalesOrderService.PickAwaitingStockCode);
        waitRefused.GetProperty("detail").GetString().Should().Be("Aguarde a baixa de estoque da venda.");
    }

    [Fact]
    public async Task Enviar_ou_entregar_no_balcao_contra_cancelar_na_mesma_versao_so_um_vence()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 8);

        async Task<JsonElement> PickedAsync() => await PickAsync(s.Owner, await PaidAsync(s, product, 1));
        async Task<HttpResponseMessage> CancelAsync(JsonElement o) =>
            await s.Owner.PostAsJsonAsync($"{Orders}/{Id(o)}/cancel", new { reason = "Cliente desistiu", version = Version(o), refundedOutside = true });

        // Ship x Cancel.
        var a = await PickedAsync();
        var ship = s.Owner.PostAsJsonAsync($"{Orders}/{Id(a)}/ship", new { version = Version(a), shippingMethod = "Carrier", withoutInvoiceReason = "Sem nota no teste" });
        var cancelA = CancelAsync(a);
        var resultsA = await Task.WhenAll(ship, cancelA);
        resultsA.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1, "um vence");
        resultsA.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(1, "o outro recebe 409");
        (await OrderAsync(Id(a))).Status.Should().BeOneOf(SalesOrderStatus.Shipped, SalesOrderStatus.Cancelled);

        // Deliver (balcão) x Cancel.
        var b = await PickedAsync();
        var deliver = s.Owner.PostAsJsonAsync($"{Orders}/{Id(b)}/deliver", new { version = Version(b), atCounter = true, withoutInvoiceReason = "Sem nota no teste" });
        var cancelB = CancelAsync(b);
        var resultsB = await Task.WhenAll(deliver, cancelB);
        resultsB.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1, "um vence");
        resultsB.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(1, "o outro recebe 409");
        (await OrderAsync(Id(b))).Status.Should().BeOneOf(SalesOrderStatus.Delivered, SalesOrderStatus.Cancelled);
    }

    [Fact]
    public async Task Canal_nao_cancela_pedido_enviado()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 4);
        var channelApp = Guid.NewGuid();
        var channel = new SalesOrderActor(SalesOrderOrigin.Marketplace, s.OwnerId, channelApp, "Canal de teste");
        Guid orderId;
        await using (var scope = await fixture.ScopeAsync())
        {
            var service = scope.ServiceProvider.GetRequiredService<SalesOrderService>();
            var created = await service.CreateAsync(new SalesOrderInput(s.Customer, [new SalesOrderLineInput(product, 1)], StockLocationId: s.Location, ExternalId: "CNL-" + Guid.NewGuid().ToString("N")[..8]), channel);
            var confirmed = await service.ConfirmAsync(created.Value.Id, new SalesOrderConfirmInput(created.Value.Version), channel);
            confirmed.IsSuccess.Should().BeTrue(confirmed.Error?.Message);
            orderId = confirmed.Value.Id;
            await Ok(await s.Owner.SendAsync(Post($"{Orders}/{orderId}/payments", new { paymentMethodId = s.Cash, version = confirmed.Value.Version })));
        }

        await DrainAsync();
        await PickAsync(s.Owner, await Ok(await s.Owner.GetAsync($"{Orders}/{orderId}")));
        // VND-02b-2 CA 20: pedido de canal não envia sem nota; a nota do canal entra como "informada por fora" e o pedido vira faturado.
        await InvoicedOutsideAsync(s, orderId);
        var invoiced = await Ok(await s.Owner.GetAsync($"{Orders}/{orderId}"));
        await Ok(await s.Owner.PostAsJsonAsync($"{Orders}/{orderId}/ship", new { version = Version(invoiced), shippingMethod = "Carrier" }));

        await using var fresh = await fixture.ScopeAsync();
        var result = await fresh.ServiceProvider.GetRequiredService<ISalesOrderChannelCancellation>().CancelFromChannelAsync(orderId, channelApp, "Comprador cancelou no canal", "Canal de teste (sistema)");
        result.Error!.Type.Should().Be(BemAqui.SharedKernel.ErrorType.Conflict);
        (await OrderAsync(orderId)).Status.Should().Be(SalesOrderStatus.Shipped);
    }

    private sealed class CapturingPublisher : IOutboundWebhookPublisher
    {
        public List<OutboundWebhookMessage> Messages { get; } = [];

        public Task PublishAsync(OutboundWebhookMessage message, CancellationToken cancellationToken = default)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }
}
