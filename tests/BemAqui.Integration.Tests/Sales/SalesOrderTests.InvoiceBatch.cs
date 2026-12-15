using System.Collections.Concurrent;
using BemAqui.BuildingBlocks.Security;
using BemAqui.Fiscal.Application;
using BemAqui.Fiscal.Application.Emitter;
using BemAqui.Fiscal.Application.Invoices;
using BemAqui.Fiscal.Contracts;
using BemAqui.Fiscal.Domain;
using BemAqui.Integration.Tests.Fiscal;
using BemAqui.Inventory.Contracts;
using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>Intermediador de teste (MKT-00p): só responde pelos pedidos que o teste marcou; os outros testes não mudam.</summary>
public sealed class TestSaleIntermediaries : ISaleIntermediaries
{
    public static ConcurrentDictionary<Guid, SaleIntermediary> Intermediaries { get; } = new();

    public static ConcurrentDictionary<Guid, string> Refusals { get; } = new();

    public Task<SaleIntermediary?> ForSalesOrderAsync(Guid salesOrderId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Intermediaries.GetValueOrDefault(salesOrderId));

    public Task<string?> InvoiceRefusalAsync(Guid salesOrderId, CancellationToken cancellationToken = default) => Task.FromResult(Refusals.GetValueOrDefault(salesOrderId));
}

/// <summary>
/// MKT-00p, integração com o Emissor em memória: a emissão em conjunto das notas de pedido de venda (genérica). A prévia não emite nada e separa o que não sai
/// com o motivo e a ação; cada nota tem o seu resultado (autorizada, rejeitada); a que já saiu não sai de novo; o emissor sem resposta para o conjunto e as
/// restantes ficam "não tentadas"; o pedido de marketplace leva o intermediador (NT 2020.006) e quem vendeu no canal pode segurar a nota (produto genérico).
/// </summary>
public sealed partial class SalesOrderTests
{
    private const string IntermediaryCnpj = "11222333000181";

    /// <summary>Integração fiscal testada (homologação), regras do seed ativas e certificado válido, como a FIS-03a pede para emitir.</summary>
    private async Task<FakeFiscalEmitter> FiscalReadyAsync()
    {
        var fake = fixture.Emitters.Of(fixture.TenantA.Id);
        fake.Next = FakeIssue.Authorize;
        fake.Down = false;
        await fixture.Tenancy.UpdateTenantAsync(fixture.TenantA.Id, t => t.FiscalEnvironmentAllowed = FiscalEnvironmentAllowance.Homologation);
        fixture.Factory.Services.GetRequiredService<BemAqui.BuildingBlocks.Tenancy.ITenantResolver>().Invalidate();
        await using var scope = await fixture.ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFiscalDb>();
        var secrets = fixture.Factory.Services.GetRequiredService<ISecretProtector>();
        var now = DateTimeOffset.UtcNow;
        var settings = await db.FiscalIntegrationSettings.FirstOrDefaultAsync();
        if (settings is null)
        {
            settings = new FiscalIntegrationSettings { BaseUrl = "https://api.fiscal.bemaquiapp.com.br/" };
            db.FiscalIntegrationSettings.Add(settings);
        }

        settings.SetApiKey(secrets.Protect(SecretScope.ForTenant(fixture.TenantA.Id), SecretKind.FiscalApiKey, new Secret("ef_chave-canario-lote-0123456789")), now);
        var account = fake.DefaultAccount();
        settings.RecordApprovedTest(new FiscalAccountSnapshot(account.ClientId, account.TenantId, "47225005000186", "WSP", FiscalEnvironment.Homologation, account.Scopes, null), now);
        foreach (var rule in await db.TaxRules.ToListAsync())
        {
            rule.Activate(Guid.CreateVersion7(), now, false);
        }

        (await db.FiscalSettings.SingleAsync()).RecordCertificate("LOJA TESTE", "47225005000186", "AB12CD", now.AddDays(200), null, now);
        await db.SaveChangesAsync();

        // Dados da empresa que a NF-e exige (inscrição estadual e município do emitente).
        var identity = scope.ServiceProvider.GetRequiredService<BemAqui.Identity.Application.IIdentityDb>();
        var profile = await identity.CompanyProfiles.FirstOrDefaultAsync();
        if (profile is null)
        {
            profile = new BemAqui.Identity.Domain.CompanyProfile { LegalName = "Empresa A Ltda", Street = "Rua A", Number = "10", City = "Caçapava", State = "SP", ZipCode = "12280000" };
            identity.CompanyProfiles.Add(profile);
        }

        profile.StateRegistration ??= "123456789012";
        profile.CityIbge ??= "3508504";
        await identity.SaveChangesAsync();
        return fake;
    }

    /// <summary>Pedido pago (e separado, se pedido) de uma mercadoria para revenda (sem IPI), com o rascunho da nota.</summary>
    private async Task<Guid> SaleOrderAsync(Setup s, bool pick = true)
    {
        var (product, item) = await ProductAsync(s.Location, 5, price: 80m);
        await fixture.QueryAsync(db => db.Items.Where(i => i.Id == item).ExecuteUpdateAsync(u => u.SetProperty(i => i.Type, ItemType.Merchandise)));
        var paid = await PaidAsync(s, product, 1);
        if (pick)
        {
            await PickAsync(s.Owner, paid);
        }

        return Id(paid);
    }

    private async Task<T> InvoicingAsync<T>(Func<ISalesOrderInvoicing, Task<T>> act)
    {
        await using var scope = await fixture.ScopeAsync();
        return await act(scope.ServiceProvider.GetRequiredService<ISalesOrderInvoicing>());
    }

    /// <summary>
    /// A prévia como a pessoa a vê depois de abrir os rascunhos: a primeira cria o rascunho de cada pedido; a alíquota do IPI da TIPI (que a nota de venda não
    /// traz sozinha) é digitada no rascunho, e a prévia é pedida de novo.
    /// </summary>
    private async Task<SalesInvoicePreview> PreviewTypedAsync(IReadOnlyList<Guid> orders)
    {
        var first = await InvoicingAsync(i => i.PreviewAsync(orders));
        foreach (var id in first.Items.Where(i => i.InvoiceId is not null).Select(i => i.InvoiceId!.Value).Distinct())
        {
            await using var scope = await fixture.ScopeAsync();
            var db = scope.ServiceProvider.GetRequiredService<IFiscalDb>();
            var invoice = await db.OutgoingInvoices.AsNoTracking().SingleAsync(i => i.Id == id);
            if (invoice.Status != OutgoingInvoiceStatus.Draft)
            {
                continue;
            }

            var lines = await db.OutgoingInvoiceItems.AsNoTracking().Where(i => i.InvoiceId == id).OrderBy(i => i.Sequence).ToListAsync();
            var inputs = lines.Select(l => new OutgoingInvoiceItemInput(l.Id, l.Quantity, l.UnitPrice, l.Discount, l.Description, l.AdditionalInfo, l.ChosenRuleId, l.IpiRate ?? 0m)).ToList();
            var saved = await scope.ServiceProvider.GetRequiredService<OutgoingInvoiceService>().UpdateAsync(id, new UpdateOutgoingInvoiceRequest(
                inputs, invoice.Freight, invoice.OtherExpenses, invoice.AdditionalInformation, invoice.SendToCustomer, invoice.EmailCc, invoice.Version, invoice.FreightMode));
            saved.IsSuccess.Should().BeTrue(saved.Error?.Message);
        }

        return await InvoicingAsync(i => i.PreviewAsync(orders));
    }

    [Fact]
    public async Task Conjunto_tem_previa_sem_emitir_cada_nota_com_o_seu_resultado_e_para_quando_o_emissor_nao_responde()
    {
        var s = await SetupAsync();
        var fake = await FiscalReadyAsync();
        var a = await SaleOrderAsync(s);
        var b = await SaleOrderAsync(s);
        var c = await SaleOrderAsync(s);
        var notPicked = await SaleOrderAsync(s, pick: false);
        var sent = fake.Requests.Count;

        // CA 5: a prévia não emite nada; o pedido não separado vem à parte, com o motivo e a ação.
        var preview = await PreviewTypedAsync([a, b, c, notPicked]);
        fake.Requests.Count.Should().Be(sent, "a prévia não vai ao Emissor");
        preview.Stopped.Should().BeFalse(preview.StopReason);
        preview.Items.Where(i => i.SalesOrderId != notPicked).Should().OnlyContain(i => i.Ok, string.Join(" | ", preview.Items.Select(i => i.Reason)));
        var refused = preview.Items.Single(i => i.SalesOrderId == notPicked);
        (refused.Ok, refused.Reason, refused.Action).Should().Be((false, SaleInvoiceRules.NotPickedMessage, "Separar o pedido"));
        (preview.ReadyCount, preview.ReadyTotal).Should().Be((3, 240m));

        // CA 7: cada nota com o seu resultado; a rejeitada não impede a próxima.
        var item = (Guid order) => preview.Items.Single(i => i.SalesOrderId == order) is var p ? new SalesInvoiceIssueItem(order, p.InvoiceId!.Value, p.Version) : null!;
        fake.Next = FakeIssue.Reject;
        var first = await InvoicingAsync(i => i.IssueAsync([item(a)]));
        first.Items.Single().Outcome.Should().Be(SalesInvoiceIssueOutcome.Rejected, first.Items.Single().Message);
        fake.Next = FakeIssue.Authorize;
        var second = await InvoicingAsync(i => i.IssueAsync([item(b)]));
        second.Items.Single().Outcome.Should().Be(SalesInvoiceIssueOutcome.Authorized, second.Items.Single().Message);
        second.Items.Single().Label.Should().StartWith("NF-e ");

        // Repetir não emite de novo a que já saiu (a versão mudou: não é mais rascunho).
        var before = fake.Requests.Count;
        var repeat = await InvoicingAsync(i => i.IssueAsync([item(b)]));
        repeat.Items.Single().Outcome.Should().Be(SalesInvoiceIssueOutcome.Failed);
        fake.Requests.Count.Should().Be(before);

        // Emissor sem resposta: a nota fica em processamento (mesma chave depois) e o conjunto para; a seguinte não é tentada.
        var fresh = await PreviewTypedAsync([c, notPicked]);
        var other = await SaleOrderAsync(s);
        var otherPreview = await PreviewTypedAsync([other]);
        fake.Next = FakeIssue.CrashAfterCreate;
        var crash = await InvoicingAsync(i => i.IssueAsync([
            new SalesInvoiceIssueItem(c, fresh.Items[0].InvoiceId!.Value, fresh.Items[0].Version),
            new SalesInvoiceIssueItem(other, otherPreview.Items[0].InvoiceId!.Value, otherPreview.Items[0].Version)]));
        crash.Stopped.Should().BeTrue();
        crash.StopReason.Should().Contain("A emissão parou");
        crash.Items.Select(i => i.Outcome).Should().Equal(SalesInvoiceIssueOutcome.Processing, SalesInvoiceIssueOutcome.NotTried);
        (await fixture.QueryAsync(db => db.OutgoingInvoices.AsNoTracking().SingleAsync(i => i.Id == otherPreview.Items[0].InvoiceId))).Status
            .Should().Be(OutgoingInvoiceStatus.Draft);

        // IDOR: a nota de outro pedido não é emitida por este.
        var idor = await InvoicingAsync(i => i.IssueAsync([new SalesInvoiceIssueItem(notPicked, otherPreview.Items[0].InvoiceId!.Value, otherPreview.Items[0].Version)]));
        (idor.Items.Single().Outcome, idor.Items.Single().Message).Should().Be((SalesInvoiceIssueOutcome.Failed, "Nota não encontrada."));
        fake.Next = FakeIssue.Authorize;
    }

    [Fact]
    public async Task Pedido_de_marketplace_leva_o_intermediador_e_o_canal_segura_a_nota_com_produto_generico()
    {
        var s = await SetupAsync();
        var fake = await FiscalReadyAsync();
        var order = await SaleOrderAsync(s);
        await fixture.QueryAsync(db => db.SalesOrders.Where(o => o.Id == order).ExecuteUpdateAsync(u => u.SetProperty(o => o.Origin, SalesOrderOrigin.Marketplace)));

        // Sem o intermediador, a nota de marketplace não sai (NT 2020.006).
        var without = (await PreviewTypedAsync([order])).Items.Single();
        (without.Ok, without.Reason, without.Action).Should().Be((false, SaleInvoiceRules.MarketplaceIntermediaryMessage, "Informar o intermediador na conta do canal"));

        // Quem vendeu no canal segura a nota (revisão M5 da MKT-00j2): o motivo vem do canal, na prévia e na emissão uma a uma.
        TestSaleIntermediaries.Intermediaries[order] = new SaleIntermediary(IntermediaryCnpj, "LOJA-TESTE");
        TestSaleIntermediaries.Refusals[order] = "Troque o produto genérico pelo real antes de emitir a nota.";
        var held = (await PreviewTypedAsync([order])).Items.Single();
        (held.Ok, held.Reason, held.Action).Should().Be((false, "Troque o produto genérico pelo real antes de emitir a nota.", "Trocar o produto genérico pelo real"));
        var single = await InvoicingAsync(i => i.IssueAsync([new SalesInvoiceIssueItem(order, held.InvoiceId!.Value, held.Version)]));
        single.Items.Single().Message.Should().Be("Troque o produto genérico pelo real antes de emitir a nota.");

        // Trocado o produto, a nota sai com o grupo infIntermed.
        TestSaleIntermediaries.Refusals.TryRemove(order, out _);
        var ready = (await PreviewTypedAsync([order])).Items.Single();
        ready.Ok.Should().BeTrue(ready.Reason);
        var issued = await InvoicingAsync(i => i.IssueAsync([new SalesInvoiceIssueItem(order, ready.InvoiceId!.Value, ready.Version)]));
        issued.Items.Single().Outcome.Should().Be(SalesInvoiceIssueOutcome.Authorized, issued.Items.Single().Message);
        fake.Requests.Last().Intermediary.Should().Be(new NfeIntermediary(IntermediaryCnpj, "LOJA-TESTE"));
        var invoice = await fixture.QueryAsync(db => db.OutgoingInvoices.AsNoTracking().SingleAsync(i => i.Id == ready.InvoiceId));
        (invoice.IntermediaryCnpj, invoice.IntermediarySellerId).Should().Be((IntermediaryCnpj, "LOJA-TESTE"));

        // O XML só sai para a entrega ao canal com a nota de produção; a de homologação nunca (CA 15).
        (await InvoicingAsync(i => i.AuthorizedXmlAsync(order, invoice.Id))).Should().BeNull("nota de homologação não sai do ERP");
        TestSaleIntermediaries.Intermediaries.TryRemove(order, out _);
    }
}
