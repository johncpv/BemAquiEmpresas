using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Fiscal.Contracts;
using BemAqui.Fiscal.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00k1, integração (Testcontainers, conector de teste, nenhum canal real): o cancelamento vindo do canal. Só o espelho; pedido aberto; pago sem nota (estoque
/// de volta, título cancelado sem baixa, nenhum dinheiro); envio pelo canal (nada volta ao local); com nota autorizada (nada muda sozinho e vira tarefa); nota em
/// processamento (reconsulta reagendada) e nota cancelada por pessoa (tarefa fecha e o cancelamento é reaplicado); repetição e corrida; cancelado no ERP ("Já fiz").
/// </summary>
public partial class ChannelCancellationTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static string Key(string seller, string id) => ChannelOrderHarness.Channel + ":" + seller + ":" + id;

    private sealed record Paid(Guid Account, string Seller, OrderScript Script, string Id, Guid Item, Guid Location);

    /// <summary>Pedido pago de 2 × 150, vinculado, com 20 em estoque e as tarifas (título pelo líquido).</summary>
    private async Task<Paid> PaidAsync(Tenant tenant, ChannelOrderStatus status = ChannelOrderStatus.Paid, ChannelOrderFulfillment fulfillment = ChannelOrderFulfillment.Seller)
    {
        var (account, seller, script) = await _h.AccountAsync(tenant);
        var (product, item) = await _h.ProductAsync(tenant, 20);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(tenant, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 150m)], status, fulfillment: fulfillment);
        script.Fees[id] = new ChannelFeesData("BRL", 300m,
            [new ChannelFeeData(ChannelFeeKinds.Commission, 36m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource)], BusinessTime.Today(_h.Clock).AddDays(10));
        await _h.FetchAsync(tenant, account, id);
        return new Paid(account, seller, script, id, item, (await _h.ReadyAsync(tenant)).Location);
    }

    /// <summary>Avisos OrderCancelled do pedido na outbox (o payload é jsonb: o filtro pelo id é feito em memória).</summary>
    private async Task<int> CancelledEventsAsync(Guid salesOrderId) => (await _h.WithDbAsync(A, db => db.OutboxMessages.AsNoTracking()
        .Where(m => m.Type.Contains(nameof(OrderCancelled))).Select(m => m.Payload).ToListAsync())).Count(p => p.Contains(salesOrderId.ToString(), StringComparison.Ordinal));

    private void CancelInChannel(Paid p, ChannelCancelOrigin origin = ChannelCancelOrigin.Buyer) =>
        p.Script.Orders[p.Id] = p.Script.Orders[p.Id] with { Status = ChannelOrderStatus.Cancelled, CancelOrigin = origin, CancelledAt = _h.Clock.GetUtcNow().AddMinutes(-1) };

    private Task<decimal> OnHandAsync(Tenant tenant, Guid item, Guid location) => _h.WithDbAsync(tenant, db => db.StockPositions.AsNoTracking()
        .Where(s => s.ItemId == item && s.LocationId == location).Select(s => s.QuantityOnHand).FirstOrDefaultAsync());

    private Task<BemAqui.Finance.Domain.Receivable?> ReceivableAsync(Tenant tenant, Guid salesOrderId) => _h.WithDbAsync(tenant, db => db.Receivables.AsNoTracking()
        .SingleOrDefaultAsync(r => r.Origin == DocumentOrigin.MarketplaceOrder && r.OriginId == salesOrderId));

    private Task<List<BemAqui.Sales.Domain.SalesOrderTransition>> SourceCancelsAsync(Tenant tenant, Guid salesOrderId) => _h.WithDbAsync(tenant, db => db.SalesOrderTransitions
        .AsNoTracking().Where(t => t.OrderId == salesOrderId && t.Action == "cancel_source").ToListAsync());

    /// <summary>Nota do pedido gravada direto (o Fiscal de verdade, sem a SEFAZ): situação e data da autorização.</summary>
    private Task<Guid> InvoiceAsync(Tenant tenant, Guid salesOrderId, OutgoingInvoiceStatus status, DateTimeOffset? authorizedAt) => _h.WithDbAsync(tenant, async db =>
    {
        var invoice = OutgoingInvoice.Create(300m, _h.Clock.GetUtcNow());
        db.OutgoingInvoices.Add(invoice);
        await db.SaveChangesAsync();
        await db.OutgoingInvoices.Where(i => i.Id == invoice.Id).ExecuteUpdateAsync(u => u
            .SetProperty(i => i.SalesOrderId, salesOrderId).SetProperty(i => i.Status, status).SetProperty(i => i.AuthorizedAt, authorizedAt)
            .SetProperty(i => i.Environment, FiscalEnvironment.Production));
        return invoice.Id;
    });

    private Task<int> SetInvoiceAsync(Tenant tenant, Guid invoiceId, OutgoingInvoiceStatus status, DateTimeOffset? authorizedAt) => _h.WithDbAsync(tenant, db =>
        db.OutgoingInvoices.Where(i => i.Id == invoiceId).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, status).SetProperty(i => i.AuthorizedAt, authorizedAt)));

    private async Task DrainAsync(Tenant tenant)
    {
        var info = (await _h.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenant.Id))!;
        for (var round = 0; round < 40; round++)
        {
            await using (var scope = await _h.ScopeAsync(tenant))
            {
                await scope.ServiceProvider.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(info);
            }

            if (await _h.WithDbAsync(tenant, db => db.OutboxMessages.CountAsync(m => m.ProcessedAt == null && m.DeadLetteredAt == null && m.NextAttemptAt <= DateTimeOffset.UtcNow.AddSeconds(1))) == 0)
            {
                return;
            }

            await Task.Delay(250);
        }
    }

    // ---- CA 2: só o espelho (aguardando vínculo, com reserva em nome do espelho) e pedido que nunca chegou a ser importado.

    [Fact]
    public async Task So_o_espelho_cancelado_libera_a_reserva_fecha_as_pendencias_e_fica_cancelado_sem_pedido_de_venda()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, item) = await _h.ProductAsync(A, 10);
        var linked = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, linked, product);
        var waiting = ChannelOrderHarness.Number();
        script.Orders[waiting] = _h.Order(waiting, seller, [ChannelOrderHarness.Line(linked, 2m, 100m), ChannelOrderHarness.Line("L" + ChannelOrderHarness.Number(), 1m, 50m)]);
        await _h.FetchAsync(A, account, waiting);
        var mirror = (await _h.MirrorAsync(A, account, waiting))!;
        mirror.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.AwaitingLink);
        (await _h.MirrorReservedAsync(A, mirror.Id, item)).Should().Be(2m, "a linha vinculada ficou reservada em nome do espelho");

        script.Orders[waiting] = script.Orders[waiting] with { Status = ChannelOrderStatus.Cancelled, CancelOrigin = ChannelCancelOrigin.Seller };
        await _h.FetchAsync(A, account, waiting);

        var after = (await _h.MirrorAsync(A, account, waiting))!;
        (after.ImportState, after.Status, after.CancelOrigin).Should().Be((ChannelOrderImportState.Cancelled, ChannelOrderStatus.Cancelled, (ChannelCancelOrigin?)ChannelCancelOrigin.Seller));
        after.CancelledAt.Should().NotBeNull();
        after.OpenPendingKinds().Should().BeEmpty();
        (await _h.MirrorReservedAsync(A, mirror.Id, item)).Should().Be(0m);
        (await _h.SalesOrderAsync(A, Key(seller, waiting))).Should().BeNull();

        // Nunca importado: o primeiro retrato já vem cancelado.
        var never = ChannelOrderHarness.Number();
        script.Orders[never] = _h.Order(never, seller, [ChannelOrderHarness.Line(linked, 1m, 100m)], ChannelOrderStatus.Cancelled);
        await _h.FetchAsync(A, account, never);
        var cancelled = (await _h.MirrorAsync(A, account, never))!;
        (cancelled.ImportState, cancelled.SalesOrderId).Should().Be((ChannelOrderImportState.Cancelled, (Guid?)null));
        (await _h.MirrorReservedAsync(A, cancelled.Id, item)).Should().Be(0m);
        (await _h.SalesOrderAsync(A, Key(seller, never))).Should().BeNull();
    }

    // ---- CA 3 e 10: aberto, com o motivo, o autor e o texto da linha do tempo; a reserva sai na mesma transação; OrderCancelled publicado; repetido, nada.

    [Fact]
    public async Task Aberto_cancelado_no_canal_grava_motivo_autor_e_texto_e_a_repeticao_nao_faz_nada()
    {
        var p = await PaidAsync(A, ChannelOrderStatus.PendingPayment);
        var order = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        order.Status.Should().Be(SalesOrderStatus.Open);
        (await _h.ReservedAsync(A, p.Item, p.Location)).Should().Be(2m);

        CancelInChannel(p);
        await _h.FetchAsync(A, p.Account, p.Id);

        var cancelled = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        (cancelled.Status, cancelled.CancelReason).Should().Be((SalesOrderStatus.Cancelled, "Cancelado no canal (comprador)"));
        var nickname = await _h.WithDbAsync(A, db => db.ChannelAccounts.AsNoTracking().Where(a => a.Id == p.Account).Select(a => a.Nickname).SingleAsync());
        var transition = (await SourceCancelsAsync(A, order.Id)).Should().ContainSingle().Subject;
        (transition.Reason, transition.ActorLabel, transition.ActorId).Should().Be(("Cancelado pelo comprador no canal", "Integração Canal de teste de pedidos (conta " + nickname + ")", (Guid?)null));
        (await _h.ReservedAsync(A, p.Item, p.Location)).Should().Be(0m, "a reserva sai na mesma transação");
        (await CancelledEventsAsync(order.Id))
            .Should().Be(1);
        var mirror = (await _h.MirrorAsync(A, p.Account, p.Id))!;
        (mirror.CancelOrigin, mirror.CancelledAt is not null).Should().Be((ChannelCancelOrigin.Buyer, true));

        // A mesma notícia de novo (reentrega): nada muda.
        await _h.FetchAsync(A, p.Account, p.Id);
        await _h.FetchAsync(A, p.Account, p.Id);
        (await SourceCancelsAsync(A, order.Id)).Should().HaveCount(1);
        (await CancelledEventsAsync(order.Id))
            .Should().Be(1, "cancelar pedido já cancelado não publica de novo");
    }

    // ---- CA 4 e 21: pago sem nota: venda estornada, estoque de volta, título cancelado sem baixa, nenhum dinheiro.

    [Fact]
    public async Task Pago_sem_nota_cancelado_estorna_a_venda_devolve_o_estoque_e_cancela_o_titulo_sem_mexer_no_dinheiro()
    {
        var p = await PaidAsync(A);
        await DrainAsync(A);
        var order = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        order.SaleId.Should().NotBeNull("o pedido pago virou venda");
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(18m, "a venda baixou 2");
        (await ReceivableAsync(A, order.Id))!.Status.Should().Be(ReceivableStatus.Open);
        var bankEntries = await _h.WithDbAsync(A, db => db.BankEntries.AsNoTracking().CountAsync());

        CancelInChannel(p, ChannelCancelOrigin.Channel);
        await _h.FetchAsync(A, p.Account, p.Id);
        await DrainAsync(A);

        var cancelled = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        (cancelled.Status, cancelled.CancelReason).Should().Be((SalesOrderStatus.Cancelled, "Cancelado no canal (canal)"));
        (await _h.WithDbAsync(A, db => db.Sales.AsNoTracking().Where(s => s.Id == order.SaleId).Select(s => s.Status).SingleAsync())).Should().Be(SaleStatus.Cancelled);
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(20m, "a baixa de estoque é estornada");
        var receivable = (await ReceivableAsync(A, order.Id))!;
        receivable.Status.Should().Be(ReceivableStatus.Cancelled, "cancelado sem baixa: documento com movimento não se apaga");
        (await _h.WithDbAsync(A, db => db.ReceivableSettlements.AsNoTracking().CountAsync(s => s.ReceivableId == receivable.Id))).Should().Be(0);
        (await _h.WithDbAsync(A, db => db.BankEntries.AsNoTracking().CountAsync())).Should().Be(bankEntries, "nenhum lançamento de caixa");
        (await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().CountAsync(r => r.OriginId == order.Id || r.OriginId == order.SaleId)))
            .Should().Be(1, "nenhum título novo (reembolso é do canal)");
        (await _h.MirrorAsync(A, p.Account, p.Id))!.OpenPendingKinds().Should().BeEmpty();
    }

    // ---- CA 5: envio pelo centro do canal: venda estornada e título cancelado sem movimento de estoque.

    [Fact]
    public async Task Envio_pelo_canal_cancelado_nao_mexe_no_estoque_do_local()
    {
        var p = await PaidAsync(A, fulfillment: ChannelOrderFulfillment.Channel);
        await DrainAsync(A);
        var order = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(20m, "nada sai do local da conta");
        var movements = await _h.WithDbAsync(A, db => db.StockMovements.AsNoTracking().CountAsync(m => m.ItemId == p.Item));

        CancelInChannel(p);
        await _h.FetchAsync(A, p.Account, p.Id);
        await DrainAsync(A);

        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(SalesOrderStatus.Cancelled);
        (await ReceivableAsync(A, order.Id))!.Status.Should().Be(ReceivableStatus.Cancelled);
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(20m, "nada volta ao local, porque nada saiu de lá");
        (await _h.WithDbAsync(A, db => db.StockMovements.AsNoTracking().CountAsync(m => m.ItemId == p.Item))).Should().Be(movements);
    }

    // ---- CA 7, 8, 17 e 21: nota autorizada. Nada muda sozinho; a tarefa mostra o prazo do Fiscal (dentro e vencido); concluir não toca na nota nem no pedido.

    [Fact]
    public async Task Com_nota_autorizada_nada_muda_sozinho_e_a_tarefa_mostra_o_prazo_do_fiscal()
    {
        var p = await PaidAsync(A);
        await DrainAsync(A);
        var order = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        var authorizedAt = _h.Clock.GetUtcNow().AddHours(-1);
        var invoice = await InvoiceAsync(A, order.Id, OutgoingInvoiceStatus.Authorized, authorizedAt);

        CancelInChannel(p);
        await _h.FetchAsync(A, p.Account, p.Id);
        await _h.FetchAsync(A, p.Account, p.Id);
        await DrainAsync(A);

        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(order.Status, "o pedido fica como está");
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(18m);
        (await ReceivableAsync(A, order.Id))!.Status.Should().Be(ReceivableStatus.Open);
        (await _h.WithDbAsync(A, db => db.OutgoingInvoices.AsNoTracking().Where(i => i.Id == invoice).Select(i => i.Status).SingleAsync()))
            .Should().Be(OutgoingInvoiceStatus.Authorized, "a nota nunca é cancelada pelo módulo");
        var mirror = (await _h.MirrorAsync(A, p.Account, p.Id))!;
        mirror.Pendings.Should().ContainSingle(x => x.Kind == ChannelOrderPendingKinds.CancelOrReturnInvoice && x.ResolvedAt == null, "uma tarefa só, mesmo relido de novo");

        // A tarefa: o prazo vem do Fiscal (24 h da autorização, padrão da configuração fiscal).
        var (ownerId, owner) = await _h.OwnerAsync(A);
        var row = await TaskRowAsync(owner, mirror.Id);
        var deadline = authorizedAt.AddHours(24);
        row.GetProperty("deadlineText").GetString().Should().Be(ChannelIncidentService.InvoiceDeadlineText(deadline, _h.Clock.GetUtcNow()).Text).And.StartWith("Dá para cancelar até ");
        row.GetProperty("invoiceId").GetGuid().Should().Be(invoice);
        Actions(row).Should().StartWith("cancel_invoice").And.Contain("mark_resolved");

        // Vencido: o texto e a ação principal mudam.
        await SetInvoiceAsync(A, invoice, OutgoingInvoiceStatus.Authorized, _h.Clock.GetUtcNow().AddDays(-3));
        row = await TaskRowAsync(owner, mirror.Id);
        row.GetProperty("deadlineText").GetString().Should().StartWith("O prazo para cancelar acabou em ");
        Actions(row).Should().StartWith("return_invoice");

        // Na Minha pauta, para quem tem fiscal.approve.
        var agenda = await ChannelOrderHarness.JsonAsync(await owner.GetAsync("/api/v1/me/agenda?categories=" + MarketplacesAgendaSource.InvoiceTasks));
        agenda.GetProperty("items").EnumerateArray().Should().Contain(i => i.GetProperty("category").GetString() == MarketplacesAgendaSource.InvoiceTasks);

        // CA 17: concluir grava quem e quando e não toca na nota, no pedido nem no estoque.
        var done = await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/incidents/tasks/{row.GetProperty("id").GetGuid()}/complete", null));
        done.GetProperty("nextStep").GetString().Should().Be("back_to_queue");
        var pending = await _h.WithDbAsync(A, db => db.ChannelOrderPendings.AsNoTracking().SingleAsync(x => x.ChannelOrderId == mirror.Id && x.Kind == ChannelOrderPendingKinds.CancelOrReturnInvoice));
        (pending.ResolvedBy, pending.ResolvedAt is not null).Should().Be(((Guid?)ownerId, true));
        (await _h.WithDbAsync(A, db => db.OutgoingInvoices.AsNoTracking().Where(i => i.Id == invoice).Select(i => i.Status).SingleAsync())).Should().Be(OutgoingInvoiceStatus.Authorized);
        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(order.Status);
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(18m);

        // Concluída por pessoa, a reconsulta não reabre.
        await _h.FetchAsync(A, p.Account, p.Id);
        (await _h.MirrorAsync(A, p.Account, p.Id))!.OpenPendingKinds().Should().NotContain(ChannelOrderPendingKinds.CancelOrReturnInvoice);
    }

    // ---- CA 9: nota em processamento (reconsulta reagendada) e nota cancelada por pessoa (tarefa fecha e o cancelamento é reaplicado).

    [Fact]
    public async Task Nota_em_processamento_reagenda_e_nota_cancelada_por_pessoa_fecha_a_tarefa_e_reaplica_o_cancelamento()
    {
        var p = await PaidAsync(A);
        await DrainAsync(A);
        var order = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        var invoice = await InvoiceAsync(A, order.Id, OutgoingInvoiceStatus.Processing, null);

        CancelInChannel(p);
        await _h.FetchAsync(A, p.Account, p.Id);

        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(order.Status);
        var mirror = (await _h.MirrorAsync(A, p.Account, p.Id))!;
        mirror.OpenPendingKinds().Should().NotContain(ChannelOrderPendingKinds.CancelOrReturnInvoice, "em processamento ainda não é tarefa");
        (await _h.RequestsAsync(A, p.Account)).Should().Contain(r => r.Kind == OrderSyncKinds.Fetch && r.Key == p.Id && r.Status == SyncRequestStatus.Pending
            && r.NotBefore > _h.Clock.GetUtcNow(), "a reconsulta volta depois da resposta da SEFAZ");

        // A SEFAZ autoriza e o prazo da releitura chega: ela vira tarefa.
        await SetInvoiceAsync(A, invoice, OutgoingInvoiceStatus.Authorized, _h.Clock.GetUtcNow());
        await _h.WithDbAsync(A, db => db.SyncRequests.Where(r => r.AccountId == p.Account && r.Status == SyncRequestStatus.Pending)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.NotBefore, _h.Clock.GetUtcNow().AddSeconds(-1))));
        await _h.RunAsync(A, p.Account);
        (await _h.MirrorAsync(A, p.Account, p.Id))!.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.CancelOrReturnInvoice);

        // A pessoa cancela a nota no Fiscal: o evento fecha a tarefa e a releitura cancela o pedido pelo caminho do CA 4.
        await SetInvoiceAsync(A, invoice, OutgoingInvoiceStatus.Cancelled, _h.Clock.GetUtcNow().AddMinutes(-5));
        await using (var scope = await _h.ScopeAsync(A))
        {
            await ActivatorUtilities.CreateInstance<ChannelOrderInvoiceCancelledConsumer>(scope.ServiceProvider).HandleAsync(
                new InvoiceCancelled(invoice, InvoiceType.NFe, null, null, BusinessTime.Today(_h.Clock), 0m, 300m, SaleId: order.SaleId), CancellationToken.None);
        }

        (await _h.MirrorAsync(A, p.Account, p.Id))!.OpenPendingKinds().Should().NotContain(ChannelOrderPendingKinds.CancelOrReturnInvoice);
        await _h.RunAsync(A, p.Account);
        await DrainAsync(A);
        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(SalesOrderStatus.Cancelled);
        (await ReceivableAsync(A, order.Id))!.Status.Should().Be(ReceivableStatus.Cancelled);
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(20m);
    }

    // ---- CA 10: corrida. Dois cancelamentos ao mesmo tempo no mesmo pedido: um vence, o outro vê o pedido já cancelado.

    [Fact]
    public async Task Dois_cancelamentos_ao_mesmo_tempo_so_um_vence()
    {
        var p = await PaidAsync(A, ChannelOrderStatus.PendingPayment);
        var order = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        CancelInChannel(p);
        await _h.WithDbAsync(A, db => db.ChannelOrders.Where(o => o.AccountId == p.Account && o.ExternalId == p.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, ChannelOrderStatus.Cancelled)));
        var account = await _h.WithDbAsync(A, db => db.ChannelAccounts.AsNoTracking().Where(a => a.Id == p.Account)
            .Select(a => new ChannelOrderAccount(a.Id, a.Channel, a.SellerId, a.ImportOrdersEnabled, a.ImportOrdersEnabledAt, a.StoreId, a.StockLocationId)).SingleAsync());

        async Task<bool> ApplyAsync()
        {
            try
            {
                await using var scope = await _h.ScopeAsync(A);
                await scope.ServiceProvider.GetRequiredService<ChannelOrderCancellation>().ApplyAsync(account, p.Id, CancellationToken.None);
                return true;
            }
            catch (Exception e) when (e is ChannelOrderImportException or DbUpdateConcurrencyException)
            {
                // A perdedora volta pela fila e é reavaliada na próxima reconsulta.
                return false;
            }
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(ApplyAsync)));
        results.Should().Contain(true);

        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(SalesOrderStatus.Cancelled);
        (await SourceCancelsAsync(A, order.Id)).Should().HaveCount(1, "só uma ação vence");
        (await _h.ReservedAsync(A, p.Item, p.Location)).Should().Be(0m);
    }

    // ---- CA 12: cancelado no ERP: "Cancelar no canal" com "Já fiz"; a reconsulta fecha se o canal mostra o cancelamento e reabre se não.

    [Fact]
    public async Task Cancelado_no_erp_abre_cancelar_no_canal_e_a_reconsulta_fecha_ou_reabre()
    {
        var p = await PaidAsync(A, ChannelOrderStatus.PendingPayment);
        var order = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        await _h.WithDbAsync(A, db => db.SalesOrders.Where(o => o.Id == order.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, SalesOrderStatus.Cancelled)));
        await using (var scope = await _h.ScopeAsync(A))
        {
            await ActivatorUtilities.CreateInstance<ChannelOrderCancelledConsumer>(scope.ServiceProvider).HandleAsync(
                new OrderCancelled(order.Id, order.Number, SalesOrderOrigin.Marketplace, null, order.ExternalId, SalesOrderStatus.Cancelled, order.Total, _h.Clock.GetUtcNow()),
                CancellationToken.None);
        }

        var mirror = (await _h.MirrorAsync(A, p.Account, p.Id))!;
        var (ownerId, owner) = await _h.OwnerAsync(A);
        var page = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/pendings?channelOrderId={mirror.Id}"));
        var pending = page.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("kind").GetString() == ChannelOrderPendingKinds.CancelInChannel);
        Actions(pending).Should().StartWith(["cancel_in_channel", "done"]);
        pending.GetProperty("panelUrl").GetString().Should().StartWith("https://vendas.canal-teste.invalid/pedidos/");
        var id = pending.GetProperty("id").GetGuid();

        // "Já fiz" e o canal ainda mostra o pedido ativo: reabre.
        (await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/pendings/{id}/done", null))).GetProperty("awaitingChannel").GetBoolean().Should().BeTrue();
        await _h.RunAsync(A, p.Account);
        var reopened = await _h.WithDbAsync(A, db => db.ChannelOrderPendings.AsNoTracking().SingleAsync(x => x.Id == id));
        (reopened.ResolvedAt, reopened.DoneBy, reopened.ReopenedAt is not null).Should().Be((null, (Guid?)ownerId, true));

        // "Já fiz" e o canal mostra o cancelamento: fecha. O pedido de venda não é cancelado duas vezes.
        await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/pendings/{id}/done", null));
        CancelInChannel(p, ChannelCancelOrigin.Seller);
        await _h.RunAsync(A, p.Account);
        (await _h.WithDbAsync(A, db => db.ChannelOrderPendings.AsNoTracking().SingleAsync(x => x.Id == id))).ResolvedAt.Should().NotBeNull();
        (await SourceCancelsAsync(A, order.Id)).Should().BeEmpty("o pedido de venda já estava cancelado");
    }

    // ---- CA 20: aviso forjado de cancelamento não cancela nada; só a reconsulta com a credencial da conta dona vale.

    [Fact]
    public async Task Aviso_forjado_de_cancelamento_nao_cancela_nada()
    {
        var p = await PaidAsync(A, ChannelOrderStatus.PendingPayment);
        var before = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;

        // O aviso só enfileira a reconsulta; o canal mostra o pedido ativo.
        await _h.FetchAsync(A, p.Account, p.Id, SyncRequestOrigin.Webhook);

        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(before.Status);
        (await _h.MirrorAsync(A, p.Account, p.Id))!.Status.Should().NotBe(ChannelOrderStatus.Cancelled);
        (await _h.ReservedAsync(A, p.Item, p.Location)).Should().Be(2m);
    }

    internal static List<string> Actions(System.Text.Json.JsonElement row) => [.. row.GetProperty("actions").EnumerateArray().Select(a => a.GetString()!)];

    private static async Task<System.Text.Json.JsonElement> TaskRowAsync(HttpClient client, Guid channelOrderId)
    {
        var view = await ChannelOrderHarness.JsonAsync(await client.GetAsync($"/api/v1/marketplaces/orders/{channelOrderId}/incidents"));
        return view.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("kind").GetString() == ChannelOrderPendingKinds.CancelOrReturnInvoice);
    }
}
