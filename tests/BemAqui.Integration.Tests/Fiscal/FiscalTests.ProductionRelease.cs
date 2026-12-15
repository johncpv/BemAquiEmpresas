using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Fiscal.Application;
using BemAqui.Fiscal.Domain;
using BemAqui.Integration.Tests.Platform;
using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Fiscal;

/// <summary>
/// LIB-02 (ADR 0064), integração com Testcontainers e o fake do Emissor: as pré-condições fiscais na tela, o pedido do Proprietário com o PDF da contadora
/// do momento, a aprovação do super admin que libera o ambiente Produção (o aviso leva a Configurações → Fiscal) e a suspensão que volta à homologação.
/// </summary>
public partial class FiscalTests
{
    private const string FiscalRelease = "/api/v1/settings/integrations/releases/fiscal";

    private sealed record RuleState(Guid Id, TaxRuleStatus Status, DateTimeOffset? ConfirmedAt, Guid? ConfirmedBy, bool NeedsReview, DateTimeOffset? ActivatedAt, Guid? ActivatedBy);

    private static async Task<JsonElement> ReleaseJsonAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<T> CatalogAsync<T>(Func<CatalogDbContext, Task<T>> query)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<CatalogDbContext>());
    }

    /// <summary>Emitente em produção no Emissor, com o CNPJ da empresa e o certificado válido; e uma regra ativa e conferida. Devolve o estado das regras mexidas.</summary>
    private async Task<List<RuleState>> FiscalReadyAsync(Tenant tenant)
    {
        await fixture.ConfigureAsync(tenant);
        await ResetSettingsAsync(tenant);
        await using var scope = await fixture.ScopeAsync(tenant);
        var db = scope.ServiceProvider.GetRequiredService<IFiscalDb>();
        var now = DateTimeOffset.UtcNow;
        var account = fixture.Fake(tenant).DefaultAccount();
        var settings = await db.FiscalIntegrationSettings.SingleAsync();
        settings.RecordApprovedTest(new FiscalAccountSnapshot(account.ClientId, account.TenantId, "47225005000186", "WSP", FiscalEnvironment.Production, account.Scopes, now.AddDays(200)), now);

        var rules = await db.TaxRules.ToListAsync();
        var touched = rules.Where(r => r.Status == TaxRuleStatus.Active && r.ConfirmedAt is null).ToList();
        if (!rules.Any(r => r.Status == TaxRuleStatus.Active))
        {
            touched.Add(rules.First(r => r.Status == TaxRuleStatus.Draft)); // nenhuma versão ativa: ativar um rascunho não esbarra em outra versão da mesma regra
        }

        var states = touched.Select(r => new RuleState(r.Id, r.Status, r.ConfirmedAt, r.ConfirmedBy, r.NeedsReview, r.ActivatedAt, r.ActivatedBy)).ToList();
        foreach (var rule in touched)
        {
            if (rule.Status != TaxRuleStatus.Active)
            {
                rule.Activate(Guid.Empty, now, self: false);
            }

            rule.Confirm(Guid.Empty, now);
        }

        await db.SaveChangesAsync();
        return states;
    }

    private async Task RestoreRulesAsync(Tenant tenant, List<RuleState> states)
    {
        await using var scope = await fixture.ScopeAsync(tenant);
        var db = scope.ServiceProvider.GetRequiredService<IFiscalDb>();
        foreach (var s in states)
        {
            await db.TaxRules.Where(r => r.Id == s.Id).ExecuteUpdateAsync(x => x
                .SetProperty(r => r.Status, s.Status).SetProperty(r => r.ConfirmedAt, s.ConfirmedAt).SetProperty(r => r.ConfirmedBy, s.ConfirmedBy)
                .SetProperty(r => r.NeedsReview, s.NeedsReview).SetProperty(r => r.ActivatedAt, s.ActivatedAt).SetProperty(r => r.ActivatedBy, s.ActivatedBy));
        }
    }

    private Task<int> DeleteReleasesAsync(Tenant tenant) => CatalogAsync(async db =>
    {
        // FK Restrict: o documento sai antes do pedido.
        var ids = db.ProductionReleaseRequests.Where(r => r.TenantId == tenant.Id).Select(r => r.Id);
        await db.ProductionReleaseDocuments.Where(d => ids.Contains(d.RequestId)).ExecuteDeleteAsync();
        return await db.ProductionReleaseRequests.Where(r => r.TenantId == tenant.Id).ExecuteDeleteAsync();
    });

    [Fact]
    public async Task Liberacao_fiscal_pede_com_o_PDF_da_contadora_aprova_para_Producao_e_suspende_de_volta_a_homologacao()
    {
        var tenant = fixture.Tenancy.TenantA;
        var before = await CatalogAsync(db => db.Tenants.Where(t => t.Id == tenant.Id).Select(t => t.FiscalEnvironmentAllowed).SingleAsync());
        await fixture.SetAllowanceAsync(tenant, FiscalEnvironmentAllowance.Homologation);
        var rules = await FiscalReadyAsync(tenant);
        try
        {
            var (ownerId, owner) = await fixture.ProvenActorAsync(tenant, FiscalFixture.HostA, owner: true, DateTimeOffset.UtcNow);

            // CA 1: os campos críticos ainda "A confirmar com a contadora" barram o pedido; conferidos, nada falta.
            var initial = await ReleaseJsonAsync(await owner.GetAsync(FiscalRelease));
            initial.GetProperty("state").GetString().Should().Be("NotReleased");
            initial.GetProperty("checks").EnumerateArray().Where(c => !c.GetProperty("ok").GetBoolean()).Select(c => c.GetProperty("code").GetString())
                .Should().Equal("settings_confirmed");
            (await ConfirmAsync(owner, [.. FiscalSettingKeys.CriticalFor(FiscalDocumentType.Nfe).Select(k => k.Key)])).StatusCode.Should().Be(HttpStatusCode.OK);
            (await ReleaseJsonAsync(await owner.GetAsync(FiscalRelease))).GetProperty("ready").GetBoolean().Should().BeTrue();

            // CA 3: o pedido guarda o PDF da contadora daquele momento.
            var pending = await ReleaseJsonAsync(await owner.PostAsJsonAsync(FiscalRelease, new { acknowledged = true }));
            pending.GetProperty("state").GetString().Should().Be("Pending");
            var request = await CatalogAsync(db => db.ProductionReleaseRequests.AsNoTracking().SingleAsync(r => r.TenantId == tenant.Id && r.Kind == "fiscal" && r.Status == ProductionReleaseStatus.Pending));
            var stored = await CatalogAsync(db => db.ProductionReleaseDocuments.AsNoTracking().SingleAsync(d => d.RequestId == request.Id));
            stored.Content.Take(4).Should().Equal("%PDF"u8.ToArray());
            request.Evidence.Should().NotContain(FiscalFixture.ApiKey);

            // O super admin vê a marca do PDF na fila, baixa o arquivo e aprova: o ambiente Produção fica liberado na hora.
            var admin = await PlatformAdminSession.CreateAsync(fixture.Factory, fixture.Tenancy.CatalogConnection);
            var platform = PlatformAdminSession.Client(fixture.Factory, admin.Cookie);
            var queue = await platform.GetFromJsonAsync<JsonElement>("/api/v1/platform/releases");
            queue.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == request.Id).GetProperty("hasDocument").GetBoolean().Should().BeTrue();
            var download = await platform.GetAsync($"/api/v1/platform/releases/{request.Id}/document");
            download.StatusCode.Should().Be(HttpStatusCode.OK);
            download.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
            (await download.Content.ReadAsByteArrayAsync()).Should().Equal(stored.Content);
            (await fixture.Platform().GetAsync($"/api/v1/platform/releases/{request.Id}/document")).IsSuccessStatusCode.Should().BeFalse("sem a sessão do super admin");

            var approved = await platform.PostAsJsonAsync($"/api/v1/platform/releases/{request.Id}/approve", new { totpCode = admin.Authenticator.Next() });
            approved.StatusCode.Should().Be(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
            (await CatalogAsync(db => db.Tenants.Where(t => t.Id == tenant.Id).Select(t => t.FiscalEnvironmentAllowed).SingleAsync())).Should().Be(FiscalEnvironmentAllowance.Production);
            (await ReleaseJsonAsync(await owner.GetAsync(FiscalRelease))).GetProperty("state").GetString().Should().Be("Released");

            // CA 2: o aviso leva a Configurações → Fiscal, onde se liga a emissão com valor fiscal.
            (await fixture.QueryAsync(tenant, db => db.Notifications.AnyAsync(n => n.UserId == ownerId && n.Link == "/app/configuracoes/fiscal"))).Should().BeTrue();

            // Suspender volta ao ambiente de antes da aprovação (homologação).
            var suspended = await platform.PostAsJsonAsync($"/api/v1/platform/tenants/{tenant.Key}/releases/fiscal/suspend",
                new { reason = "Contadora pediu para revisar o CFOP antes.", totpCode = admin.Authenticator.Next() });
            suspended.StatusCode.Should().Be(HttpStatusCode.OK, await suspended.Content.ReadAsStringAsync());
            (await CatalogAsync(db => db.Tenants.Where(t => t.Id == tenant.Id).Select(t => t.FiscalEnvironmentAllowed).SingleAsync())).Should().Be(FiscalEnvironmentAllowance.Homologation);
        }
        finally
        {
            await DeleteReleasesAsync(tenant);
            await fixture.SetAllowanceAsync(tenant, before);
            await RestoreRulesAsync(tenant, rules);
            await ResetSettingsAsync(tenant);
        }
    }

    [Fact]
    public async Task Regra_fiscal_mudada_depois_do_pedido_derruba_o_pedido()
    {
        var tenant = fixture.Tenancy.TenantA;
        var before = await CatalogAsync(db => db.Tenants.Where(t => t.Id == tenant.Id).Select(t => t.FiscalEnvironmentAllowed).SingleAsync());
        await fixture.SetAllowanceAsync(tenant, FiscalEnvironmentAllowance.Homologation);
        var rules = await FiscalReadyAsync(tenant);
        RuleState? changed = null;
        try
        {
            var (_, owner) = await fixture.ProvenActorAsync(tenant, FiscalFixture.HostA, owner: true, DateTimeOffset.UtcNow);
            (await ConfirmAsync(owner, [.. FiscalSettingKeys.CriticalFor(FiscalDocumentType.Nfe).Select(k => k.Key)])).StatusCode.Should().Be(HttpStatusCode.OK);
            (await ReleaseJsonAsync(await owner.PostAsJsonAsync(FiscalRelease, new { acknowledged = true }))).GetProperty("state").GetString().Should().Be("Pending");

            // A contadora confere de novo uma regra ativa (nova ConfirmedAt): a configuração mudou, então o PDF guardado já não é o que se aprovaria.
            var rule = await fixture.FiscalAsync(tenant, db => db.TaxRules.AsNoTracking().Where(r => r.Status == TaxRuleStatus.Active && r.ConfirmedAt != null)
                .Select(r => new RuleState(r.Id, r.Status, r.ConfirmedAt, r.ConfirmedBy, r.NeedsReview, r.ActivatedAt, r.ActivatedBy)).FirstAsync());
            changed = rule;
            await fixture.FiscalAsync(tenant, db => db.TaxRules.Where(r => r.Id == rule.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(r => r.ConfirmedAt, rule.ConfirmedAt!.Value.AddMinutes(1))));

            (await ReleaseJsonAsync(await owner.GetAsync(FiscalRelease))).GetProperty("state").GetString().Should().NotBe("Pending");
            (await CatalogAsync(db => db.ProductionReleaseRequests.AsNoTracking().Where(r => r.TenantId == tenant.Id && r.Kind == "fiscal").Select(r => r.Status).SingleAsync()))
                .Should().Be(ProductionReleaseStatus.Invalidated);
        }
        finally
        {
            await DeleteReleasesAsync(tenant);
            await fixture.SetAllowanceAsync(tenant, before);
            if (changed is not null)
            {
                rules.Insert(0, changed); // antes: se a regra também foi mexida no preparo, vale o estado original dela
            }

            await RestoreRulesAsync(tenant, rules);
            await ResetSettingsAsync(tenant);
        }
    }
}
