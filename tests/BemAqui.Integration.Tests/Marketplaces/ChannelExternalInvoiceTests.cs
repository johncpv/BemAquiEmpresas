using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Contracts;
using BemAqui.Integration.Tests.Fiscal;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using BemAqui.Sales.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00p3, integração (Testcontainers, conector de teste, XML assinado no teste): "Enviar o XML da nota" emitida por fora. O XML aceito vira anexo do pedido,
/// o espelho grava a chave e os tributos e a entrega vai ao canal pela fila; o mesmo XML de novo não é encaminhado outra vez; diferença com o pedido pede a
/// confirmação com motivo; pedido cancelado no canal recusa sem gravar nada; o XML de fora segura a emissão do sistema.
/// </summary>
public class ChannelExternalInvoiceTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string BuyerCpf = "52998224725";
    private const string FallbackCnpj = "11222333000181";

    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    /// <summary>Pedido pago de 2 × 150, com o comprador de CPF, importado (vira pedido de venda pago).</summary>
    private async Task<(Guid Account, OrderScript Script, string Id, ChannelOrder Mirror)> ImportedAsync()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 20);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 150m)], buyer: new ChannelBuyerData("B" + id, "APELIDO", "Comprador Teste", BuyerCpf,
            new ChannelBuyerAddressData("01001000", "Rua Teste", "10", null, "Centro", "São Paulo", "SP", "3550308")));
        await _h.FetchAsync(A, account, id);
        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported);
        return (account, script, id, mirror);
    }

    /// <summary>O CNPJ da empresa no catálogo (o emitente que a nota de fora precisa ter); sem ele, o tenant de teste ganha um válido.</summary>
    private async Task<string> CompanyAsync()
    {
        await using (var scope = _h.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Tenants.Where(t => t.Id == A.Id && (t.Document == null || t.Document == ""))
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.Document, FallbackCnpj));
        }

        _h.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        await using var tenantScope = await _h.ScopeAsync(A);
        return (await tenantScope.ServiceProvider.GetRequiredService<BemAqui.Platform.Contracts.ITenantProfile>().DocumentAsync(A.Id))!;
    }

    private static NfeSample Sale(string company, decimal unitPrice = 150m) => new()
    {
        IssuerCnpj = company, RecipientCpf = BuyerCpf, Items = [new("SKU-1", "PRODUTO DO CANAL", "84281000", "UN", 2m, unitPrice)],
    };

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, Guid orderId, byte[] xml, bool confirm = false, string? reason = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(xml);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        form.Add(file, "file", "nota.xml");
        if (confirm)
        {
            form.Add(new StringContent("true"), "confirm");
        }

        if (reason is not null)
        {
            form.Add(new StringContent(reason), "reason");
        }

        return client.PostAsync($"/api/v1/marketplaces/orders/{orderId}/invoice/external", form);
    }

    private Task<int> AttachmentsAsync(Guid orderId) => _h.WithDbAsync(A, db =>
        db.Attachments.CountAsync(a => a.OwnerType == ChannelExternalInvoiceService.AttachmentOwner && a.OwnerId == orderId));

    // ---- CA 18 e 19: aceito, gravado e encaminhado pela fila; o mesmo XML de novo não vai outra vez; a emissão do sistema fica segura.

    [Fact]
    public async Task Xml_aceito_vai_ao_canal_pela_fila_uma_vez_e_segura_a_emissao_do_sistema()
    {
        var company = await CompanyAsync();
        var (account, script, id, mirror) = await ImportedAsync();
        var (_, _, owner) = await _h.ReadyAsync(A);
        var sample = Sale(company);
        var xml = NfeSamples.Authorized(sample);
        var key = NfeSamples.AccessKey(sample);

        var editor = await _h.UserAsync(A, "marketplaces.view,marketplaces.edit");
        (await SendAsync(editor, mirror.Id, xml)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "com o módulo fiscal liberado, enviar a nota pede também fiscal.create");

        var sent = await ChannelOrderHarness.JsonAsync(await SendAsync(owner, mirror.Id, xml));
        var invoice = sent.GetProperty("invoice");
        (invoice.GetProperty("external").GetBoolean(), invoice.GetProperty("sendStatus").GetString(), invoice.GetProperty("accessKey").GetString())
            .Should().Be((true, "Pending", key));
        var saved = (await _h.MirrorAsync(A, account, id))!;
        (saved.HasExternalInvoice, saved.TaxSource, saved.ExternalInvoiceAttachmentId is not null).Should().Be((true, ChannelTaxSource.ExternalXml, true));
        (await _h.RequestsAsync(A, account)).Where(r => r.Kind == OrderSyncKinds.Invoice).Should().ContainSingle()
            .Which.Payload.Should().NotContain(key, "a fila leva só a chave do pedido");

        await _h.RunAsync(A, account);
        script.InvoicesSent.Should().ContainSingle().Which.Should().Be((id, key, xml.Length));
        (await _h.MirrorAsync(A, account, id))!.InvoiceSendStatus.Should().Be(ChannelInvoiceSendStatus.Accepted);

        // O mesmo XML de novo: nada muda e nada vai de novo ao canal.
        await ChannelOrderHarness.JsonAsync(await SendAsync(owner, mirror.Id, xml));
        await _h.RunAsync(A, account);
        script.InvoicesSent.Should().HaveCount(1);
        (await _h.RequestsAsync(A, account)).Count(r => r.Kind == OrderSyncKinds.Invoice).Should().Be(1);
        (await AttachmentsAsync(mirror.Id)).Should().Be(1);

        // Aceita pelo canal: outro XML não entra; e o sistema não emite nota para o pedido.
        var other = NfeSamples.Authorized(Sale(company));
        (await ChannelOrderHarness.JsonAsync(await SendAsync(owner, mirror.Id, other, reason: "Troca da nota pelo teste"), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be("external_invoice_accepted");
        await using var scope = await _h.ScopeAsync(A);
        var provider = scope.ServiceProvider.GetServices<BemAqui.Fiscal.Contracts.ISaleIntermediaries>().OfType<ChannelSaleIntermediaries>().Single();
        (await provider.InvoiceRefusalAsync(mirror.SalesOrderId!.Value)).Should().Be(ChannelInvoiceService.ExternalInvoiceRefusal);
    }

    // ---- CA 19: valor diferente do pedido não encaminha sem a confirmação com motivo.

    [Fact]
    public async Task Valor_diferente_pede_confirmacao_com_motivo_antes_de_encaminhar()
    {
        var company = await CompanyAsync();
        var (account, _, id, mirror) = await ImportedAsync();
        var (_, _, owner) = await _h.ReadyAsync(A);
        var xml = NfeSamples.Authorized(Sale(company, unitPrice: 140m));

        var differs = await ChannelOrderHarness.JsonAsync(await SendAsync(owner, mirror.Id, xml), HttpStatusCode.UnprocessableEntity);
        differs.GetProperty("code").GetString().Should().Be("external_invoice_differs");
        differs.GetProperty("errors").GetProperty("differences").EnumerateArray().Select(e => e.GetString()).Should().ContainSingle()
            .Which.Should().Contain("valor da nota").And.NotContain(BuyerCpf);
        (await _h.RequestsAsync(A, account)).Should().NotContain(r => r.Kind == OrderSyncKinds.Invoice);
        (await AttachmentsAsync(mirror.Id)).Should().Be(0, "a recusa não grava nada");

        (await SendAsync(owner, mirror.Id, xml, confirm: true)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "a confirmação pede o motivo");
        await ChannelOrderHarness.JsonAsync(await SendAsync(owner, mirror.Id, xml, confirm: true, reason: "Desconto dado ao comprador fora do canal"));
        var saved = (await _h.MirrorAsync(A, account, id))!;
        (saved.InvoiceSendStatus, saved.ExternalInvoiceReason).Should().Be((ChannelInvoiceSendStatus.Pending, "Desconto dado ao comprador fora do canal"));
    }

    // ---- Revisão / CA 21: pedido cancelado no canal recusa e nada é gravado.

    [Fact]
    public async Task Pedido_cancelado_no_canal_recusa_sem_gravar_nada()
    {
        var company = await CompanyAsync();
        var (account, _, id, mirror) = await ImportedAsync();
        var (_, _, owner) = await _h.ReadyAsync(A);
        await _h.WithDbAsync(A, db => db.ChannelOrders.Where(o => o.Id == mirror.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.Status, ChannelOrderStatus.Cancelled)));

        var refused = await ChannelOrderHarness.JsonAsync(await SendAsync(owner, mirror.Id, NfeSamples.Authorized(Sale(company))), HttpStatusCode.UnprocessableEntity);
        (refused.GetProperty("code").GetString(), refused.GetProperty("detail").GetString()).Should().Be(("external_invoice_cancelled", ChannelExternalInvoiceService.CancelledRefusal));
        var after = (await _h.MirrorAsync(A, account, id))!;
        (after.HasExternalInvoice, after.InvoiceSendStatus).Should().Be((false, null));
        (await AttachmentsAsync(mirror.Id)).Should().Be(0);
        (await SendAsync(owner, Guid.NewGuid(), NfeSamples.Authorized(Sale(company)))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ---- Revisão M1 do PR #456: a eliminação apaga o XML e o pedido eliminado não recebe outro.

    [Fact]
    public async Task Pedido_eliminado_apaga_o_xml_e_recusa_novo_envio()
    {
        var company = await CompanyAsync();
        var (_, _, _, mirror) = await ImportedAsync();
        await _h.ReadyAsync(A);
        var (_, owner) = await _h.OwnerAsync(A); // pessoa própria: o limite de envios é por pessoa e a classe divide o Proprietário
        await ChannelOrderHarness.JsonAsync(await SendAsync(owner, mirror.Id, NfeSamples.Authorized(Sale(company))));

        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<BuyerDataPurger>().PurgeAsync(mirror.Id, force: true, keepFiscalOverride: null);
        }

        (await _h.WithDbAsync(A, db => db.Attachments.AsNoTracking().Where(a => a.OwnerType == ChannelExternalInvoiceService.AttachmentOwner && a.OwnerId == mirror.Id)
            .Select(a => a.ContentRemovedAt).ToListAsync())).Should().ContainSingle().Which.Should().NotBeNull();
        var refused = await ChannelOrderHarness.JsonAsync(await SendAsync(owner, mirror.Id, NfeSamples.Authorized(Sale(company))), HttpStatusCode.UnprocessableEntity);
        refused.GetProperty("code").GetString().Should().Be("external_invoice_purged");
    }

    // ---- Revisão B4 do PR #456: a nota do sistema autorizada depois do XML de fora não entra por cima; abre a pendência e o alerta.

    [Fact]
    public async Task Nota_do_sistema_depois_do_xml_abre_pendencia_e_alerta()
    {
        var company = await CompanyAsync();
        var (account, _, id, mirror) = await ImportedAsync();
        await _h.ReadyAsync(A);
        var (_, owner) = await _h.OwnerAsync(A); // pessoa própria: o limite de envios é por pessoa e a classe divide o Proprietário
        var sample = Sale(company);
        await ChannelOrderHarness.JsonAsync(await SendAsync(owner, mirror.Id, NfeSamples.Authorized(sample)));

        await using (var scope = await _h.ScopeAsync(A))
        {
            var invoices = DispatchProxy.Create<IOutgoingInvoices, ChannelInvoiceTests.OrderInvoices>();
            ((ChannelInvoiceTests.OrderInvoices)(object)invoices).Summary = new OutgoingInvoiceSummary(Guid.NewGuid(), InvoiceType.NFe, "Authorized", 1, 9, new string('7', 44),
                null, null, null, DateOnly.FromDateTime(DateTime.UtcNow), 300m, "Production", "/x");
            await ActivatorUtilities.CreateInstance<ChannelInvoiceConsumer>(scope.ServiceProvider, invoices).HandleAsync(
                new OrderInvoiced(mirror.SalesOrderId!.Value, "PV-1", SalesOrderOrigin.Marketplace, null, null, SalesOrderStatus.Invoiced, 300m, DateTimeOffset.UtcNow), CancellationToken.None);
        }

        var saved = (await _h.MirrorAsync(A, account, id))!;
        (saved.InvoiceId, saved.InvoiceAccessKey).Should().Be(((Guid?)null, NfeSamples.AccessKey(sample)));
        saved.Pendings.Should().ContainSingle(p => p.Kind == ChannelOrderPendingKinds.DuplicateInvoice && p.ResolvedAt == null);
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().AnyAsync(e => e.AccountId == account && e.Kind == HealthKinds.OrderDuplicateInvoice && e.Reference == id)))
            .Should().BeTrue();
    }
}
