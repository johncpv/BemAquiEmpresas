using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Parties.Contracts;
using BemAqui.Parties.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>
/// INT-12b CA 1 a 5, 9 a 11 e 15: na empresa de teste o banco é simulado. Boleto sai pelo mesmo processador (sem código de barras, linha e Pix inválidos, PDF),
/// o pagamento simulado baixa o título pelo caminho do aviso do banco, o vencimento simulado solta o aviso de vencido e as linhas do extrato entram pelo
/// caminho do extrato por API. Tudo no host com os falsos das saídas barradas, que não podem ser chamados.
/// </summary>
public partial class SandboxTests
{
    private const string SimulatedKey = "banco_simulado";

    private sealed record SimulatedSetup(ResolvedTenant Tenant, Guid AccountId, ConnectedAppGrant Grant);

    private async Task<SimulatedSetup> SimulatedAsync()
    {
        var sandbox = await SandboxAsync();
        var resolver = EgressHost.Services.GetRequiredService<ITenantResolver>();
        resolver.Invalidate();
        var tenant = (await resolver.FindByIdAsync(sandbox.Id))!;
        var clientId = "sbx-" + Guid.NewGuid().ToString("N")[..8];
        var grant = new ConnectedAppGrant(Guid.NewGuid(), Guid.NewGuid(), clientId, "Aplicativo de teste", Guid.NewGuid(), "Pessoa de teste", new HashSet<string> { "finance.create" });
        await using var scope = await EgressHost.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(tenant.Tenant);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var account = await db.BankAccounts.AsNoTracking().SingleAsync(a => a.Provider == BankProvider.Simulated);
        db.PartnerAccountKeys.Add(new PartnerAccountKey { ClientId = clientId, AccountKey = SimulatedKey, BankAccountId = account.Id, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        return new SimulatedSetup(tenant, account.Id, grant);
    }

    private async Task<AsyncServiceScope> SimulatedScopeAsync(SimulatedSetup setup, ConnectedAppGrant? grant = null)
    {
        var scope = await EgressHost.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(setup.Tenant.Tenant);
        scope.ServiceProvider.GetRequiredService<ConnectedAppContext>().Current = grant ?? setup.Grant;
        return scope;
    }

    /// <summary>Título do aplicativo (como o PUT da INT-08a gravaria), de um cliente com endereço de cobrança.</summary>
    private async Task<Guid> PartnerTitleAsync(SimulatedSetup setup, string externalId, decimal amount)
    {
        await using var scope = await SimulatedScopeAsync(setup);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var now = DateTimeOffset.UtcNow;
        var today = BusinessTime.Today(TimeProvider.System);
        // O pacote de exemplo já gravou o cliente com este CNPJ (documento único): reaproveita e garante o endereço de cobrança.
        var document = BemAqui.BuildingBlocks.Sandbox.SandboxDocuments.CustomerCnpjs[0];
        var party = await db.Parties.Include(p => p.Addresses).FirstOrDefaultAsync(p => p.Document == document);
        if (party is null)
        {
            party = new Party { Kind = PartyKind.PJ, Document = document, LegalName = "Cliente Exemplo Pagador Ltda", CreatedAt = now };
            party.Roles.Add(new PartyRole { PartyId = party.Id, Role = PartyRoleKind.Customer });
            db.Parties.Add(party);
        }

        if (party.Addresses.All(a => a.Kind != AddressKind.Billing))
        {
            db.Add(new PartyAddress { PartyId = party.Id, Kind = AddressKind.Billing, ZipCode = "01001000", Street = "Rua de Exemplo", Number = "100", District = "Centro",
                City = "São Paulo", IbgeCode = "3550308", State = "SP", IsDefault = party.Addresses.Count == 0 });
        }
        var revenue = await db.Accounts.AsNoTracking().Where(a => a.Type == AccountType.Revenue).Select(a => (Guid?)a.Id).FirstOrDefaultAsync();
        if (revenue is null)
        {
            var created = new Account { Code = "9.9." + Random.Shared.Next(100, 999), Name = "Receita de teste", Type = AccountType.Revenue, DreGroup = DreGroup.GrossRevenue };
            db.Accounts.Add(created);
            revenue = created.Id;
        }

        var receivable = new Receivable
        {
            Number = "REC-SBX-" + Guid.NewGuid().ToString("N")[..8], PartyId = party.Id, Description = "Título de teste", AccountId = revenue.Value, Amount = amount,
            IssueDate = today, DueDate = today.AddDays(10), Origin = BemAqui.SharedKernel.DocumentOrigin.PartnerApp, CreatedAt = now,
        };
        var partner = new PartnerReceivable
        {
            AppId = setup.Grant.AppId, ClientId = setup.Grant.ClientId, AppName = setup.Grant.AppName, ConnectionId = setup.Grant.ConnectionId, ExternalId = externalId,
            ReceivableId = receivable.Id, PartyExternalId = "cli-" + externalId, Competence = new DateOnly(today.Year, today.Month, 1), Collection = PartnerReceivable.CollectionErp,
            BodyHash = "teste", CreatedAt = now, UpdatedAt = now,
        };
        receivable.OriginId = partner.Id;
        db.Receivables.Add(receivable);
        db.PartnerReceivables.Add(partner);
        await db.SaveChangesAsync();
        return receivable.Id;
    }

    [Fact]
    public async Task Banco_simulado_emite_boleto_impagavel_e_o_pagamento_simulado_baixa_pelo_caminho_do_aviso()
    {
        var setup = await SimulatedAsync();
        var traps = tenancy.State<SandboxEgressTraps>();
        var receivableId = await PartnerTitleAsync(setup, "tit-pagar", 150m);
        var today = BusinessTime.Today(TimeProvider.System);

        Guid slipId;
        await using (var scope = await SimulatedScopeAsync(setup))
        {
            var version = await scope.ServiceProvider.GetRequiredService<TenantDbContext>().Receivables.AsNoTracking().Where(r => r.Id == receivableId).Select(r => r.Version).SingleAsync();
            var issued = await scope.ServiceProvider.GetRequiredService<BillingSlipService>()
                .IssueAsync(receivableId, new BillingSlipInput(setup.AccountId, today.AddDays(10), 2m, 1m, 0m, null, null, false, version), null);
            issued.IsSuccess.Should().BeTrue(issued.Error?.Message);
            slipId = issued.Value!.Slip.Id;
        }

        await using (var scope = await SimulatedScopeAsync(setup))
        {
            await scope.ServiceProvider.GetRequiredService<BillingSlipProcessor>().IssueAsync(slipId);
        }

        await using (var scope = await SimulatedScopeAsync(setup))
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            var slip = await db.BillingSlips.AsNoTracking().SingleAsync(s => s.Id == slipId);
            slip.Status.Should().Be(BillingSlipStatus.Issued, slip.FailureReason);
            slip.Provider.Should().Be(BankProvider.Simulated);
            slip.ProviderRequestId.Should().StartWith(SimulatedBankRules.RequestPrefix);
            slip.Barcode.Should().BeNull("sem código de barras (CA 3)");
            SimulatedBankRules.IsValidDigitableLine(slip.DigitableLine).Should().BeFalse();
            slip.DigitableLine.Should().StartWith(SimulatedBankRules.LineBankCode);
            slip.PixCopyPaste.Should().StartWith(SimulatedBankRules.PixPrefix);
            SimulatedBankRules.IsValidPixBrCode(slip.PixCopyPaste).Should().BeFalse();
            slip.QrCode.Should().BeNull("boleto simulado sai sem QR Code (CA 3)");
            slip.PdfAttachmentId.Should().NotBeNull();

            // CA 1: a Simulada abre sem decifrar nada.
            var integration = await db.BankIntegrations.AsNoTracking().SingleAsync(i => i.BankAccountId == setup.AccountId);
            using var credentials = scope.ServiceProvider.GetRequiredService<BankIntegrationService>().Open(integration);
            credentials.ClientId.Should().BeEmpty();
            credentials.Environment.Should().Be(BankEnvironment.Simulated);
        }

        await using (var scope = await SimulatedScopeAsync(setup))
        {
            var bank = scope.ServiceProvider.GetRequiredService<ISandboxBank>();
            var paid = await bank.PayAsync("tit-pagar", null);
            paid.IsSuccess.Should().BeTrue(paid.Error?.Message);
            paid.Value!.Status.Should().Be("paid");
            paid.Value.PaidAmount.Should().Be(150m);
        }

        await using (var scope = await SimulatedScopeAsync(setup))
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            (await db.BillingSlips.AsNoTracking().SingleAsync(s => s.Id == slipId)).Status.Should().Be(BillingSlipStatus.Paid);
            // Payload é jsonb (sem LIKE no banco): filtra em memória; o banco da empresa de teste é pequeno.
            (await db.OutboxMessages.AsNoTracking().Select(m => m.Payload).ToListAsync()).Count(p => p.Contains(receivableId.ToString()))
                .Should().BePositive("receivable.settled sai como em produção");
            (await db.AuditEntries.AsNoTracking().CountAsync(a => a.Action == SandboxBank.PaymentAudit && a.EntityId == receivableId.ToString())).Should().Be(1);

            var bank = scope.ServiceProvider.GetRequiredService<ISandboxBank>();
            (await bank.PayAsync("tit-pagar", null)).Error!.Code.Should().Be(SandboxBank.AlreadySettledCode);
            (await bank.PayAsync("nao-existe", null)).Error!.Type.Should().Be(BemAqui.SharedKernel.ErrorType.NotFound);
        }

        await using (var scope = await SimulatedScopeAsync(setup, setup.Grant with { AppId = Guid.NewGuid() }))
        {
            (await scope.ServiceProvider.GetRequiredService<ISandboxBank>().PayAsync("tit-pagar", null)).Error!.Type
                .Should().Be(BemAqui.SharedKernel.ErrorType.NotFound, "título de outro aplicativo: 404 igual ao inexistente");
        }

        traps.Calls.Should().BeEmpty("o banco simulado não sai da empresa");
    }

    /// <summary>Revisão M2: tratador que não baixa desfaz o "pago" do banco simulado (a nova tentativa funciona) e dois pagamentos ao mesmo tempo baixam uma vez.</summary>
    [Fact]
    public async Task Pagamento_simulado_e_atomico_e_dois_ao_mesmo_tempo_baixam_uma_vez()
    {
        var setup = await SimulatedAsync();
        var receivableId = await PartnerTitleAsync(setup, "tit-atomico", 90m);
        var today = BusinessTime.Today(TimeProvider.System);
        Guid slipId;
        await using (var scope = await SimulatedScopeAsync(setup))
        {
            var version = await scope.ServiceProvider.GetRequiredService<TenantDbContext>().Receivables.AsNoTracking().Where(r => r.Id == receivableId).Select(r => r.Version).SingleAsync();
            var issued = await scope.ServiceProvider.GetRequiredService<BillingSlipService>()
                .IssueAsync(receivableId, new BillingSlipInput(setup.AccountId, today.AddDays(10), 0m, 0m, 0m, null, null, false, version), null);
            issued.IsSuccess.Should().BeTrue(issued.Error?.Message);
            slipId = issued.Value!.Slip.Id;
        }

        await using (var scope = await SimulatedScopeAsync(setup))
        {
            await scope.ServiceProvider.GetRequiredService<BillingSlipProcessor>().IssueAsync(slipId);
        }

        // O "nosso" boleto deixa de conferir com a cobrança do simulador: o tratador ignora (Mismatch) e nada fica gravado.
        string reference;
        await using (var scope = await SimulatedScopeAsync(setup))
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            reference = await db.BillingSlips.AsNoTracking().Where(s => s.Id == slipId).Select(s => s.OurReference).SingleAsync();
            await db.Database.ExecuteSqlAsync($"UPDATE finance.billing_slips SET our_reference = {"DIVERGE" + reference[..Math.Min(reference.Length, 8)]} WHERE id = {slipId}");
            var refused = await scope.ServiceProvider.GetRequiredService<ISandboxBank>().PayAsync("tit-atomico", null);
            refused.Error!.Code.Should().Be(SandboxBank.NotSettledCode);
        }

        await using (var scope = await SimulatedScopeAsync(setup))
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            var requestId = await db.BillingSlips.AsNoTracking().Where(s => s.Id == slipId).Select(s => s.ProviderRequestId).SingleAsync();
            (await db.SimulatedBankSlips.AsNoTracking().SingleAsync(s => s.RequestId == requestId)).Status.Should().Be(SimulatedSlipStatus.Open, "a transação desfez o pago");
            (await db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivableId)).Status.Should().NotBe(ReceivableStatus.Paid);
            await db.Database.ExecuteSqlAsync($"UPDATE finance.billing_slips SET our_reference = {reference} WHERE id = {slipId}");
        }

        await using var first = await SimulatedScopeAsync(setup);
        await using var second = await SimulatedScopeAsync(setup);
        var results = await Task.WhenAll(
            first.ServiceProvider.GetRequiredService<ISandboxBank>().PayAsync("tit-atomico", null),
            second.ServiceProvider.GetRequiredService<ISandboxBank>().PayAsync("tit-atomico", null));
        results.Count(r => r.IsSuccess).Should().Be(1, "a cobrança simulada é travada e versionada");
        results.Single(r => r.IsFailure).Error!.Code.Should().Be(SandboxBank.AlreadySettledCode);

        await using (var scope = await SimulatedScopeAsync(setup))
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            (await db.ReceivableSettlements.AsNoTracking().CountAsync(s => s.ReceivableId == receivableId)).Should().Be(1);
            (await db.AuditEntries.AsNoTracking().CountAsync(a => a.Action == SandboxBank.PaymentAudit && a.EntityId == receivableId.ToString())).Should().Be(1);
        }
    }

    [Fact]
    public async Task Banco_simulado_recusa_em_91_fica_indisponivel_em_92_e_o_Inter_continua_barrado()
    {
        var setup = await SimulatedAsync();
        await using var scope = await SimulatedScopeAsync(setup);
        var integrations = scope.ServiceProvider.GetRequiredService<BankIntegrationService>();
        var allowed = await integrations.EffectsAllowedAsync(setup.AccountId);
        allowed.IsSuccess.Should().BeTrue(allowed.Error?.Message);
        var bank = scope.ServiceProvider.GetRequiredService<IBankBillingProvider>();
        var payer = new BillingPayer(PartyKind.PJ, "Cliente Exemplo", BemAqui.BuildingBlocks.Sandbox.SandboxDocuments.CustomerCnpjs[0], "01001000", "Rua", "1", null, "Centro", "São Paulo", "SP", null);
        BillingIssueRequest Request(decimal amount) => new("REF" + Guid.NewGuid().ToString("N")[..6], new BillingSlipTerms(amount, DateOnly.FromDateTime(DateTime.Today).AddDays(5), 0, 0, 0, null, null), payer);

        (await bank.IssueAsync(allowed.Value, Request(10.91m))).Failure!.Kind.Should().Be(BillingFailureKind.Rejected);
        (await bank.IssueAsync(allowed.Value, Request(10.92m))).Failure!.Kind.Should().Be(BillingFailureKind.Unavailable);
        var ok = await bank.IssueAsync(allowed.Value, Request(10.90m));
        ok.Ok.Should().BeTrue();
        (await bank.CancelAsync(allowed.Value, ok.Value!, BillingSlipCancelReason.ReceivableCancelled)).Ok.Should().BeTrue();
        (await bank.GetAsync(allowed.Value, ok.Value!)).Value!.Situation.Should().Be(BankSlipSituation.Cancelled);

        // Inter na empresa de teste continua barrado (INT-12a CA 11), mesmo com uma integração gravada.
        var inter = BankIntegration.For(setup.AccountId);
        BankEffectGuard.Check(inter, productionAllowed: true, DateTimeOffset.UtcNow, sandboxTenant: true)!.Code.Should().Be(BemAqui.BuildingBlocks.Sandbox.SandboxErrors.LiveOnlyCode);
    }

    [Fact]
    public async Task Vencimento_simulado_solta_o_aviso_de_vencido_e_as_linhas_entram_pelo_extrato_por_API()
    {
        var setup = await SimulatedAsync();
        var traps = tenancy.State<SandboxEgressTraps>();
        var receivableId = await PartnerTitleAsync(setup, "tit-vencer", 80m);
        var today = BusinessTime.Today(TimeProvider.System);

        await using (var scope = await SimulatedScopeAsync(setup))
        {
            var bank = scope.ServiceProvider.GetRequiredService<ISandboxBank>();
            var expired = await bank.ExpireAsync("tit-vencer");
            expired.IsSuccess.Should().BeTrue(expired.Error?.Message);
            expired.Value!.Overdue.Should().BeTrue();
            expired.Value.DueDate.Should().Be(today.AddDays(-1));

            var lines = await bank.AddStatementLinesAsync(new SandboxStatementLinesBody(SimulatedKey,
                [new SandboxStatementLineBody(today, 80m, "Recebimento de teste"), new SandboxStatementLineBody(today.AddDays(-2), -5.5m, "Tarifa de teste")]));
            lines.IsSuccess.Should().BeTrue(lines.Error?.Message);
            lines.Value!.Added.Should().Be(2);
            lines.Value.NewCount.Should().Be(2);

            (await bank.AddStatementLinesAsync(new SandboxStatementLinesBody("sem_mapa", [new SandboxStatementLineBody(today, 1m, "x")]))).Error!.Code
                .Should().Be(PartnerAccountMapService.UnknownAccountKeyCode);
            (await bank.AddStatementLinesAsync(new SandboxStatementLinesBody(SimulatedKey, []))).Error!.Type.Should().Be(BemAqui.SharedKernel.ErrorType.Validation);
        }

        await using (var scope = await SimulatedScopeAsync(setup))
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            (await db.PartnerReceivableOverdueNotices.AsNoTracking().CountAsync(n => n.ReceivableId == receivableId)).Should().Be(1, "receivable.overdue sai pela rotina de vencidos");
            (await db.BankStatementLines.AsNoTracking().CountAsync(l => l.BankAccountId == setup.AccountId && l.Source == StatementSource.Api)).Should().Be(2);
            (await db.AuditEntries.AsNoTracking().CountAsync(a => a.Action == SandboxBank.OverdueAudit || a.Action == SandboxBank.StatementAudit)).Should().BeGreaterThanOrEqualTo(2);
        }

        traps.Calls.Should().BeEmpty();
    }
}
