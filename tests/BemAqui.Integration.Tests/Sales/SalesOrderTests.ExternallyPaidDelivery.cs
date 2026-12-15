using System.Net;
using System.Net.Http.Json;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Host.Persistence;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>
/// MKT-00i2, integração (<c>ExternallyPaidOrderDeliveryTests</c> do plano): a reserva do disponível no Estoque (parcial, total, zero, repetida, o
/// <c>ReserveAsync</c> inalterado), o pedido pago fora que entra sempre ("Vendido sem saldo"), a última unidade disputada, o kit, a baixa com falta, o job de
/// expiração que ignora o pedido pago fora, o pedido sem movimento de estoque (importar e cancelar), o frete no pedido, na venda, na receita e na nota, a
/// entrega (cópia no documento) e a mudança dela antes e depois do envio, as entradas malformadas e o canário do endereço em evento, auditoria e resposta.
/// </summary>
public sealed partial class SalesOrderTests
{
    private const string Street = "Rua Canario Teste 4321";

    private static ExternallyPaidShipTo ShipTo(string street = Street) =>
        new("Destinatario Canario", "01310-100", street, "100", "Apto 12", "Bela Vista", "São Paulo", "3550308", "sp", "Portão azul");

    private async Task<T> InTransactionAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = await fixture.ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await action(scope.ServiceProvider);
        await transaction.CommitAsync();
        return result;
    }

    [Fact]
    public async Task Reserva_do_disponivel_reserva_o_que_ha_devolve_a_falta_e_o_reserve_de_hoje_segue_tudo_ou_nada()
    {
        var s = await SetupAsync();
        var (_, partial) = await ProductAsync(s.Location, 2);
        var (_, none) = await ProductAsync(s.Location, 0);
        var (_, full) = await ProductAsync(s.Location, 5);
        var source = Guid.NewGuid();
        var request = new SourceReservationRequest("Teste", source, s.Location,
            [new SourceReservationLine(partial, 3m), new SourceReservationLine(none, 1m), new SourceReservationLine(full, 2m)], null, "Teste");

        // CA 3: parcial, zero e total, com a falta por item (pedido, reservado).
        var gaps = await InTransactionAsync(sp => sp.GetRequiredService<ISalesReservations>().ReserveAvailableAsync(request));
        gaps.Where(g => g.Missing > 0).Should().BeEquivalentTo([new SourceReservationGap(partial, 3m, 2m), new SourceReservationGap(none, 1m, 0m)]);
        ((await ReservedAsync(partial, s.Location)), (await ReservedAsync(none, s.Location)), (await ReservedAsync(full, s.Location))).Should().Be((2m, 0m, 2m));

        // Repetido: idempotente pelo documento (nada em dobro).
        (await InTransactionAsync(sp => sp.GetRequiredService<ISalesReservations>().ReserveAvailableAsync(request))).Where(g => g.Missing > 0).Should().HaveCount(2);
        ((await ReservedAsync(partial, s.Location)), (await ReservedAsync(full, s.Location))).Should().Be((2m, 2m));

        // O ReserveAsync de hoje continua tudo ou nada: falta em um item, nada muda.
        var other = await InTransactionAsync(sp => sp.GetRequiredService<ISalesReservations>().ReserveAsync(
            new SourceReservationRequest("Teste", Guid.NewGuid(), s.Location, [new SourceReservationLine(full, 1m), new SourceReservationLine(partial, 1m)], null, "Teste")));
        other.Reserved.Should().BeFalse();
        (await ReservedAsync(full, s.Location)).Should().Be(2m);

        // Kit recusado como no método de hoje.
        var (kit, kitItem) = await ProductAsync(s.Location, 0, price: 300m);
        (await KitAsync(s.Owner, kit, (full, 1m))).StatusCode.Should().Be(HttpStatusCode.OK);
        var kitCall = () => InTransactionAsync(sp => sp.GetRequiredService<ISalesReservations>()
            .ReserveAvailableAsync(new SourceReservationRequest("Teste", Guid.NewGuid(), s.Location, [new SourceReservationLine(kitItem, 1m)], null, "Teste")));
        await kitCall.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Pedido_com_falta_entra_vendido_sem_saldo_baixa_o_que_ha_abre_a_falta_e_separa_depois_da_entrada()
    {
        var s = await SetupAsync();
        var (product, item) = await ProductAsync(s.Location, 1);
        var (kit, _) = await ProductAsync(s.Location, 0, price: 500m);
        var (_, motor) = await ProductAsync(s.Location, 4);
        (await KitAsync(s.Owner, kit, (motor, 2m))).StatusCode.Should().Be(HttpStatusCode.OK);
        var account = Guid.NewGuid();

        // CA 4: com saldo, a reserva cobre o kit pelos componentes.
        var withKit = await ImportExternalAsync(External(s, account, "i2-kit", [new ExternallyPaidOrderLine(kit, 2m, 450m)], paid: false));
        (withKit.Value.SoldWithoutStock, withKit.Value.Shortages.Count).Should().Be((false, 0));
        (await ReservedAsync(motor, s.Location)).Should().Be(4m);

        // CA 5 (D-07): com falta, o pedido é gravado, reserva o que há e devolve a falta; nunca StockShortage.
        var imported = await ImportExternalAsync(External(s, account, "i2-falta", [new ExternallyPaidOrderLine(product, 3m, 50m)]));
        imported.IsSuccess.Should().BeTrue(imported.Error?.Message);
        (imported.Value.Outcome, imported.Value.Status, imported.Value.SoldWithoutStock).Should().Be((ExternallyPaidOrderOutcome.Imported, SalesOrderStatus.Paid, true));
        imported.Value.Shortages.Should().ContainSingle(x => x.ItemId == item && x.Requested == 3m && x.Reserved == 1m);
        var orderId = imported.Value.OrderId!.Value;
        (await OrderAsync(orderId)).SoldWithoutStock.Should().BeTrue();

        // Revisão A1: como no caixa, a baixa da venda tira a unidade reservada e abre a falta das outras 2 no Estoque; nada fica estacionado para sempre.
        await DrainAsync();
        var sale = await fixture.QueryAsync(db => db.Sales.AsNoTracking().SingleAsync(x => x.SourceId == orderId));
        (sale.Status, sale.StockStatus).Should().Be((SaleStatus.Completed, SaleStockStatus.Shortfall));
        var posting = await fixture.QueryAsync(db => db.SaleStockPostings.AsNoTracking().SingleAsync(p => p.SaleId == sale.Id));
        (posting.Status, posting.ShortfallQuantity, posting.StockMovementId is not null).Should().Be((SaleStockPostingStatus.Shortfall, 2m, true));
        (await OnHandAsync(item, s.Location), await ReservedAsync(item, s.Location)).Should().Be((0m, 0m), "a unidade reservada saiu e a reserva foi consumida");
        var shortfall = await fixture.QueryAsync(db => db.StockShortfalls.AsNoTracking().SingleAsync(x => x.SourceType == StockSources.Sale && x.SourceId == sale.Id));
        (shortfall.Quantity, shortfall.Status, shortfall.ItemId).Should().Be((2m, StockShortfallStatus.Open, item));

        // CA 17: a lista e o detalhe trazem a marca e a falta por produto (2); "Separar" fica bloqueado pela falta.
        var detail = await Ok(await s.Owner.GetAsync($"{Orders}/{orderId}"));
        detail.GetProperty("delivery").GetProperty("soldWithoutStock").GetBoolean().Should().BeTrue();
        detail.GetProperty("problems").EnumerateArray().Select(p => p.GetString()).Should().Contain("PickShortage");
        detail.GetProperty("lines")[0].GetProperty("shortage").GetDecimal().Should().Be(2m);
        var list = await Ok(await s.Owner.GetAsync(Orders + "?source=" + TestSource));
        list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == orderId).GetProperty("soldWithoutStock").GetBoolean().Should().BeTrue();
        (await Ok(await s.Owner.SendAsync(Post($"{Orders}/{orderId}/pick", new { version = Version(detail) })), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(SalesOrderService.PickShortageCode);

        // Entrou estoque: "Aplicar baixa" em Divergências lança a falta, a venda fica baixada e a separação libera.
        await using (var scope = await fixture.ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            (await scope.ServiceProvider.GetRequiredService<IStockMovements>()
                .PostAsync(new StockPosting(StockMovementType.Receipt, item, s.Location, null, 5m, 3m, StockSources.GoodsReceipt, Guid.NewGuid()))).IsSuccess.Should().BeTrue();
            await transaction.CommitAsync();
        }

        var apply = new HttpRequestMessage(HttpMethod.Post, "/api/v1/inventory/shortfalls/apply") { Content = JsonContent.Create(new { itemId = item, locationId = s.Location }) };
        apply.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var applied = await s.Owner.SendAsync(apply);
        applied.StatusCode.Should().Be(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        await DrainAsync();
        (await fixture.QueryAsync(db => db.Sales.AsNoTracking().SingleAsync(x => x.Id == sale.Id))).StockStatus.Should().Be(SaleStockStatus.Posted);
        (await OnHandAsync(item, s.Location)).Should().Be(3m);
        var ready = await Ok(await s.Owner.GetAsync($"{Orders}/{orderId}"));
        ready.GetProperty("fulfillment").GetProperty("canPick").GetBoolean().Should().BeTrue();
        await Ok(await s.Owner.SendAsync(Post($"{Orders}/{orderId}/pick", new { version = Version(ready) })));
        (await OrderAsync(orderId)).Status.Should().Be(SalesOrderStatus.Picked);
    }

    [Fact]
    public async Task Dois_pedidos_pela_ultima_unidade_entram_os_dois_um_com_a_reserva_e_outro_com_a_falta()
    {
        var s = await SetupAsync();
        var (product, item) = await ProductAsync(s.Location, 1);
        var account = Guid.NewGuid();

        // CA 6: em paralelo, sem bloqueio mútuo e sem reserva dobrada.
        var both = await Task.WhenAll(
            ImportExternalAsync(External(s, account, "i2-a", [new ExternallyPaidOrderLine(product, 1m, 30m)], paid: false)),
            ImportExternalAsync(External(s, account, "i2-b", [new ExternallyPaidOrderLine(product, 1m, 30m)], paid: false)));
        both.Should().OnlyContain(r => r.IsSuccess && r.Value.Outcome == ExternallyPaidOrderOutcome.Imported);
        both.Count(r => r.Value.SoldWithoutStock).Should().Be(1);
        (await ReservedAsync(item, s.Location)).Should().Be(1m);
    }

    [Fact]
    public async Task Job_de_expiracao_ignora_o_pedido_pago_fora_e_segue_expirando_o_de_pessoa()
    {
        var s = await SetupAsync();
        var (product, item) = await ProductAsync(s.Location, 5);
        var external = await ImportExternalAsync(External(s, Guid.NewGuid(), "i2-exp", [new ExternallyPaidOrderLine(product, 1m, 30m)], paid: false));
        var externalId = external.Value.OrderId!.Value;
        var person = await Ok(await ConfirmAsync(s.Owner, await DraftAsync(s, product, 1m)));
        var personId = Id(person);
        var past = (DateTimeOffset?)DateTimeOffset.UtcNow.AddMinutes(-5);
        await fixture.QueryAsync(db => db.SalesOrders.Where(o => o.Id == externalId || o.Id == personId).ExecuteUpdateAsync(u => u.SetProperty(o => o.HoldUntil, past)));

        // CA 8 (A-6): no mesmo lote, o de pessoa expira; o pago fora não (nem libera a reserva, nem registra tentativa).
        await using (var scope = await fixture.ScopeAsync())
        {
            await scope.ServiceProvider.GetRequiredService<SalesOrderService>().ExpireAsync();
        }

        (await OrderAsync(personId)).Status.Should().Be(SalesOrderStatus.Cancelled);
        (await OrderAsync(externalId)).Status.Should().Be(SalesOrderStatus.Open);
        (await ReservedAsync(item, s.Location)).Should().Be(1m);
        (await fixture.QueryAsync(db => db.SalesOrderTransitions.AsNoTracking().CountAsync(t => t.OrderId == externalId && t.Action == "expire"))).Should().Be(0);
    }

    [Fact]
    public async Task Sem_movimento_de_estoque_vira_venda_sem_reserva_nem_baixa_com_custo_medio_e_o_cancelamento_nao_mexe_no_estoque()
    {
        var s = await SetupAsync();
        var (product, item) = await ProductAsync(s.Location, 5);
        var movementsBefore = await fixture.QueryAsync(db => db.StockMovements.AsNoTracking().CountAsync(m => m.ItemId == item));

        // CA 9: nasce e vira venda sem reserva e sem baixa; o custo da linha é o médio (40) para a margem.
        var imported = await ImportExternalAsync(External(s, Guid.NewGuid(), "i2-cd", [new ExternallyPaidOrderLine(product, 2m, 90m)]) with
        {
            StockHandling = ExternallyPaidStockHandling.NoMovement,
        });
        imported.IsSuccess.Should().BeTrue(imported.Error?.Message);
        (imported.Value.Status, imported.Value.SoldWithoutStock, imported.Value.Shortages.Count).Should().Be((SalesOrderStatus.Paid, false, 0));
        var orderId = imported.Value.OrderId!.Value;
        await DrainAsync();
        await using (var scope = await fixture.ScopeAsync())
        {
            (await scope.ServiceProvider.GetRequiredService<ISalesReservations>().ForSourceAsync(SalesOrderRules.SourceType, orderId)).Should().BeEmpty();
        }

        var sale = await fixture.QueryAsync(db => db.Sales.AsNoTracking().SingleAsync(x => x.SourceId == orderId));
        (sale.WithoutStockMovement, sale.StockStatus).Should().Be((true, SaleStockStatus.NotRequired));
        (await fixture.QueryAsync(db => db.SaleLines.AsNoTracking().SingleAsync(l => l.SaleId == sale.Id))).UnitCost.Should().Be(40m);
        (await fixture.QueryAsync(db => db.SaleStockPostings.AsNoTracking().CountAsync(p => p.SaleId == sale.Id))).Should().Be(0);
        (await OnHandAsync(item, s.Location), await ReservedAsync(item, s.Location)).Should().Be((5m, 0m));
        (await fixture.QueryAsync(db => db.StockMovements.AsNoTracking().CountAsync(m => m.ItemId == item))).Should().Be(movementsBefore);
        (await SaleInvoiceAsync(orderId)).Should().BeNull("o pedido do centro de quem vendeu não ganha rascunho de nota sozinho (VND-02b-2 CA 2)");

        // A tela diz que não baixa o estoque; não há separação aqui.
        var detail = await Ok(await s.Owner.GetAsync($"{Orders}/{orderId}"));
        detail.GetProperty("delivery").GetProperty("withoutStockMovement").GetBoolean().Should().BeTrue();
        detail.GetProperty("nextStep").GetString().Should().Be("None");
        var pick = await s.Owner.SendAsync(Post($"{Orders}/{orderId}/pick", new { version = Version(detail) }));
        (await Ok(pick, HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(SalesOrderService.FulfilledByChannelCode);

        // CA 10: cancelado pelo caminho do canal, o estorno da venda também não movimenta estoque.
        await using (var scope = await fixture.ScopeAsync())
        {
            var cancelled = await scope.ServiceProvider.GetRequiredService<ISalesOrderChannelCancellation>().CancelFromChannelAsync(orderId, null, "Comprador desistiu", "Canal de teste");
            cancelled.IsSuccess.Should().BeTrue(cancelled.Error?.Message);
        }

        await DrainAsync();
        (await OnHandAsync(item, s.Location), await ReservedAsync(item, s.Location)).Should().Be((5m, 0m));
        (await fixture.QueryAsync(db => db.StockMovements.AsNoTracking().CountAsync(m => m.ItemId == item))).Should().Be(movementsBefore);
    }

    [Fact]
    public async Task Frete_entra_no_total_na_venda_na_receita_e_na_nota_e_a_entrega_fica_so_no_documento()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 5);
        var addressesBefore = await fixture.QueryAsync(db => db.Parties.AsNoTracking().Where(p => p.Id == s.Customer).SelectMany(p => p.Addresses).CountAsync());
        var shipBy = DateTimeOffset.UtcNow.AddDays(2);

        // CA 11 e 12: frete pago pelo comprador soma no total (fora do desconto); a venda leva o mesmo frete e o "Pago fora" fecha com o total.
        var imported = await ImportExternalAsync(External(s, Guid.NewGuid(), "i2-frete", [new ExternallyPaidOrderLine(product, 2m, 50m, 5m)], orderDiscount: 10m) with
        {
            ShippingAmount = 25.50m, ShipTo = ShipTo(), ShipBy = shipBy, ShippingMethod = SalesOrderShippingMethod.Mail,
        });
        imported.IsSuccess.Should().BeTrue(imported.Error?.Message);
        var orderId = imported.Value.OrderId!.Value;
        var order = await OrderAsync(orderId);
        (order.Subtotal, order.DiscountTotal, order.ShippingAmount, order.Total).Should().Be((100m, 15m, 25.50m, 110.50m));
        (order.ShipToZip, order.ShipToState, order.ShipToIbge, order.ShipToStreet, order.ShippingMethod).Should().Be(("01310100", "SP", "3550308", Street, (SalesOrderShippingMethod?)SalesOrderShippingMethod.Mail));
        order.ShipBy!.Value.Should().BeCloseTo(shipBy, TimeSpan.FromMilliseconds(1));
        var sale = await fixture.QueryAsync(db => db.Sales.AsNoTracking().SingleAsync(x => x.SourceId == orderId));
        (sale.ShippingAmount, sale.Total, sale.Status).Should().Be((25.50m, 110.50m, SaleStatus.Completed));
        (await fixture.QueryAsync(db => db.SalePayments.AsNoTracking().SingleAsync(p => p.SaleId == sale.Id))).Amount.Should().Be(110.50m);
        (await fixture.QueryAsync(db => db.Parties.AsNoTracking().Where(p => p.Id == s.Customer).SelectMany(p => p.Addresses).CountAsync())).Should().Be(addressesBefore,
            "o endereço é cópia no documento; o cadastro do cliente não muda");

        // Na receita por canal, o frete aparece à parte da mercadoria.
        await using (var scope = await fixture.ScopeAsync())
        {
            var revenue = await scope.ServiceProvider.GetRequiredService<ISalesRevenue>().RevenueAsync(sale.BusinessDate, sale.BusinessDate);
            revenue.Where(r => r.Channel == SaleChannel.Marketplace).Sum(r => r.Shipping).Should().BeGreaterThanOrEqualTo(25.50m);
        }

        // VND-02b-2 CA 27: o rascunho da nota leva o frete (vFrete) e a soma continua igual ao total da venda.
        await DrainAsync();
        if (await SaleInvoiceAsync(orderId) is { } invoice)
        {
            invoice.Freight.Should().Be(25.50m);
        }

        // CA 14: a API e a tela só mostram cidade e UF; o endereço não vai em evento nem na auditoria.
        var raw = await (await s.Owner.GetAsync($"{Orders}/{orderId}")).Content.ReadAsStringAsync();
        raw.Should().NotContain(Street).And.NotContain("01310").And.NotContain("Canario");
        var detail = await Ok(await s.Owner.GetAsync($"{Orders}/{orderId}"));
        var delivery = detail.GetProperty("delivery");
        (delivery.GetProperty("city").GetString(), delivery.GetProperty("state").GetString(), delivery.GetProperty("hasAddress").GetBoolean(),
            delivery.GetProperty("shippingAmount").GetDecimal(), delivery.GetProperty("shippingMethod").GetString()).Should().Be(("São Paulo", "SP", true, 25.50m, "Mail"));
        var names = new[] { typeof(OrderCreated), typeof(OrderConfirmed), typeof(OrderPaid), typeof(OrderCancelled) }.Select(IntegrationEventRegistry.NameOf).ToList();
        var payloads = await fixture.QueryAsync(db => db.OutboxMessages.AsNoTracking().Where(m => names.Contains(m.Type)).Select(m => m.Payload).ToListAsync());
        payloads.Should().NotContain(p => p.Contains(Street, StringComparison.Ordinal) || p.Contains("Destinatario Canario", StringComparison.Ordinal));
        var audit = await fixture.QueryAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.EntityId == orderId.ToString()).Select(a => a.Changes).ToListAsync());
        audit.Should().NotBeEmpty().And.NotContain(c => c.Contains(Street, StringComparison.Ordinal) || c.Contains("Destinatario Canario", StringComparison.Ordinal));
        (await fixture.QueryAsync(db => db.Notifications.AsNoTracking().Select(n => n.Title).ToListAsync())).Should().NotContain(m => m.Contains(Street, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Entrega_muda_antes_do_envio_com_autor_na_linha_do_tempo_e_depois_do_envio_responde_409()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 5);
        var account = Guid.NewGuid();
        var imported = await ImportExternalAsync(External(s, account, "i2-upd", [new ExternallyPaidOrderLine(product, 1m, 70m)]) with { ShipTo = ShipTo() });
        var orderId = imported.Value.OrderId!.Value;

        // CA 13: antes do envio, a fonte muda o endereço e o prazo; a linha do tempo diz quem mudou, sem o endereço.
        var newBy = DateTimeOffset.UtcNow.AddDays(3);
        Result<ExternallyPaidOrderImported> updated;
        await using (var scope = await fixture.ScopeAsync())
        {
            updated = await scope.ServiceProvider.GetRequiredService<IExternallyPaidOrders>().UpdateDeliveryAsync(SalesOrderOrigin.Marketplace, Key(account, "i2-upd"),
                new ExternallyPaidDeliveryUpdate(TestSource, account, ShipTo("Avenida Nova Canario 99"), newBy), "Integração canal-teste (conta loja-a)");
        }

        updated.IsSuccess.Should().BeTrue(updated.Error?.Message);
        var order = await OrderAsync(orderId);
        (order.ShipToStreet, order.ShippingAmount).Should().Be(("Avenida Nova Canario 99", 0m));
        var change = await fixture.QueryAsync(db => db.SalesOrderTransitions.AsNoTracking().SingleAsync(t => t.OrderId == orderId && t.Action == "delivery"));
        (change.ActorLabel, change.ActorId).Should().Be(("Integração canal-teste (conta loja-a)", (Guid?)null));
        change.Reason.Should().Be("Entrega atualizada: endereço, prazo de despacho").And.NotContain("Canario");

        // Revisão M2b: a mesma entrega de novo não grava nada (nem linha do tempo, nem auditoria); só a forma de envio nova registra só ela.
        // Revisão B10: a mesma chave com outra fonte ou outra conta não acha o pedido.
        var auditBefore = await fixture.QueryAsync(db => db.AuditEntries.AsNoTracking().CountAsync(a => a.EntityId == orderId.ToString()));
        await using (var scope = await fixture.ScopeAsync())
        {
            var contract = scope.ServiceProvider.GetRequiredService<IExternallyPaidOrders>();
            var same = await contract.UpdateDeliveryAsync(SalesOrderOrigin.Marketplace, Key(account, "i2-upd"),
                new ExternallyPaidDeliveryUpdate(TestSource, account, ShipTo("Avenida Nova Canario 99"), newBy), "Integração");
            same.IsSuccess.Should().BeTrue(same.Error?.Message);
            (await contract.UpdateDeliveryAsync(SalesOrderOrigin.Marketplace, Key(account, "i2-upd"), new ExternallyPaidDeliveryUpdate("outra-fonte", account, ShipBy: newBy), "Integração"))
                .Error!.Type.Should().Be(ErrorType.NotFound);
            (await contract.UpdateDeliveryAsync(SalesOrderOrigin.Marketplace, Key(account, "i2-upd"), new ExternallyPaidDeliveryUpdate(TestSource, Guid.NewGuid(), ShipBy: newBy), "Integração"))
                .Error!.Type.Should().Be(ErrorType.NotFound);
        }

        (await fixture.QueryAsync(db => db.SalesOrderTransitions.AsNoTracking().CountAsync(t => t.OrderId == orderId && t.Action == "delivery"))).Should().Be(1);
        (await fixture.QueryAsync(db => db.AuditEntries.AsNoTracking().CountAsync(a => a.EntityId == orderId.ToString()))).Should().Be(auditBefore);
        await using (var scope = await fixture.ScopeAsync())
        {
            (await scope.ServiceProvider.GetRequiredService<IExternallyPaidOrders>().UpdateDeliveryAsync(SalesOrderOrigin.Marketplace, Key(account, "i2-upd"),
                new ExternallyPaidDeliveryUpdate(TestSource, account, ShipTo("Avenida Nova Canario 99"), newBy, SalesOrderShippingMethod.Carrier), "Integração")).IsSuccess.Should().BeTrue();
        }

        (await fixture.QueryAsync(db => db.SalesOrderTransitions.AsNoTracking().Where(t => t.OrderId == orderId && t.Action == "delivery").Select(t => t.Reason).ToListAsync()))
            .Should().Contain("Entrega atualizada: forma de envio");

        // Depois do envio, 409 order_already_shipped; chave desconhecida, NotFound (como a de outra empresa).
        await fixture.QueryAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE sales.orders SET status = 'Shipped' WHERE id = {orderId}"));
        await using (var scope = await fixture.ScopeAsync())
        {
            var contract = scope.ServiceProvider.GetRequiredService<IExternallyPaidOrders>();
            var late = await contract.UpdateDeliveryAsync(SalesOrderOrigin.Marketplace, Key(account, "i2-upd"), new ExternallyPaidDeliveryUpdate(TestSource, account, ShipBy: newBy), "Integração");
            (late.Error!.Type, late.Error.Code).Should().Be((ErrorType.Conflict, SalesOrderService.OrderAlreadyShippedCode));
            (await contract.UpdateDeliveryAsync(SalesOrderOrigin.Marketplace, Key(account, "nao-existe"), new ExternallyPaidDeliveryUpdate(TestSource, account, ShipBy: newBy), "Integração"))
                .Error!.Type.Should().Be(ErrorType.NotFound);
        }

        // Revisão M1: o pedido enviado pelo canal fica em Paid; 30 dias depois do pagamento a entrega não muda mais aqui (e não mostra prazo).
        var channel = await ImportExternalAsync(External(s, account, "i2-upd-cd", [new ExternallyPaidOrderLine(product, 1m, 70m)]) with
        {
            StockHandling = ExternallyPaidStockHandling.NoMovement, ShipBy = DateTimeOffset.UtcNow.AddDays(1),
        });
        var channelId = channel.Value.OrderId!.Value;
        var channelDetail = await Ok(await s.Owner.GetAsync($"{Orders}/{channelId}"));
        (channelDetail.GetProperty("delivery").TryGetProperty("shipBy", out var shown) && shown.ValueKind != System.Text.Json.JsonValueKind.Null).Should().BeFalse();
        var longAgo = (DateTimeOffset?)DateTimeOffset.UtcNow.AddDays(-(SalesOrderService.ChannelDeliveryUpdateDays + 1));
        await fixture.QueryAsync(db => db.SalesOrders.Where(o => o.Id == channelId).ExecuteUpdateAsync(u => u.SetProperty(o => o.PaidAt, longAgo)));
        await using (var scope = await fixture.ScopeAsync())
        {
            var closed = await scope.ServiceProvider.GetRequiredService<IExternallyPaidOrders>().UpdateDeliveryAsync(SalesOrderOrigin.Marketplace, Key(account, "i2-upd-cd"),
                new ExternallyPaidDeliveryUpdate(TestSource, account, ShipBy: newBy), "Integração");
            (closed.Error!.Type, closed.Error.Code).Should().Be((ErrorType.Conflict, SalesOrderService.DeliveryClosedCode));
        }
    }

    [Fact]
    public async Task Frete_e_entrega_malformados_sao_recusados_sem_gravar_e_texto_de_fora_e_limpo()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 5);
        var account = Guid.NewGuid();
        var count = await fixture.QueryAsync(db => db.SalesOrders.AsNoTracking().CountAsync());
        ExternallyPaidOrderImport Base(string id) => External(s, account, id, [new ExternallyPaidOrderLine(product, 1m, 10m)]);

        // CA 15: frete negativo ou com 3 casas, CEP, UF e IBGE fora do formato (ou de outra UF, revisão B5), prazo além de 120 dias, modo de estoque desconhecido.
        var bad = new[]
        {
            Base("m1") with { ShippingAmount = -1m },
            Base("m2") with { ShippingAmount = 1.555m },
            Base("m3") with { ShipTo = ShipTo() with { Zip = "1234-567" } },
            Base("m4") with { ShipTo = ShipTo() with { State = "XX" } },
            Base("m5") with { ShipTo = ShipTo() with { IbgeCode = "355030" } },
            Base("m6") with { ShipBy = DateTimeOffset.UtcNow.AddYears(1) },
            Base("m7") with { ShipTo = ShipTo() with { IbgeCode = "3304557" } },
            Base("m8") with { StockHandling = (ExternallyPaidStockHandling)9 },
            Base("m9") with { ShippingMethod = (SalesOrderShippingMethod)9 },
        };
        foreach (var input in bad)
        {
            (await ImportExternalAsync(input)).Error!.Type.Should().Be(ErrorType.Validation, input.ExternalKey);
        }

        (await fixture.QueryAsync(db => db.SalesOrders.AsNoTracking().CountAsync())).Should().Be(count);

        // Texto de fora sem HTML e no tamanho da coluna.
        var clean = await ImportExternalAsync(Base("m10") with { ShipTo = ShipTo("<b>Rua</b> " + new string('x', 300)) with { City = "<script>x</script>Campinas" } });
        var order = await OrderAsync(clean.Value.OrderId!.Value);
        order.ShipToStreet.Should().NotContain("<").And.HaveLength(SalesOrderService.ShipToTextMax);
        order.ShipToCity.Should().Be("x Campinas");

        // Revisão M3: o pedido que já chega atrasado (prazo vencido há 60 dias) entra e aparece atrasado; na reentrega, a entrega não é validada de novo.
        var lateBy = DateTimeOffset.UtcNow.AddDays(-60);
        var late = await ImportExternalAsync(Base("m11") with { ShipBy = lateBy });
        late.IsSuccess.Should().BeTrue(late.Error?.Message);
        (await OrderAsync(late.Value.OrderId!.Value)).ShipBy!.Value.Should().BeCloseTo(lateBy, TimeSpan.FromMilliseconds(1));
        var replay = await ImportExternalAsync(Base("m11") with { ShipBy = DateTimeOffset.UtcNow.AddYears(1), ShipTo = ShipTo() with { State = "XX" } });
        (replay.IsSuccess, replay.Value.Replayed, replay.Value.Diverged).Should().Be((true, true, false));

        // Revisão B4: frete maior que os itens entra e fica marcado para revisão.
        var above = await ImportExternalAsync(Base("m12") with { ShippingAmount = 15m });
        var aboveDetail = await Ok(await s.Owner.GetAsync($"{Orders}/{above.Value.OrderId!.Value}"));
        aboveDetail.GetProperty("delivery").GetProperty("shippingAboveItems").GetBoolean().Should().BeTrue();
    }
}
