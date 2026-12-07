using System.Text;
using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Application;
using BemAqui.Fiscal.Application.Emitter;
using BemAqui.Fiscal.Application.Invoices;
using BemAqui.Fiscal.Application.Invoices.Nfse;
using BemAqui.Fiscal.Domain;
using BemAqui.Integration.Tests.Fiscal;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>
/// INT-12b CA 6, 7, 12 e 15 (parte fiscal): numa empresa de teste recém-provisionada, emitir e cancelar NF-e e emitir NFS-e completam pelo emissor simulado,
/// pelo mesmo caminho de produção (envio, conciliador, efeitos e outbox dos avisos <c>invoice.*</c>); ,81 rejeita, ,82 fica indisponível; e nenhum falso de
/// saída barrada (Emissor, Inter, SMTP) é chamado.
/// </summary>
public partial class SandboxTests
{
    private async Task<AsyncServiceScope> EgressScopeAsync(Tenant tenant)
    {
        var resolver = EgressHost.Services.GetRequiredService<ITenantResolver>();
        resolver.Invalidate();
        var info = (await resolver.FindByIdAsync(tenant.Id))!.Tenant;
        return await EgressHost.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private static async Task<Guid> SandboxInvoiceAsync(IServiceProvider sp, decimal total, bool nfse = false)
    {
        var db = sp.GetRequiredService<IFiscalDb>();
        var now = DateTimeOffset.UtcNow;
        var invoice = nfse
            ? OutgoingInvoice.NewNfseDraft(Guid.NewGuid(), "OS-TESTE", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, now)
            : OutgoingInvoice.NewDraft(Guid.NewGuid(), "ROM-TESTE", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, now);
        invoice.TotalAmount = total;
        db.OutgoingInvoices.Add(invoice);
        await db.SaveChangesAsync();
        return invoice.Id;
    }

    private static NfeIssueRequest SandboxNfe(decimal total) =>
        FiscalSamples.Sample(total: total) with { IssuerDocument = SandboxDocuments.CompanyCnpj, Series = SimulatedFiscalRules.Series };

    private static NfseIssueRequest SandboxNfse(decimal total) => new(SandboxDocuments.CompanyCnpj, NfseRules.Series,
        new NfeRecipient(SandboxDocuments.CustomerCnpjs[0], null, "CLIENTE DE EXEMPLO LTDA", NfeStateRegistration.NonTaxpayer, null, null,
            new NfeAddress("RUA DE EXEMPLO", "100", null, "CENTRO", "3550308", "SAO PAULO", "SP", "01001000")),
        new NfseService("7.02", "07.02.01", "070201", "114032100", "INSTALACAO DE EXEMPLO", "3550308", total, total, 5m, Math.Round(total * 0.05m, 2), false, total));

    private static async Task<List<string>> OutboxTypesAsync(IServiceProvider sp, Guid invoiceId) =>
        // Payload é jsonb (LIKE não se aplica): filtra em memória, o banco da empresa de teste é pequeno.
        (await sp.GetRequiredService<BemAquiDbContext>().OutboxMessages.AsNoTracking().Select(m => new { m.Type, m.Payload }).ToListAsync())
            .Where(m => m.Payload.Contains(invoiceId.ToString(), StringComparison.OrdinalIgnoreCase)).Select(m => m.Type).ToList();

    [Fact]
    public async Task Emissor_simulado_emite_e_cancela_NFe_e_emite_NFSe_sem_chamar_o_Emissor()
    {
        var sandbox = await SandboxAsync();
        var traps = tenancy.State<SandboxEgressTraps>();
        await using var scope = await EgressScopeAsync(sandbox);
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<IFiscalDb>();

        // O pacote de exemplo deixou a série 999 e a homologação; nenhuma integração real foi gravada.
        var settings = await db.FiscalSettings.AsNoTracking().SingleAsync();
        settings.NfeSeries.Should().Be(SimulatedFiscalRules.Series);
        settings.Environment.Should().Be(FiscalEnvironment.Homologation);
        (await db.FiscalIntegrationSettings.AsNoTracking().AnyAsync(s => s.ApiKeyCipher != null)).Should().BeFalse();

        // NF-e: autorizada na hora, com chave simulada (DV inválido), XML sem assinatura e DANFE guardados, e o aviso no outbox.
        var nfe = await SandboxInvoiceAsync(sp, 1000m);
        var issued = await sp.GetRequiredService<NfeSubmissionService>().SubmitAsync(nfe, SandboxNfe(1000m));
        issued.IsSuccess.Should().BeTrue(issued.Error?.Message);
        issued.Value.Status.Should().Be(OutgoingInvoiceStatus.Authorized);
        db.ChangeTracker.Clear();
        var invoice = await db.OutgoingInvoices.AsNoTracking().SingleAsync(i => i.Id == nfe);
        invoice.Series.Should().Be(SimulatedFiscalRules.Series);
        invoice.AccessKey.Should().HaveLength(44).And.Contain(SandboxDocuments.CompanyCnpj);
        IncomingInvoiceRules.IsValidAccessKey(invoice.AccessKey).Should().BeFalse("a chave simulada tem o dígito verificador inválido");
        invoice.Protocol.Should().StartWith(SimulatedFiscalRules.ProtocolPrefix);
        invoice.XmlAttachmentId.Should().NotBeNull();
        invoice.DanfeAttachmentId.Should().NotBeNull();
        var xml = await sp.GetRequiredService<AttachmentService>().FindAsync(invoice.XmlAttachmentId!.Value);
        await using (var stream = await sp.GetRequiredService<IFileStorage>().OpenReadAsync(xml!.StoragePath))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            var text = await reader.ReadToEndAsync();
            text.Should().Contain("<tpAmb>2</tpAmb>").And.Contain(SimulatedFiscalRules.Marker).And.NotContain("Signature");
        }

        (await OutboxTypesAsync(sp, nfe)).Should().Contain(t => t.EndsWith("InvoiceAuthorized", StringComparison.Ordinal));

        // Cancelar pelo serviço da tela: homologado na hora, com o evento e o aviso.
        var cancelled = await sp.GetRequiredService<OutgoingInvoiceService>()
            .CancelAsync(nfe, new CancelInvoiceRequest("Cancelamento de teste no ambiente de teste", null, false, invoice.Version));
        cancelled.IsSuccess.Should().BeTrue(cancelled.Error?.Message);
        db.ChangeTracker.Clear();
        (await db.OutgoingInvoices.AsNoTracking().SingleAsync(i => i.Id == nfe)).Status.Should().Be(OutgoingInvoiceStatus.Cancelled);
        (await db.FiscalEvents.AsNoTracking().SingleAsync(e => e.InvoiceId == nfe)).Protocol.Should().StartWith(SimulatedFiscalRules.ProtocolPrefix);
        (await OutboxTypesAsync(sp, nfe)).Should().Contain(t => t.EndsWith("InvoiceCancelled", StringComparison.Ordinal));

        // NFS-e: autorizada na hora, com número, código de verificação, XML e PDF.
        var nfse = await SandboxInvoiceAsync(sp, 500m, nfse: true);
        var service = await sp.GetRequiredService<NfseSubmissionService>().SubmitAsync(nfse, SandboxNfse(500m));
        service.IsSuccess.Should().BeTrue(service.Error?.Message);
        service.Value.Status.Should().Be(OutgoingInvoiceStatus.Authorized);
        db.ChangeTracker.Clear();
        var serviceInvoice = await db.OutgoingInvoices.AsNoTracking().SingleAsync(i => i.Id == nfse);
        serviceInvoice.Number.Should().BePositive();
        serviceInvoice.VerificationCode.Should().StartWith(SimulatedFiscalRules.ProtocolPrefix);
        serviceInvoice.XmlAttachmentId.Should().NotBeNull();
        serviceInvoice.DanfeAttachmentId.Should().NotBeNull();
        (await OutboxTypesAsync(sp, nfse)).Should().Contain(t => t.EndsWith("InvoiceAuthorized", StringComparison.Ordinal));

        traps.Calls.Should().BeEmpty("o emissor simulado não sai para a rede");
    }

    [Fact]
    public async Task Emissor_simulado_rejeita_com_81_e_fica_indisponivel_com_82()
    {
        var sandbox = await SandboxAsync();
        var traps = tenancy.State<SandboxEgressTraps>();
        await using var scope = await EgressScopeAsync(sandbox);
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<IFiscalDb>();
        var submissions = sp.GetRequiredService<NfeSubmissionService>();

        var rejected = await SandboxInvoiceAsync(sp, 1000.81m);
        var refused = await submissions.SubmitAsync(rejected, SandboxNfe(1000.81m));
        refused.IsSuccess.Should().BeTrue(refused.Error?.Message);
        refused.Value.Status.Should().Be(OutgoingInvoiceStatus.Rejected);
        db.ChangeTracker.Clear();
        (await db.OutgoingInvoices.AsNoTracking().SingleAsync(i => i.Id == rejected)).RejectionCode.Should().Be(SimulatedFiscalRules.RejectionCode);
        (await OutboxTypesAsync(sp, rejected)).Should().Contain(t => t.EndsWith("InvoiceRejected", StringComparison.Ordinal));

        var unavailable = await SandboxInvoiceAsync(sp, 1000.82m);
        var waiting = await submissions.SubmitAsync(unavailable, SandboxNfe(1000.82m));
        waiting.IsSuccess.Should().BeTrue(waiting.Error?.Message);
        waiting.Value.Outcome.Should().Be(SubmissionOutcome.Uncertain);
        waiting.Value.EmitterError!.Code.Should().Be(FiscalErrorCodes.Unavailable);
        db.ChangeTracker.Clear();
        (await db.OutgoingInvoices.AsNoTracking().SingleAsync(i => i.Id == unavailable)).Status.Should().Be(OutgoingInvoiceStatus.Processing);

        var nfse = await SandboxInvoiceAsync(sp, 300.81m, nfse: true);
        (await sp.GetRequiredService<NfseSubmissionService>().SubmitAsync(nfse, SandboxNfse(300.81m))).Value.Status.Should().Be(OutgoingInvoiceStatus.Rejected);

        traps.Calls.Should().BeEmpty();
    }
}
