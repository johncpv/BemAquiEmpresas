using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using BemAqui.Fiscal.Contracts;
using BemAqui.Integration.Tests.Tenancy;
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
/// Fiscal de teste da emissão em conjunto (MKT-00p): a prévia diz "sai" para todo pedido que chega (o que o canal segura não chega), a emissão autoriza, e o XML
/// autorizado vem do que o teste montou. O fluxo real (FIS-03a, intermediador, IDOR, parada) está em <c>SalesOrderTests.InvoiceBatch</c>.
/// </summary>
internal sealed class ScriptedSalesOrderInvoicing : ISalesOrderInvoicing
{
    public ConcurrentDictionary<Guid, (Guid SalesOrderId, AuthorizedInvoiceXml Xml)> Xml { get; } = new();

    public ConcurrentQueue<Guid> Previewed { get; } = new();

    public ConcurrentQueue<Guid> Issued { get; } = new();

    /// <summary>MKT-00p2: pedidos de venda que a prévia recusa (com o motivo), como o DIFAL ou a falta de endereço.</summary>
    public ConcurrentDictionary<Guid, string> Refuse { get; } = new();

    /// <summary>MKT-00p2: pedidos de venda cuja emissão a SEFAZ rejeita.</summary>
    public ConcurrentDictionary<Guid, bool> Reject { get; } = new();

    public Task<SalesInvoicePreview> PreviewAsync(IReadOnlyList<Guid> salesOrderIds, CancellationToken cancellationToken = default)
    {
        foreach (var id in salesOrderIds)
        {
            Previewed.Enqueue(id);
        }

        var items = salesOrderIds.Select(id => Refuse.TryGetValue(id, out var reason)
            ? new SalesInvoicePreviewItem(id, "PV-" + id.ToString("N")[..6], Guid.NewGuid(), 1, 300m, false, reason, null, null, false)
            : new SalesInvoicePreviewItem(id, "PV-" + id.ToString("N")[..6], Guid.NewGuid(), 1, 300m, true, null, null, null, false)).ToList();
        return Task.FromResult(new SalesInvoicePreview(items, items.Count, items.Sum(i => i.Total), false, null));
    }

    public Task<SalesInvoiceBatchResult> IssueAsync(IReadOnlyList<SalesInvoiceIssueItem> items, CancellationToken cancellationToken = default)
    {
        foreach (var item in items)
        {
            Issued.Enqueue(item.SalesOrderId);
        }

        return Task.FromResult(new SalesInvoiceBatchResult(
            [.. items.Select(i => Reject.ContainsKey(i.SalesOrderId)
                ? new SalesInvoiceIssueResult(i.SalesOrderId, i.InvoiceId, SalesInvoiceIssueOutcome.Rejected, null, "Rejeitada.")
                : new SalesInvoiceIssueResult(i.SalesOrderId, i.InvoiceId, SalesInvoiceIssueOutcome.Authorized, "NF-e 1/1", "Autorizada."))], false, null));
    }

    public Task<AuthorizedInvoiceXml?> AuthorizedXmlAsync(Guid salesOrderId, Guid invoiceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Xml.TryGetValue(invoiceId, out var x) && x.SalesOrderId == salesOrderId ? x.Xml : null);
}

/// <summary>
/// MKT-00p, integração (Testcontainers, conector de teste e Fiscal de teste; nenhum canal real): a etapa do pedido na lista, "Emitir a nota a partir de" e o CNPJ do
/// intermediador na conta, a prévia que tira o pedido com produto genérico, os limites do conjunto, e a entrega da nota ao canal pela fila (aceita, recusada com
/// pendência e reenvio, "já enviada", "não precisa", homologação nunca sai, cancelada depois de entregue). O XML só passa em memória: nem fila, nem resposta.
/// </summary>
public class ChannelInvoiceTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Canary = "CANARIO-XML-MKT00P";

    /// <summary>CNPJ de exemplo com dígitos válidos (não é de parceiro algum).</summary>
    private const string ValidCnpj = "11222333000181";

    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private ScriptedSalesOrderInvoicing Fiscal => _h.Factory.Services.GetRequiredService<ScriptedSalesOrderInvoicing>();

    /// <summary>Pedido pago de 2 × 150, vinculado, com estoque, importado (vira pedido de venda pago).</summary>
    private async Task<(Guid Account, OrderScript Script, string Id, ChannelOrder Mirror)> ImportedAsync(Tenant tenant, string channel = ChannelOrderHarness.Channel)
    {
        var (account, seller, script) = await _h.AccountAsync(tenant, channel);
        var (product, _) = await _h.ProductAsync(tenant, 20);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(tenant, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 150m)]);
        await _h.FetchAsync(tenant, account, id);
        var mirror = (await _h.MirrorAsync(tenant, account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported);
        mirror.SalesOrderId.Should().NotBeNull();
        return (account, script, id, mirror);
    }

    private static string AccessKey() =>
        string.Concat(Enumerable.Range(0, 44).Select(_ => Random.Shared.Next(10).ToString(CultureInfo.InvariantCulture)));

    private static OrderInvoiced Invoiced(ChannelOrder mirror) =>
        new(mirror.SalesOrderId!.Value, "PV-1", SalesOrderOrigin.Marketplace, null, null, SalesOrderStatus.Invoiced, 300m, DateTimeOffset.UtcNow);

    /// <summary>O consumidor com o banco real e o contrato de notas do Fiscal de teste (a nota do pedido é a <paramref name="summary"/>).</summary>
    private async Task ConsumeAsync(Tenant tenant, OutgoingInvoiceSummary? summary, Func<ChannelInvoiceConsumer, Task> act)
    {
        await using var scope = await _h.ScopeAsync(tenant);
        var invoices = DispatchProxy.Create<IOutgoingInvoices, OrderInvoices>();
        ((OrderInvoices)(object)invoices).Summary = summary;
        await act(ActivatorUtilities.CreateInstance<ChannelInvoiceConsumer>(scope.ServiceProvider, invoices));
    }

    private static OutgoingInvoiceSummary Summary(Guid id, string key, string environment = "Production", bool outside = false) =>
        new(id, InvoiceType.NFe, "Authorized", 1, 7, key, null, null, null, DateOnly.FromDateTime(DateTime.UtcNow), 300m, environment, "/x", IssuedOutside: outside);

    /// <summary>Contrato de notas do Fiscal de teste: só <c>ForSalesOrderAsync</c> (a nota de produção do pedido).</summary>
    public class OrderInvoices : DispatchProxy
    {
        public OutgoingInvoiceSummary? Summary { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name == nameof(IOutgoingInvoices.ForSalesOrderAsync) && args is [Guid, CancellationToken]
            ? Task.FromResult(Summary)
            : throw new NotSupportedException(targetMethod?.Name);
    }

    /// <summary>Nota autorizada de produção do pedido, com o XML montado no Fiscal de teste.</summary>
    private (Guid InvoiceId, string Key) AuthorizedXml(ChannelOrder mirror)
    {
        var invoiceId = Guid.NewGuid();
        var key = AccessKey();
        Fiscal.Xml[invoiceId] = (mirror.SalesOrderId!.Value, new AuthorizedInvoiceXml(invoiceId, key, Encoding.UTF8.GetBytes($"<nfeProc>{Canary}</nfeProc>")));
        return (invoiceId, key);
    }

    private static async Task<HashSet<Guid>> StageIdsAsync(HttpClient client, Guid account, string stage)
    {
        var page = await ChannelOrderHarness.JsonAsync(await client.GetAsync($"/api/v1/marketplaces/orders/by-stage?stage={stage}&accountId={account}&pageSize=100"));
        return [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];
    }

    // ---- CA 3 e 4: a etapa na lista e "Emitir a nota a partir de"; o intermediador sai da conta.

    [Fact]
    public async Task Pedido_pago_fica_em_emitir_nota_e_a_conta_decide_a_partir_de_quando_e_o_intermediador()
    {
        var (account, _, _, mirror) = await ImportedAsync(A);
        var (_, _, owner) = await _h.ReadyAsync(A);

        (await StageIdsAsync(owner, account, "ToInvoice")).Should().Contain(mirror.Id, "padrão: emitir a partir de \"pago no canal\"");
        var counts = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/orders/stages?accountId={account}"));
        (counts.GetProperty("toInvoice").GetInt32(), counts.GetProperty("toPick").GetInt32(), counts.GetProperty("max").GetInt32()).Should().Be((1, 0, 50));

        var parameters = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/invoice-parameters"));
        (parameters.GetProperty("invoiceFrom").GetString(), parameters.GetProperty("intermediaryCnpj").ValueKind, parameters.GetProperty("sellerId").GetString())
            .Should().Be(("Paid", JsonValueKind.Null, "Loja Teste"));
        var version = parameters.GetProperty("version").GetUInt32();

        // Sem o CNPJ do intermediador, o Fiscal não acha intermediador (e segura a nota de marketplace).
        await using (var scope = await _h.ScopeAsync(A))
        {
            var provider = scope.ServiceProvider.GetServices<ISaleIntermediaries>().OfType<ChannelSaleIntermediaries>().Single();
            (await provider.ForSalesOrderAsync(mirror.SalesOrderId!.Value)).Should().BeNull();
        }

        var invalid = await owner.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/invoice-parameters", new { invoiceFrom = "Picked", intermediaryCnpj = "11222333000180", version });
        invalid.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "CNPJ com dígito errado");
        var viewer = await _h.UserAsync(A, "marketplaces.view");
        (await viewer.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/invoice-parameters", new { invoiceFrom = "Picked", intermediaryCnpj = ValidCnpj, version }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "mudar a regra da nota é marketplaces.edit");

        // Revisão: o CNPJ vai na NF-e; mudá-lo pede também fiscal.edit (a regra "a partir de" não).
        var channelEditor = await _h.UserAsync(A, "marketplaces.view,marketplaces.edit");
        (await channelEditor.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/invoice-parameters", new { invoiceFrom = "Paid", intermediaryCnpj = ValidCnpj, version }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ChannelOrderHarness.JsonAsync(await channelEditor.GetAsync($"/api/v1/marketplaces/accounts/{account}/invoice-parameters")))
            .GetProperty("canEditIntermediary").GetBoolean().Should().BeFalse();

        var saved = await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/invoice-parameters",
            new { invoiceFrom = "Picked", intermediaryCnpj = "11.222.333/0001-81", version }));
        (saved.GetProperty("invoiceFrom").GetString(), saved.GetProperty("intermediaryCnpj").GetString()).Should().Be(("Picked", ValidCnpj));
        (await owner.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/invoice-parameters", new { invoiceFrom = "Paid", intermediaryCnpj = ValidCnpj, version }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "versão antiga");

        (await StageIdsAsync(owner, account, "ToPick")).Should().Contain(mirror.Id, "\"separado\": o pedido pago espera a separação");
        (await StageIdsAsync(owner, account, "ToInvoice")).Should().NotContain(mirror.Id);

        await using (var scope = await _h.ScopeAsync(A))
        {
            var provider = scope.ServiceProvider.GetServices<ISaleIntermediaries>().OfType<ChannelSaleIntermediaries>().Single();
            (await provider.ForSalesOrderAsync(mirror.SalesOrderId!.Value)).Should().Be(new SaleIntermediary(ValidCnpj, "Loja Teste"));
            (await provider.InvoiceRefusalAsync(mirror.SalesOrderId!.Value)).Should().BeNull();
        }
    }

    // ---- CA 5 a 8 e revisão M5 da MKT-00j2: a prévia tira o pedido com produto genérico; limites do conjunto; duas permissões.

    [Fact]
    public async Task Previa_tira_o_pedido_com_produto_generico_e_o_conjunto_tem_limites()
    {
        var (_, _, _, normal) = await ImportedAsync(A);
        var (_, _, _, generic) = await ImportedAsync(A);
        var (_, _, owner) = await _h.ReadyAsync(A);
        await _h.WithDbAsync(A, async db =>
        {
            var order = await db.ChannelOrders.Include(o => o.Pendings).SingleAsync(o => o.Id == generic.Id);
            order.OpenPending(ChannelOrderPendingKinds.GenericLine, "Título do anúncio", null, DateTimeOffset.UtcNow);
            return await db.SaveChangesAsync();
        });

        var preview = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync("/api/v1/marketplaces/orders/invoices/preview", new { orderIds = new[] { normal.Id, generic.Id } }));
        var items = preview.GetProperty("items").EnumerateArray().ToList();
        items[0].GetProperty("ok").GetBoolean().Should().BeTrue();
        (items[1].GetProperty("ok").GetBoolean(), items[1].GetProperty("reason").GetString(), items[1].GetProperty("action").GetString())
            .Should().Be((false, ChannelInvoiceService.GenericLineRefusal, "Trocar o produto genérico pelo real"));
        (preview.GetProperty("readyCount").GetInt32(), preview.GetProperty("readyTotal").GetDecimal()).Should().Be((1, 300m));
        Fiscal.Previewed.Should().Contain(normal.SalesOrderId!.Value).And.NotContain(generic.SalesOrderId!.Value, "o que o canal segura nem chega ao Fiscal");

        var issued = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync("/api/v1/marketplaces/orders/invoices/issue",
            new { items = new[] { new { orderId = generic.Id, invoiceId = Guid.NewGuid(), version = 1u } } }));
        (issued.GetProperty("items")[0].GetProperty("outcome").GetString(), issued.GetProperty("items")[0].GetProperty("message").GetString())
            .Should().Be(("Failed", ChannelInvoiceService.GenericLineRefusal));
        Fiscal.Issued.Should().NotContain(generic.SalesOrderId!.Value);

        // A emissão uma a uma (Fiscal) também segura: o provedor do canal responde a recusa.
        await using (var scope = await _h.ScopeAsync(A))
        {
            var provider = scope.ServiceProvider.GetServices<ISaleIntermediaries>().OfType<ChannelSaleIntermediaries>().Single();
            (await provider.InvoiceRefusalAsync(generic.SalesOrderId!.Value)).Should().Be(ChannelInvoiceService.GenericLineRefusal);
        }

        async Task<JsonElement> RefusedAsync(object body, HttpStatusCode status) =>
            await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync("/api/v1/marketplaces/orders/invoices/preview", body), status);

        await RefusedAsync(new { orderIds = Array.Empty<Guid>() }, HttpStatusCode.UnprocessableEntity);
        await RefusedAsync(new { orderIds = new[] { normal.Id, normal.Id } }, HttpStatusCode.UnprocessableEntity);
        (await RefusedAsync(new { orderIds = Enumerable.Range(0, 51).Select(_ => Guid.NewGuid()).ToArray() }, HttpStatusCode.UnprocessableEntity))
            .GetProperty("code").GetString().Should().Be("invoice_batch_too_large");
        await RefusedAsync(new { orderIds = new[] { normal.Id, Guid.NewGuid() } }, HttpStatusCode.NotFound);
        var sameInvoice = Guid.NewGuid();
        (await owner.PostAsJsonAsync("/api/v1/marketplaces/orders/invoices/issue", new { items = new[]
        {
            new { orderId = normal.Id, invoiceId = sameInvoice, version = 1u }, new { orderId = generic.Id, invoiceId = sameInvoice, version = 1u },
        } })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "a mesma nota duas vezes");

        var viewer = await _h.UserAsync(A, "marketplaces.view");
        (await viewer.PostAsJsonAsync("/api/v1/marketplaces/orders/invoices/preview", new { orderIds = new[] { normal.Id } }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "emitir nota pede também fiscal.create");
    }

    // ---- CA 13 a 15: a nota autorizada de produção vai ao canal pela fila, uma vez; homologação nunca sai; o XML não fica em lugar algum.

    [Fact]
    public async Task Nota_autorizada_de_producao_vai_ao_canal_uma_vez_e_o_xml_so_passa_em_memoria()
    {
        var (account, script, id, mirror) = await ImportedAsync(A);
        var (_, _, owner) = await _h.ReadyAsync(A);
        var (invoiceId, key) = AuthorizedXml(mirror);

        await ConsumeAsync(A, Summary(invoiceId, key, "Homologation"), c => c.HandleAsync(Invoiced(mirror), CancellationToken.None));
        (await _h.MirrorAsync(A, account, id))!.InvoiceSendStatus.Should().BeNull("nota de homologação nunca sai do ERP");

        await ConsumeAsync(A, Summary(invoiceId, key), c => c.HandleAsync(Invoiced(mirror), CancellationToken.None));
        await ConsumeAsync(A, Summary(invoiceId, key), c => c.HandleAsync(Invoiced(mirror), CancellationToken.None));
        var requests = (await _h.RequestsAsync(A, account)).Where(r => r.Kind == OrderSyncKinds.Invoice).ToList();
        requests.Should().ContainSingle().Which.Key.Should().Be(id);
        requests[0].Payload.Should().NotContain(Canary).And.NotContain(key, "a fila leva só a chave do pedido");
        (await _h.MirrorAsync(A, account, id))!.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.Pending);
        (await StageIdsAsync(owner, account, "AwaitingChannel")).Should().Contain(mirror.Id);

        await _h.RunAsync(A, account);
        script.InvoicesSent.Should().ContainSingle().Which.Should().Be((id, key, Encoding.UTF8.GetByteCount($"<nfeProc>{Canary}</nfeProc>")));
        var after = (await _h.MirrorAsync(A, account, id))!;
        (after.InvoiceSendStatus, after.InvoiceAccessKey, after.InvoiceAcceptedAt is not null).Should().Be((ChannelInvoiceSendStatus.Accepted, key, true));

        var detail = await owner.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}");
        var body = await detail.Content.ReadAsStringAsync();
        body.Should().NotContain(Canary);
        var invoice = JsonDocument.Parse(body).RootElement.GetProperty("invoice");
        (invoice.GetProperty("sendStatus").GetString(), invoice.GetProperty("accessKey").GetString(), invoice.GetProperty("receivesInvoice").GetBoolean())
            .Should().Be(("Accepted", key, true));
        (await _h.RequestsAsync(A, account)).Should().OnlyContain(r => r.LastError == null || !r.LastError.Contains(Canary, StringComparison.Ordinal));
    }

    // ---- CA 14 e 16: recusa do canal abre a pendência e "Reenviar nota"; "já enviada" conta como aceita; cancelada depois de entregue abre o alerta.

    [Fact]
    public async Task Recusa_do_canal_abre_pendencia_reenviar_entrega_e_cancelada_depois_avisa()
    {
        var (account, script, id, mirror) = await ImportedAsync(A);
        var (_, _, owner) = await _h.ReadyAsync(A);
        var (invoiceId, key) = AuthorizedXml(mirror);
        script.InvoiceResponse = _ => ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Rejected("invoice_mismatch", "A nota não confere com o pedido."));

        await ConsumeAsync(A, Summary(invoiceId, key), c => c.HandleAsync(Invoiced(mirror), CancellationToken.None));
        await _h.RunAsync(A, account);
        var failed = (await _h.MirrorAsync(A, account, id))!;
        (failed.InvoiceSendStatus, failed.InvoiceSendError).Should().Be((ChannelInvoiceSendStatus.Failed, "A nota não confere com o pedido."));
        failed.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.InvoiceNotSent);

        var viewer = await _h.UserAsync(A, "marketplaces.view");
        (await viewer.PostAsync($"/api/v1/marketplaces/orders/{mirror.Id}/invoice/resend", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        script.InvoiceResponse = _ => ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Conflict(ChannelInvoiceCodes.AlreadySent));
        var resent = await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/orders/{mirror.Id}/invoice/resend", null));
        resent.GetProperty("invoice").GetProperty("sendStatus").GetString().Should().Be("Pending");
        await _h.RunAsync(A, account);
        var delivered = (await _h.MirrorAsync(A, account, id))!;
        delivered.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.Accepted, "\"nota já enviada\" conta como aceita");
        delivered.OpenPendingKinds().Should().NotContain(ChannelOrderPendingKinds.InvoiceNotSent);
        (await owner.PostAsync($"/api/v1/marketplaces/orders/{mirror.Id}/invoice/resend", null)).StatusCode.Should().Be(HttpStatusCode.Conflict, "só a que falhou é reenviada");

        delivered.SaleId.Should().NotBeNull();
        await ConsumeAsync(A, null, c => c.HandleAsync(new InvoiceCancelled(invoiceId, InvoiceType.NFe, null, null, DateOnly.FromDateTime(DateTime.UtcNow), 0m, 300m, false,
            delivered.SaleId), CancellationToken.None));
        var cancelled = (await _h.MirrorAsync(A, account, id))!;
        cancelled.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.Cancelled);
        cancelled.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.InvoiceCancelled);
    }

    // ---- CA 13: canal que não recebe a nota e nota informada por fora ficam "não precisa", sem fila.

    [Fact]
    public async Task Canal_sem_entrega_de_nota_e_nota_por_fora_ficam_nao_precisa()
    {
        var (other, _, otherId, otherMirror) = await ImportedAsync(A, ChannelOrderHarness.OtherChannel);
        var (invoiceId, key) = AuthorizedXml(otherMirror);
        await ConsumeAsync(A, Summary(invoiceId, key), c => c.HandleAsync(Invoiced(otherMirror), CancellationToken.None));
        (await _h.MirrorAsync(A, other, otherId))!.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.NotRequired);
        (await _h.RequestsAsync(A, other)).Should().NotContain(r => r.Kind == OrderSyncKinds.Invoice);

        var (account, _, id, mirror) = await ImportedAsync(A);
        var outside = AuthorizedXml(mirror);
        await ConsumeAsync(A, Summary(outside.InvoiceId, outside.Key, outside: true), c => c.HandleAsync(Invoiced(mirror), CancellationToken.None));
        (await _h.MirrorAsync(A, account, id))!.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.NotRequired, "a nota informada por fora não tem o XML do ERP");
        (await _h.RequestsAsync(A, account)).Should().NotContain(r => r.Kind == OrderSyncKinds.Invoice);
    }

    // ---- Revisão: cancelado no canal entre a prévia e a confirmação segura a nota; nota cancelada com a entrega pendente abre o alerta.

    [Fact]
    public async Task Cancelado_no_canal_depois_da_previa_nao_emite_e_cancelada_com_entrega_pendente_avisa()
    {
        var (account, _, id, mirror) = await ImportedAsync(A);
        var (_, _, owner) = await _h.ReadyAsync(A);
        var preview = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync("/api/v1/marketplaces/orders/invoices/preview", new { orderIds = new[] { mirror.Id } }));
        preview.GetProperty("items")[0].GetProperty("ok").GetBoolean().Should().BeTrue();

        await _h.WithDbAsync(A, db => db.ChannelOrders.Where(o => o.Id == mirror.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, ChannelOrderStatus.Cancelled)));
        var issued = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync("/api/v1/marketplaces/orders/invoices/issue",
            new { items = new[] { new { orderId = mirror.Id, invoiceId = preview.GetProperty("items")[0].GetProperty("invoiceId").GetGuid(), version = 1u } } }));
        (issued.GetProperty("items")[0].GetProperty("outcome").GetString(), issued.GetProperty("items")[0].GetProperty("message").GetString())
            .Should().Be(("Failed", ChannelInvoiceService.CancelledRefusal));
        Fiscal.Issued.Should().NotContain(mirror.SalesOrderId!.Value);
        await using (var scope = await _h.ScopeAsync(A))
        {
            var provider = scope.ServiceProvider.GetServices<ISaleIntermediaries>().OfType<ChannelSaleIntermediaries>().Single();
            (await provider.InvoiceRefusalAsync(mirror.SalesOrderId!.Value)).Should().Be(ChannelInvoiceService.CancelledRefusal, "a emissão uma a uma também segura");
        }

        // A nota que ia ao canal (entrega pendente) e foi cancelada pode ter chegado lá: o alerta abre.
        await _h.WithDbAsync(A, db => db.ChannelOrders.Where(o => o.Id == mirror.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, ChannelOrderStatus.Paid)));
        var (invoiceId, key) = AuthorizedXml(mirror);
        await ConsumeAsync(A, Summary(invoiceId, key), c => c.HandleAsync(Invoiced(mirror), CancellationToken.None));
        var pending = (await _h.MirrorAsync(A, account, id))!;
        pending.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.Pending);
        await ConsumeAsync(A, null, c => c.HandleAsync(new InvoiceCancelled(invoiceId, InvoiceType.NFe, null, null, DateOnly.FromDateTime(DateTime.UtcNow), 0m, 300m, false,
            pending.SaleId), CancellationToken.None));
        var cancelled = (await _h.MirrorAsync(A, account, id))!;
        cancelled.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.Cancelled);
        cancelled.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.InvoiceCancelled);
    }

    // ---- MKT-01f: os desfechos do conector na base (envio não pronto, não precisa, mais de um envio com "Já fiz", recusa agrupada por código na Saúde).

    [Fact]
    public async Task Mkt01f_envio_nao_pronto_espera_sem_laco_nao_precisa_e_mais_de_um_envio_vai_para_o_canal()
    {
        var (account, script, id, mirror) = await ImportedAsync(A);
        var (_, _, owner) = await _h.ReadyAsync(A);
        var (invoiceId, key) = AuthorizedXml(mirror);
        script.InvoiceResponse = _ => ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Conflict(ChannelInvoiceCodes.NotReady));
        await ConsumeAsync(A, Summary(invoiceId, key), c => c.HandleAsync(Invoiced(mirror), CancellationToken.None));
        await _h.RunAsync(A, account);
        (await _h.MirrorAsync(A, account, id))!.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.Pending, "esperar o envio ficar pronto não é falha");
        var waiting = (await _h.RequestsAsync(A, account)).Single(r => r.Kind == OrderSyncKinds.Invoice && r.Status == SyncRequestStatus.Pending);
        (waiting.Payload, waiting.NotBefore > _h.Clock.GetUtcNow().AddMinutes(30)).Should().Be(("{\"waits\":\"1\"}", true));
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().CountAsync(e => e.AccountId == account && e.Kind == HealthKinds.CallFailed))).Should().Be(0);

        // Esgotado o teto de esperas da configuração, a nota fica "não entregue" com "Reenviar nota": nunca em laço.
        await _h.WithDbAsync(A, db => db.SyncRequests.Where(r => r.Id == waiting.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.NotBefore, _h.Clock.GetUtcNow().AddSeconds(-1))));
        await _h.RunAsync(A, account);
        var gaveUp = (await _h.MirrorAsync(A, account, id))!;
        (gaveUp.InvoiceSendStatus, gaveUp.InvoiceSendError).Should().Be((ChannelInvoiceSendStatus.Failed, SendInvoiceExecutor.NotReadyGaveUp));
        (await _h.RequestsAsync(A, account)).Should().NotContain(r => r.Kind == OrderSyncKinds.Invoice && r.Status == SyncRequestStatus.Pending);
        script.InvoicesSent.Should().BeEmpty();

        // Não é mais necessária (despachado, entregue, cancelado, Full): "não precisa".
        var (account2, script2, id2, mirror2) = await ImportedAsync(A);
        var second = AuthorizedXml(mirror2);
        script2.InvoiceResponse = _ => ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Conflict(ChannelInvoiceCodes.NotRequired));
        await ConsumeAsync(A, Summary(second.InvoiceId, second.Key), c => c.HandleAsync(Invoiced(mirror2), CancellationToken.None));
        await _h.RunAsync(A, account2);
        (await _h.MirrorAsync(A, account2, id2))!.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.NotRequired);

        // Mais de um envio: a nota fica "no canal" com a pendência de saída no canal; "Já fiz" conta como aceita.
        var (account3, script3, id3, mirror3) = await ImportedAsync(A);
        var third = AuthorizedXml(mirror3);
        const string InChannel = "Pedido com mais de um envio: envie a nota no canal (abre em outra aba).";
        script3.InvoiceResponse = _ => ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Rejected(ChannelInvoiceCodes.SendInChannel, InChannel));
        await ConsumeAsync(A, Summary(third.InvoiceId, third.Key), c => c.HandleAsync(Invoiced(mirror3), CancellationToken.None));
        await _h.RunAsync(A, account3);
        var inChannel = (await _h.MirrorAsync(A, account3, id3))!;
        (inChannel.InvoiceSendStatus, inChannel.InvoiceSendError).Should().Be((ChannelInvoiceSendStatus.InChannel, InChannel));
        var pending = inChannel.Pendings.Single(p => p.Kind == ChannelOrderPendingKinds.InvoiceInChannel && p.ResolvedAt == null);
        (await owner.PostAsync($"/api/v1/marketplaces/pendings/{pending.Id}/done", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var done = (await _h.MirrorAsync(A, account3, id3))!;
        (done.InvoiceSendStatus, done.InvoiceAcceptedAt is not null).Should().Be((ChannelInvoiceSendStatus.Accepted, true));

        // Recusa com código fora da tabela: a mensagem segura no pedido e a Saúde agrupada pelo código.
        var (account4, script4, id4, mirror4) = await ImportedAsync(A);
        var fourth = AuthorizedXml(mirror4);
        script4.InvoiceResponse = _ => ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Rejected("ml_codigo_novo", "O canal recusou a nota."));
        await ConsumeAsync(A, Summary(fourth.InvoiceId, fourth.Key), c => c.HandleAsync(Invoiced(mirror4), CancellationToken.None));
        await _h.RunAsync(A, account4);
        (await _h.MirrorAsync(A, account4, id4))!.InvoiceSendError.Should().Be("O canal recusou a nota.");
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().AnyAsync(e => e.AccountId == account4 && e.Kind == HealthKinds.OrderInvoiceRefused
            && e.Reference == "ml_codigo_novo" && !e.Message.Contains(Canary)))).Should().BeTrue();

        // CA 11: "Reenviar nota" de pedido inexistente (ou de outra empresa) responde 404.
        (await owner.PostAsync($"/api/v1/marketplaces/orders/{Guid.NewGuid()}/invoice/resend", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ---- MKT-01f CA 3: a releitura do envio aceita ou recusa a nota entregue; sem resposta no prazo, o alerta abre uma vez e nada é reenviado.

    [Fact]
    public async Task Mkt01f_releitura_aceita_ou_recusa_a_nota_entregue_e_o_alerta_de_prazo_nao_reenvia()
    {
        var (account, script, id, mirror) = await ImportedAsync(A);
        var (invoiceId, key) = AuthorizedXml(mirror);
        script.InvoiceResponse = _ => ConnectorResult<ChannelInvoiceReceipt>.Ok(new ChannelInvoiceReceipt(false));
        await ConsumeAsync(A, Summary(invoiceId, key), c => c.HandleAsync(Invoiced(mirror), CancellationToken.None));
        await _h.RunAsync(A, account);
        (await _h.MirrorAsync(A, account, id))!.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.Sent);

        // Sem resposta depois do prazo: o alerta abre uma vez (a segunda volta não grava nada) e o pedido é relido.
        await _h.WithDbAsync(A, db => db.ChannelOrders.Where(o => o.Id == mirror.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.InvoiceSentAt, DateTimeOffset.UtcNow.AddHours(-3))));
        for (var round = 0; round < 2; round++)
        {
            await using var scope = await _h.ScopeAsync(A);
            var sp = scope.ServiceProvider;
            await ChannelInvoiceAcceptanceSweep.RunAsync(sp.GetRequiredService<BemAqui.Marketplaces.Application.IMarketplacesDb>(), sp.GetRequiredService<BemAqui.Marketplaces.Application.Queue.ISyncQueue>(),
                sp.GetRequiredService<BemAqui.Marketplaces.Application.Queue.IChannelHealth>(), account, "Canal de teste", TimeSpan.FromHours(2), DateTimeOffset.UtcNow, CancellationToken.None);
        }

        var alert = await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().SingleAsync(e => e.AccountId == account && e.Kind == HealthKinds.OrderInvoiceNotAccepted && e.Reference == id));
        (alert.Occurrences, alert.ResolvedAt).Should().Be((1, (DateTimeOffset?)null));
        (await _h.RequestsAsync(A, account)).Should().Contain(r => r.Kind == OrderSyncKinds.Fetch && r.Status == SyncRequestStatus.Pending);

        // A releitura diz "recusada": falhou com "Reenviar nota", o alerta fecha, nada foi reenviado.
        script.Orders[id] = script.Orders[id] with { InvoiceState = ChannelInvoiceState.Refused };
        await _h.RunAsync(A, account);
        var refused = (await _h.MirrorAsync(A, account, id))!;
        (refused.InvoiceSendStatus, refused.InvoiceSendError).Should().Be((ChannelInvoiceSendStatus.Failed, ChannelOrder.RefusedAfterSend));
        refused.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.InvoiceNotSent);
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().SingleAsync(e => e.Id == alert.Id))).ResolvedAt.Should().NotBeNull();
        (await _h.RequestsAsync(A, account)).Should().ContainSingle(r => r.Kind == OrderSyncKinds.Invoice, "a recusa na releitura nunca reenvia sozinha");

        // Outra nota entregue e aguardando: a releitura "aceita" leva a aceita; "aguardando" não grava nada.
        var (account2, script2, id2, mirror2) = await ImportedAsync(A);
        var second = AuthorizedXml(mirror2);
        script2.InvoiceResponse = _ => ConnectorResult<ChannelInvoiceReceipt>.Ok(new ChannelInvoiceReceipt(false));
        await ConsumeAsync(A, Summary(second.InvoiceId, second.Key), c => c.HandleAsync(Invoiced(mirror2), CancellationToken.None));
        await _h.RunAsync(A, account2);
        script2.Orders[id2] = script2.Orders[id2] with { InvoiceState = ChannelInvoiceState.Awaiting };
        await _h.FetchAsync(A, account2, id2);
        (await _h.MirrorAsync(A, account2, id2))!.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.Sent);
        script2.Orders[id2] = script2.Orders[id2] with { InvoiceState = ChannelInvoiceState.Accepted };
        await _h.FetchAsync(A, account2, id2);
        var accepted = (await _h.MirrorAsync(A, account2, id2))!;
        (accepted.InvoiceSendStatus, accepted.InvoiceAcceptedAt is not null).Should().Be((ChannelInvoiceSendStatus.Accepted, true));
    }

    // ---- MKT-01f, revisão de segurança: situação desconhecida avisa e espera (B3), o reenvio zera o prazo e fecha o alerta (B5), "Já fiz" pede fiscal.create e
    // não fecha nota cancelada (B6).

    [Fact]
    public async Task Mkt01f_situacao_desconhecida_espera_reenvio_fecha_o_alerta_e_ja_fiz_pede_permissao_fiscal()
    {
        var (_, _, owner) = await _h.ReadyAsync(A);

        // B3: o conector não reconhece a situação do envio: não libera, avisa na Saúde (agrupado pelo código) e espera com o teto.
        var (account, script, id, mirror) = await ImportedAsync(A);
        var (invoiceId, key) = AuthorizedXml(mirror);
        script.InvoiceResponse = _ => ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Conflict(ChannelInvoiceCodes.StateUnknown));
        await ConsumeAsync(A, Summary(invoiceId, key), c => c.HandleAsync(Invoiced(mirror), CancellationToken.None));
        await _h.RunAsync(A, account);
        (await _h.MirrorAsync(A, account, id))!.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.Pending, "desconhecido não vira \"não precisa\"");
        (await _h.RequestsAsync(A, account)).Should().ContainSingle(r => r.Kind == OrderSyncKinds.Invoice && r.Status == SyncRequestStatus.Pending && r.Payload == "{\"waits\":\"1\"}");
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().SingleAsync(e => e.AccountId == account && e.Kind == HealthKinds.OrderInvoiceStateUnknown)))
            .Reference.Should().Be(ChannelInvoiceCodes.StateUnknown);

        // B5: a nota que falhou com o alerta de aceitação aberto: "Reenviar nota" zera o prazo, e a entrega fecha o alerta.
        var (account2, script2, id2, mirror2) = await ImportedAsync(A);
        var second = AuthorizedXml(mirror2);
        script2.InvoiceResponse = _ => ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Rejected("invoice_refused", "O canal recusou a nota."));
        await ConsumeAsync(A, Summary(second.InvoiceId, second.Key), c => c.HandleAsync(Invoiced(mirror2), CancellationToken.None));
        await _h.RunAsync(A, account2);
        await _h.WithDbAsync(A, db => db.ChannelOrders.Where(o => o.Id == mirror2.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.InvoiceSentAt, DateTimeOffset.UtcNow.AddHours(-3))));
        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<BemAqui.Marketplaces.Application.Queue.IChannelHealth>().RecordAsync(account2, HealthKinds.OrderInvoiceNotAccepted, id2,
                HealthSeverity.Warning, "Pedido: o canal ainda não aceitou a nota.");
        }

        script2.InvoiceResponse = _ => ConnectorResult<ChannelInvoiceReceipt>.Ok(new ChannelInvoiceReceipt(true));
        (await owner.PostAsync($"/api/v1/marketplaces/orders/{mirror2.Id}/invoice/resend", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _h.MirrorAsync(A, account2, id2))!.InvoiceSentAt.Should().BeNull("o prazo de aceitação conta da nova entrega");
        await _h.RunAsync(A, account2);
        (await _h.MirrorAsync(A, account2, id2))!.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.Accepted);
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().SingleAsync(e => e.AccountId == account2 && e.Kind == HealthKinds.OrderInvoiceNotAccepted)))
            .ResolvedAt.Should().NotBeNull("a entrega fecha o alerta");

        // B6: "Já fiz" na nota enviada no canal pede fiscal.create; nota cancelada não fecha (422) e nada muda.
        var (account3, script3, id3, mirror3) = await ImportedAsync(A);
        var third = AuthorizedXml(mirror3);
        script3.InvoiceResponse = _ => ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Rejected(ChannelInvoiceCodes.SendInChannel, "Envie a nota no canal."));
        await ConsumeAsync(A, Summary(third.InvoiceId, third.Key), c => c.HandleAsync(Invoiced(mirror3), CancellationToken.None));
        await _h.RunAsync(A, account3);
        var pending = (await _h.MirrorAsync(A, account3, id3))!.Pendings.Single(p => p.Kind == ChannelOrderPendingKinds.InvoiceInChannel && p.ResolvedAt == null);
        var editor = await _h.UserAsync(A, "marketplaces.view,marketplaces.edit");
        (await editor.PostAsync($"/api/v1/marketplaces/pendings/{pending.Id}/done", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await _h.WithDbAsync(A, db => db.ChannelOrders.Where(o => o.Id == mirror3.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.InvoiceSendStatus, ChannelInvoiceSendStatus.Cancelled)));
        (await owner.PostAsync($"/api/v1/marketplaces/pendings/{pending.Id}/done", null)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var still = (await _h.MirrorAsync(A, account3, id3))!;
        (still.InvoiceSendStatus, still.Pendings.Single(p => p.Id == pending.Id).ResolvedAt).Should().Be((ChannelInvoiceSendStatus.Cancelled, (DateTimeOffset?)null));
        ChannelOrderPendingKinds.ClosedBySalesCancel.Should().Contain(ChannelOrderPendingKinds.InvoiceInChannel);
    }
}
