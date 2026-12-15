using System.Net;
using System.Net.Http.Json;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Fiscal.Contracts;
using BemAqui.Fiscal.Domain;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.Sales.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00k1, revisão de segurança do PR: depois do envio (A1) e devolvido (A2) nada é estornado sem a pessoa; a parcial decidida por pessoa não volta (M1); a nota
/// cancelada no Fiscal sempre traz a releitura (M2).
/// </summary>
public partial class ChannelCancellationTests
{
    private const string SalesOrders = "/api/v1/sales/orders";

    /// <summary>
    /// Separa o pedido de venda pelo Vendas e o deixa enviado. Pedido de canal não envia sem nota (VND-02b-2) e, com a nota autorizada, o cancelamento vira
    /// tarefa do Fiscal; o enviado sem nota ativa é o pedido cuja nota foi cancelada depois do envio (o envio não volta o pedido). O envio não mexe no estoque
    /// (a baixa é da venda), então gravar o estado direto é fiel ao caminho real.
    /// </summary>
    private async Task ShipAsync(HttpClient owner, Guid salesOrderId)
    {
        var order = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"{SalesOrders}/{salesOrderId}"));
        await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"{SalesOrders}/{salesOrderId}/pick", new { version = order.GetProperty("version").GetUInt32() }));
        var now = _h.Clock.GetUtcNow();
        (await _h.WithDbAsync(A, db => db.SalesOrders.Where(o => o.Id == salesOrderId && o.Status == SalesOrderStatus.Picked).ExecuteUpdateAsync(u => u
            .SetProperty(o => o.Status, SalesOrderStatus.Shipped).SetProperty(o => o.ShippedAt, (DateTimeOffset?)now)
            .SetProperty(o => o.ShippingMethod, (SalesOrderShippingMethod?)SalesOrderShippingMethod.Carrier).SetProperty(o => o.TrackingCode, "BR123456789"))))
            .Should().Be(1);
    }

    private static async Task<System.Text.Json.JsonElement> RowOfKindAsync(HttpClient client, Guid channelOrderId, string kind)
    {
        var view = await ChannelOrderHarness.JsonAsync(await client.GetAsync($"/api/v1/marketplaces/orders/{channelOrderId}/incidents"));
        return view.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("kind").GetString() == kind);
    }

    private Task<int> NeedsActionAsync(Tenant tenant) =>
        _h.WithDbAsync(tenant, db => db.OutboxMessages.AsNoTracking().CountAsync(m => m.Type.Contains("ChannelOrderNeedsAction")));

    // ---- A1: cancelado no canal depois do envio. Saldo e disponível não mudam até a pessoa confirmar; confirmado, a entrada acontece uma vez só.

    [Fact]
    public async Task Cancelado_depois_do_envio_nao_mexe_no_estoque_ate_a_pessoa_confirmar_e_a_entrada_acontece_uma_vez()
    {
        var p = await PaidAsync(A);
        await DrainAsync(A);
        var order = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        var (ownerId, owner) = await _h.OwnerAsync(A);
        await ShipAsync(owner, order.Id);
        await DrainAsync(A);
        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(SalesOrderStatus.Shipped);
        var onHand = await OnHandAsync(A, p.Item, p.Location);
        var reserved = await _h.ReservedAsync(A, p.Item, p.Location);

        CancelInChannel(p);
        await _h.FetchAsync(A, p.Account, p.Id);
        await _h.FetchAsync(A, p.Account, p.Id);
        await DrainAsync(A);

        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(SalesOrderStatus.Shipped, "depois do envio nada é estornado sozinho");
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(onHand, "o saldo não muda até a confirmação");
        (await _h.ReservedAsync(A, p.Item, p.Location)).Should().Be(reserved, "o disponível publicado também não");
        (await ReceivableAsync(A, order.Id))!.Status.Should().Be(ReceivableStatus.Open, "o título só cai depois do estorno");
        var mirror = (await _h.MirrorAsync(A, p.Account, p.Id))!;
        mirror.Pendings.Should().ContainSingle(x => x.Kind == ChannelOrderPendingKinds.ConfirmCancellation && x.ResolvedAt == null, "uma tarefa só, mesmo relido de novo");

        var row = await RowOfKindAsync(owner, mirror.Id, ChannelOrderPendingKinds.ConfirmCancellation);
        row.GetProperty("title").GetString().Should().Be("Confirmar cancelamento / receber a devolução");
        Actions(row).Should().StartWith("confirm_cancel");
        (row.GetProperty("notice").GetString() + mirror.Pendings.Single(x => x.Kind == ChannelOrderPendingKinds.ConfirmCancellation).Detail)
            .Should().NotContainEquivalentOf("ajuste de estoque", "a entrada vem pelo estorno confirmado");
        var taskId = row.GetProperty("id").GetGuid();

        // "Marcar como resolvida" não serve: só o "Confirmar cancelamento" fecha a tarefa. Quem só edita os Canais, sem poder cancelar pedido de venda, é recusado.
        (await owner.PostAsync($"/api/v1/marketplaces/incidents/tasks/{taskId}/complete", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var editor = await _h.UserAsync(A, "marketplaces.view,marketplaces.edit");
        (await editor.PostAsync($"/api/v1/marketplaces/incidents/tasks/{taskId}/confirm-cancel", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(onHand);

        var confirmed = await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/incidents/tasks/{taskId}/confirm-cancel", null));
        confirmed.GetProperty("nextStep").GetString().Should().Be("view_order");
        await DrainAsync(A);

        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(SalesOrderStatus.Cancelled);
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(onHand + 2m, "a mercadoria volta pelo estorno");
        (await ReceivableAsync(A, order.Id))!.Status.Should().Be(ReceivableStatus.Cancelled);
        var pending = await _h.WithDbAsync(A, db => db.ChannelOrderPendings.AsNoTracking().SingleAsync(x => x.Id == taskId));
        (pending.ResolvedBy, pending.ResolvedAt is not null).Should().Be(((Guid?)ownerId, true), "quem confirmou fica gravado");
        (await SourceCancelsAsync(A, order.Id)).Should().ContainSingle().Which.ActorId.Should().Be(ownerId);

        // Repetição: o segundo clique e a releitura não estornam de novo.
        (await owner.PostAsync($"/api/v1/marketplaces/incidents/tasks/{taskId}/confirm-cancel", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        await _h.FetchAsync(A, p.Account, p.Id);
        await DrainAsync(A);
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(onHand + 2m, "a entrada acontece exatamente uma vez");
    }

    // ---- A2: devolvido no canal depois de pago. Vira a tarefa; o título não é cancelado enquanto a venda não for estornada.

    [Fact]
    public async Task Devolvido_depois_de_pago_abre_a_tarefa_e_nao_cancela_o_titulo_antes_do_estorno()
    {
        var p = await PaidAsync(A);
        await DrainAsync(A);
        var order = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        var onHand = await OnHandAsync(A, p.Item, p.Location);

        p.Script.Orders[p.Id] = p.Script.Orders[p.Id] with { Status = ChannelOrderStatus.Returned };
        await _h.FetchAsync(A, p.Account, p.Id);
        await DrainAsync(A);

        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(order.Status, "devolvido não estorna sozinho");
        (await ReceivableAsync(A, order.Id))!.Status.Should().Be(ReceivableStatus.Open, "o título fica até o estorno");
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(onHand);
        var mirror = (await _h.MirrorAsync(A, p.Account, p.Id))!;
        var task = mirror.Pendings.Single(x => x.Kind == ChannelOrderPendingKinds.ConfirmCancellation && x.ResolvedAt == null);
        task.Detail.Should().StartWith("Devolvido no canal: confira a devolução");

        var (_, owner) = await _h.OwnerAsync(A);
        await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/incidents/tasks/{task.Id}/confirm-cancel", null));
        await DrainAsync(A);
        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(SalesOrderStatus.Cancelled);
        (await ReceivableAsync(A, order.Id))!.Status.Should().Be(ReceivableStatus.Cancelled, "estornada a venda, o título cai sem baixa");
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(onHand + 2m);
    }

    // ---- M1: a parcial concluída por pessoa não volta na releitura nem gera aviso; com o pedido de venda cancelado, nem abre.

    [Fact]
    public async Task Cancelamento_parcial_concluido_por_pessoa_nao_reabre_e_nao_abre_com_o_pedido_de_venda_cancelado()
    {
        var p = await PaidAsync(A);
        await DrainAsync(A);
        var partialId = "P" + ChannelOrderHarness.Number();
        var now = _h.Clock.GetUtcNow();
        p.Script.Orders[p.Id] = p.Script.Orders[p.Id] with
        {
            Incidents = [new(ChannelIncidentKinds.PartialCancellation, partialId, "Closed", "refunded", 150m, now.AddHours(-1), now.AddMinutes(-30))],
        };
        await _h.FetchAsync(A, p.Account, p.Id);
        var mirror = (await _h.MirrorAsync(A, p.Account, p.Id))!;
        var partial = mirror.Pendings.Single(x => x.Kind == ChannelOrderPendingKinds.PartialCancellation && x.ResolvedAt == null);

        var (_, owner) = await _h.OwnerAsync(A);
        await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/incidents/tasks/{partial.Id}/complete", null));
        var notices = await NeedsActionAsync(A);
        await _h.FetchAsync(A, p.Account, p.Id);
        await _h.FetchAsync(A, p.Account, p.Id);
        (await _h.MirrorAsync(A, p.Account, p.Id))!.OpenPendingKinds().Should().NotContain(ChannelOrderPendingKinds.PartialCancellation, "a pessoa já decidiu");
        (await NeedsActionAsync(A)).Should().Be(notices, "a releitura igual não avisa de novo");

        // Outro pedido, com o pedido de venda já cancelado: a parcial nem abre.
        var q = await PaidAsync(A);
        await DrainAsync(A);
        var sales = (await _h.SalesOrderAsync(A, Key(q.Seller, q.Id)))!;
        await _h.WithDbAsync(A, db => db.SalesOrders.Where(o => o.Id == sales.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, SalesOrderStatus.Cancelled)));
        q.Script.Orders[q.Id] = q.Script.Orders[q.Id] with
        {
            Incidents = [new(ChannelIncidentKinds.PartialCancellation, "P" + ChannelOrderHarness.Number(), "Closed", "refunded", 150m, now.AddHours(-1), now.AddMinutes(-30))],
        };
        await _h.FetchAsync(A, q.Account, q.Id);
        (await _h.MirrorAsync(A, q.Account, q.Id))!.Pendings.Should().NotContain(x => x.Kind == ChannelOrderPendingKinds.PartialCancellation);
    }

    // ---- M2: a nota cancelada no Fiscal traz a releitura mesmo com a tarefa da nota já concluída por pessoa.

    [Fact]
    public async Task Nota_cancelada_com_a_tarefa_ja_concluida_ainda_traz_a_releitura()
    {
        var p = await PaidAsync(A);
        await DrainAsync(A);
        var order = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        var invoice = await InvoiceAsync(A, order.Id, OutgoingInvoiceStatus.Authorized, _h.Clock.GetUtcNow().AddHours(-1));
        CancelInChannel(p);
        await _h.FetchAsync(A, p.Account, p.Id);
        var mirror = (await _h.MirrorAsync(A, p.Account, p.Id))!;
        var task = mirror.Pendings.Single(x => x.Kind == ChannelOrderPendingKinds.CancelOrReturnInvoice && x.ResolvedAt == null);
        var (_, owner) = await _h.OwnerAsync(A);
        await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/incidents/tasks/{task.Id}/complete", null));

        await SetInvoiceAsync(A, invoice, OutgoingInvoiceStatus.Cancelled, _h.Clock.GetUtcNow().AddMinutes(-5));
        await using (var scope = await _h.ScopeAsync(A))
        {
            await ActivatorUtilities.CreateInstance<ChannelOrderInvoiceCancelledConsumer>(scope.ServiceProvider).HandleAsync(
                new InvoiceCancelled(invoice, InvoiceType.NFe, null, null, BusinessTime.Today(_h.Clock), 0m, 300m, SaleId: order.SaleId), CancellationToken.None);
        }

        (await _h.RequestsAsync(A, p.Account)).Should().Contain(r => r.Kind == OrderSyncKinds.Fetch && r.Key == p.Id && r.Status == SyncRequestStatus.Pending
            && r.NotBefore <= _h.Clock.GetUtcNow(), "a releitura entra na fila sem esperar");
        await _h.RunAsync(A, p.Account);
        await DrainAsync(A);
        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(SalesOrderStatus.Cancelled);
        (await ReceivableAsync(A, order.Id))!.Status.Should().Be(ReceivableStatus.Cancelled);
    }
}
