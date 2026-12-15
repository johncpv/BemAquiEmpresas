using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Security;
using BemAqui.Finance.Application;
using BemAqui.Finance.Domain;
using BemAqui.Host.Cli;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Finance;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Finance.BankIntegrationFixture;

namespace BemAqui.Integration.Tests.Platform;

/// <summary>
/// LIB-01 (ADR 0064), integração com Testcontainers e o fake do Inter: pedir (Proprietário, ciência, 2FA, pré-condições, um pendente), aprovar com o 2FA
/// do super admin (vale sem deploy, aviso e auditoria), recusar com motivo, o pedido que cai com a troca do certificado, suspender (inclusive a liberação
/// feita por SQL), o token de aplicativo que não pede, e nenhum segredo no pedido, na auditoria ou no log.
/// </summary>
public sealed class ProductionReleaseTests(BankIntegrationFixture fixture) : IClassFixture<BankIntegrationFixture>
{
    private const string Canary = "CANARIO-LIB01-5c2e";
    private const string PlatformHost = "plataforma.bemaquiapp.com.br";
    private const string Password = "frase longa do super admin";
    private const string Releases = "/api/v1/settings/integrations/releases/bank";

    private sealed record Admin(string Cookie, TestAuthenticator Authenticator);

    private sealed record Ready(HttpClient Owner, Guid OwnerId, Guid Account, string ClientId);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    /// <summary>Limpa os pedidos do tenant A e desliga a marca (os testes da classe dividem o tenant).</summary>
    private async Task ResetAsync()
    {
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            await db.ProductionReleaseRequests.Where(r => r.TenantId == fixture.Tenancy.TenantA.Id).ExecuteDeleteAsync();
        }

        await fixture.SetProductionAllowedAsync(fixture.Tenancy.TenantA, false);
    }

    /// <summary>Conta do Inter em Produção, testada agora, com multa e juros conferidos: todas as pré-condições atendidas.</summary>
    private async Task<Ready> ReadyAsync(TestInterCertificate? certificate = null)
    {
        var tenant = fixture.Tenancy.TenantA;
        var (ownerId, owner, _) = await fixture.ActorAsync(tenant, HostA, owner: true, recentTwoFactor: true);
        var account = await BankAccountAsync(owner);
        var clientId = "lib-" + Guid.NewGuid().ToString("N")[..12];
        fixture.Inter.Account(clientId).ClientSecret = Canary;
        var saved = await owner.PutAsync($"{Base}/{account}", Form(clientId, Canary, certificate ?? TestInterCertificate.Create(), "Production"));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        (await JsonAsync(await owner.PostAsync($"{Base}/{account}/test", null))).GetProperty("ok").GetBoolean().Should().BeTrue();
        foreach (var (key, _) in BillingSettingsService.Reviewable)
        {
            var confirmed = await owner.PostAsJsonAsync("/api/v1/settings/billing/confirm", new { key });
            confirmed.StatusCode.Should().Be(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
        }

        return new Ready(owner, ownerId, account, clientId);
    }

    private static Task<HttpResponseMessage> RequestAsync(HttpClient client, Guid account, bool acknowledged = true) =>
        client.PostAsJsonAsync(Releases, new { bankAccountId = account, acknowledged });

    private static async Task<JsonElement> ViewAsync(HttpClient client, Guid account) => await JsonAsync(await client.GetAsync($"{Releases}?bankAccountId={account}"));

    private HttpClient Platform(string? cookie = null)
    {
        var client = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Host = PlatformHost;
        client.DefaultRequestHeaders.Add("Origin", "https://" + PlatformHost);
        client.DefaultRequestHeaders.Add("X-CSRF", "1");
        if (cookie is not null)
        {
            client.DefaultRequestHeaders.Add("Cookie", "__Host-bq_pa=" + cookie);
        }

        return client;
    }

    /// <summary>Super admin pela CLI, com senha e 2FA confirmados (o mesmo caminho do <see cref="PlatformAuthTests"/>).</summary>
    private async Task<Admin> AdminAsync()
    {
        var email = "admin-" + Guid.NewGuid().ToString("N")[..12] + "@bemaquiapp.com.br";
        var output = new StringWriter();
        var exit = await CliCommand.RunAsync(["platform-admin", "create", "--email", email], c => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = fixture.Tenancy.CatalogConnection,
            ["DataProtection:CertificatePath"] = TestCertificates.Primary,
            ["DataProtection:CertificatePassword"] = TestCertificates.Password,
            ["DataProtection:AllowKeyRingCreation"] = "false",
        }), output);
        exit.Should().Be(0, output.ToString());
        var link = output.ToString().Split('\n').Single(l => l.Contains("/plataforma/definir-senha?token=", StringComparison.Ordinal)).Trim();
        var token = Uri.UnescapeDataString(link[(link.IndexOf("token=", StringComparison.Ordinal) + 6)..]);
        (await Platform().PostAsJsonAsync("/api/v1/platform/auth/set-password", new { token, password = Password })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var challenge = await JsonAsync(await Platform().PostAsJsonAsync("/api/v1/platform/auth/login", new { email, password = Password }));
        var setup = await JsonAsync(await Platform().PostAsJsonAsync("/api/v1/platform/auth/2fa/setup", new { challenge = challenge.GetProperty("challenge").GetString() }));
        var authenticator = new TestAuthenticator(Base32.Decode(setup.GetProperty("manualKey").GetString()!));
        var confirmed = await Platform().PostAsJsonAsync("/api/v1/platform/auth/2fa/confirm", new { challenge = challenge.GetProperty("challenge").GetString(), code = authenticator.Next() });
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        var cookie = confirmed.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-bq_pa=", StringComparison.Ordinal)).Split(';')[0]["__Host-bq_pa=".Length..];
        return new Admin(cookie, authenticator);
    }

    private async Task<T> CatalogAsync<T>(Func<CatalogDbContext, Task<T>> query)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<CatalogDbContext>());
    }

    private async Task<bool> EffectsAllowedAsync(Guid account)
    {
        await using var scope = await fixture.ScopeAsync(fixture.Tenancy.TenantA);
        return (await scope.ServiceProvider.GetRequiredService<BankIntegrationService>().EffectsAllowedAsync(account)).IsSuccess;
    }

    [Fact]
    public async Task Proprietario_pede_com_ciencia_e_2FA_super_admin_aprova_e_vale_sem_deploy_e_depois_suspende()
    {
        await ResetAsync();
        var tenant = fixture.Tenancy.TenantA;
        var keys = BillingSettingsService.Reviewable.Select(r => r.Key).ToArray();
        await fixture.QueryAsync(tenant, db => db.FinanceParameters.Where(p => keys.Contains(p.Key))
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.ReviewState, ParameterReviewState.ToConfirm)));
        var (ownerId, owner, _) = await fixture.ActorAsync(tenant, HostA, owner: true, recentTwoFactor: true);
        var account = await BankAccountAsync(owner);
        var clientId = "lib-" + Guid.NewGuid().ToString("N")[..12];
        fixture.Inter.Account(clientId).ClientSecret = Canary;
        (await owner.PutAsync($"{Base}/{account}", Form(clientId, Canary, TestInterCertificate.Create(), "Production"))).StatusCode.Should().Be(HttpStatusCode.OK);
        await owner.PostAsync($"{Base}/{account}/test", null);

        // CA 1: situação "Não liberada" e as pré-condições uma a uma; falta só a conferência de multa e juros.
        var initial = await ViewAsync(owner, account);
        initial.GetProperty("state").GetString().Should().Be("NotReleased");
        initial.GetProperty("isOwner").GetBoolean().Should().BeTrue();
        initial.GetProperty("ready").GetBoolean().Should().BeFalse();
        initial.GetProperty("checks").EnumerateArray().Where(c => !c.GetProperty("ok").GetBoolean()).Select(c => c.GetProperty("code").GetString())
            .Should().Equal("billing_reviewed");
        Code(await JsonAsync(await RequestAsync(owner, account))).Should().Be("production_release_preconditions");

        foreach (var (key, _) in BillingSettingsService.Reviewable)
        {
            (await owner.PostAsJsonAsync("/api/v1/settings/billing/confirm", new { key })).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await ViewAsync(owner, account)).GetProperty("ready").GetBoolean().Should().BeTrue();

        // CA 2: sem a ciência, 422; quem não é do Proprietário, 403; sem a prova recente do 2FA, 403 two_factor_required.
        (await RequestAsync(owner, account, acknowledged: false)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var (_, editor, _) = await fixture.ActorAsync(tenant, HostA, owner: false, recentTwoFactor: true, "settings.view", "settings.edit", "finance.view");
        var notOwner = await RequestAsync(editor, account);
        notOwner.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await JsonAsync(notOwner)).GetProperty("detail").GetString().Should().Be("Só quem é do grupo Proprietário pede a liberação.");
        (await ViewAsync(editor, account)).GetProperty("canRequest").GetBoolean().Should().BeFalse();
        var stamp = await fixture.StampAsync(tenant, ownerId);
        var stale = await RequestAsync(fixture.Client(tenant, HostA, ownerId, stamp, otpAt: null), account);
        Code(await JsonAsync(stale)).Should().Be("two_factor_required");
        (await CatalogAsync(db => db.ProductionReleaseRequests.AnyAsync(r => r.TenantId == tenant.Id))).Should().BeFalse();

        // CA 2 e 3: o pedido fica "Aguardando o BemAqui"; pedir de novo devolve o mesmo, sem segundo registro; alerta aos super admins.
        var requested = await RequestAsync(owner, account);
        requested.StatusCode.Should().Be(HttpStatusCode.OK, await requested.Content.ReadAsStringAsync());
        var pending = await JsonAsync(requested);
        pending.GetProperty("state").GetString().Should().Be("Pending");
        var number = pending.GetProperty("number").GetInt64();
        (await JsonAsync(await RequestAsync(owner, account))).GetProperty("number").GetInt64().Should().Be(number);
        (await CatalogAsync(db => db.ProductionReleaseRequests.CountAsync(r => r.TenantId == tenant.Id))).Should().Be(1);
        fixture.Alerts.Raised.Should().Contain(a => a.Kind == AlertKinds.ProductionRelease && a.Tenant == tenant.Key);

        // CA 9: nenhum segredo no pedido nem na auditoria; a impressão digital do certificado está na evidência.
        var row = await CatalogAsync(db => db.ProductionReleaseRequests.AsNoTracking().SingleAsync(r => r.TenantId == tenant.Id));
        row.Evidence.Should().NotContain(Canary).And.NotContain(clientId).And.NotContain("PRIVATE KEY").And.Contain("Impressão digital");

        // CA 4 e 5: o super admin vê a fila e aprova com o código; a marca liga na hora (o resolvedor já vê).
        var admin = await AdminAsync();
        var platform = Platform(admin.Cookie);
        var queue = await platform.GetStringAsync("/api/v1/platform/releases");
        queue.Should().Contain(row.Id.ToString()).And.NotContain(Canary);
        (await platform.PostAsJsonAsync($"/api/v1/platform/releases/{row.Id}/approve", new { totpCode = "000000" })).StatusCode.Should().NotBe(HttpStatusCode.OK);
        var approved = await platform.PostAsJsonAsync($"/api/v1/platform/releases/{row.Id}/approve", new { totpCode = admin.Authenticator.Next() });
        approved.StatusCode.Should().Be(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
        (await JsonAsync(approved)).GetProperty("status").GetString().Should().Be("Approved");
        (await EffectsAllowedAsync(account)).Should().BeTrue("a aprovação vale sem deploy");
        (await ViewAsync(owner, account)).GetProperty("state").GetString().Should().Be("Released");

        // CA 6 e 8: aviso aos Proprietários (sino e e-mail) com o próximo passo; auditoria no tenant e no catálogo.
        (await fixture.QueryAsync(tenant, db => db.Notifications.AnyAsync(n => n.UserId == ownerId && n.Link == "/app/configuracoes/integracoes/inter/" + account))).Should().BeTrue();
        (await fixture.QueryAsync(tenant, db => db.EmailLogs.AnyAsync(e => e.Template == "production-release-decided"))).Should().BeTrue();
        (await fixture.QueryAsync(tenant, db => db.AuditEntries.Where(a => a.Entity == "ProductionRelease").Select(a => a.Action).ToListAsync()))
            .Should().Contain(["ProductionReleaseRequested", "ProductionReleaseApproved"]);
        var catalogAudit = await CatalogAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.EntityId == row.Id.ToString()).ToListAsync());
        catalogAudit.Select(a => a.Action).Should().Contain(["ProductionReleaseRequested", "ProductionReleaseApproved"]);
        catalogAudit.Should().OnlyContain(a => !a.Changes.Contains(Canary));

        // CA 8: suspender pede o motivo; desliga na hora e a empresa vê "Suspensa" com o motivo.
        (await platform.PostAsJsonAsync($"/api/v1/platform/tenants/{tenant.Key}/releases/bank/suspend", new { reason = "curto", totpCode = "000000" }))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var suspended = await platform.PostAsJsonAsync($"/api/v1/platform/tenants/{tenant.Key}/releases/bank/suspend",
            new { reason = "Cobrança suspensa a pedido do financeiro", totpCode = admin.Authenticator.Next() });
        suspended.StatusCode.Should().Be(HttpStatusCode.OK, await suspended.Content.ReadAsStringAsync());
        (await EffectsAllowedAsync(account)).Should().BeFalse();
        var after = await ViewAsync(owner, account);
        after.GetProperty("state").GetString().Should().Be("Suspended");
        after.GetProperty("reason").GetString().Should().Be("Cobrança suspensa a pedido do financeiro");

        fixture.RenderedLogs().Should().NotContain(Canary);
        await ResetAsync();
    }

    [Fact]
    public async Task Recusa_pede_motivo_e_a_troca_do_certificado_derruba_o_pedido_na_tela_e_na_aprovacao()
    {
        await ResetAsync();
        var tenant = fixture.Tenancy.TenantA;
        var s = await ReadyAsync();
        var admin = await AdminAsync();
        var platform = Platform(admin.Cookie);

        // CA 5: recusar exige o motivo; a empresa vê "Recusada" com o motivo e recebe o aviso.
        var first = await JsonAsync(await RequestAsync(s.Owner, s.Account));
        var firstId = await CatalogAsync(db => db.ProductionReleaseRequests.Where(r => r.TenantId == tenant.Id && r.Number == first.GetProperty("number").GetInt64()).Select(r => r.Id).SingleAsync());
        (await platform.PostAsJsonAsync($"/api/v1/platform/releases/{firstId}/refuse", new { reason = "", totpCode = "000000" })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var refused = await platform.PostAsJsonAsync($"/api/v1/platform/releases/{firstId}/refuse", new { reason = "O titular do certificado não confere com a conta.", totpCode = admin.Authenticator.Next() });
        refused.StatusCode.Should().Be(HttpStatusCode.OK, await refused.Content.ReadAsStringAsync());
        var view = await ViewAsync(s.Owner, s.Account);
        view.GetProperty("state").GetString().Should().Be("Refused");
        view.GetProperty("reason").GetString().Should().Be("O titular do certificado não confere com a conta.");
        (await fixture.QueryAsync(tenant, db => db.Notifications.AnyAsync(n => n.UserId == s.OwnerId && n.Link == "/app/configuracoes/integracoes/inter/" + s.Account))).Should().BeTrue();

        // CA 6: pede de novo e troca o certificado: a tela derruba o pedido e explica.
        var second = await JsonAsync(await RequestAsync(s.Owner, s.Account));
        second.GetProperty("state").GetString().Should().Be("Pending");
        (await s.Owner.PostAsync($"{Base}/{s.Account}/rotate", Form(string.Empty, string.Empty, TestInterCertificate.Create(), environment: string.Empty))).StatusCode.Should().Be(HttpStatusCode.OK);
        var dropped = await ViewAsync(s.Owner, s.Account);
        dropped.GetProperty("state").GetString().Should().NotBe("Pending");
        dropped.GetProperty("notice").GetString().Should().StartWith($"O pedido nº {second.GetProperty("number").GetInt64()} caiu");
        (await CatalogAsync(db => db.ProductionReleaseRequests.Where(r => r.Number == second.GetProperty("number").GetInt64()).Select(r => r.Status).SingleAsync()))
            .Should().Be(ProductionReleaseStatus.Invalidated);

        // CA 6, na aprovação: a evidência de agora difere da do pedido; não liga a marca e o pedido cai.
        await s.Owner.PostAsync($"{Base}/{s.Account}/test", null);
        var third = await JsonAsync(await RequestAsync(s.Owner, s.Account));
        var thirdId = await CatalogAsync(db => db.ProductionReleaseRequests.Where(r => r.TenantId == tenant.Id && r.Number == third.GetProperty("number").GetInt64()).Select(r => r.Id).SingleAsync());
        (await s.Owner.PostAsync($"{Base}/{s.Account}/rotate", Form(string.Empty, string.Empty, TestInterCertificate.Create(), environment: string.Empty))).StatusCode.Should().Be(HttpStatusCode.OK);
        var stale = await platform.PostAsJsonAsync($"/api/v1/platform/releases/{thirdId}/approve", new { totpCode = admin.Authenticator.Next() });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(stale)).Should().Be("production_release_evidence_changed");
        (await CatalogAsync(db => db.ProductionReleaseRequests.Where(r => r.Id == thirdId).Select(r => r.Status).SingleAsync())).Should().Be(ProductionReleaseStatus.Invalidated);
        (await EffectsAllowedAsync(s.Account)).Should().BeFalse();
        await ResetAsync();
    }

    [Fact]
    public async Task Liberacao_feita_por_SQL_aparece_sem_pedido_e_pode_ser_suspensa()
    {
        await ResetAsync();
        var tenant = fixture.Tenancy.TenantA;
        var s = await ReadyAsync();
        await fixture.SetProductionAllowedAsync(tenant, true);

        (await ViewAsync(s.Owner, s.Account)).GetProperty("state").GetString().Should().Be("ReleasedWithoutRequest");
        var admin = await AdminAsync();
        var platform = Platform(admin.Cookie);
        var tab = await JsonAsync(await platform.GetAsync($"/api/v1/platform/tenants/{tenant.Key}/releases"));
        tab.GetProperty("kinds").EnumerateArray().Single(k => k.GetProperty("kind").GetString() == "bank").GetProperty("state").GetString().Should().Be("ReleasedWithoutRequest");

        var suspended = await platform.PostAsJsonAsync($"/api/v1/platform/tenants/{tenant.Key}/releases/bank/suspend",
            new { reason = "Ligada por SQL sem pedido; refazer pela tela.", totpCode = admin.Authenticator.Next() });
        suspended.StatusCode.Should().Be(HttpStatusCode.OK, await suspended.Content.ReadAsStringAsync());
        (await CatalogAsync(db => db.ProductionReleaseRequests.AsNoTracking().SingleAsync(r => r.TenantId == tenant.Id)))
            .Should().Match<ProductionReleaseRequest>(r => r.Manual && r.Status == ProductionReleaseStatus.Suspended);
        (await CatalogAsync(db => db.Tenants.Where(t => t.Id == tenant.Id).Select(t => t.BankProductionAllowed).SingleAsync())).Should().BeFalse();
        (await EffectsAllowedAsync(s.Account)).Should().BeFalse();
        (await ViewAsync(s.Owner, s.Account)).GetProperty("state").GetString().Should().Be("Suspended");
        await ResetAsync();
    }

    [Fact]
    public async Task Aprovar_e_recusar_ao_mesmo_tempo_fecham_o_pedido_uma_vez_so_e_a_marca_segue_a_decisao()
    {
        await ResetAsync();
        var tenant = fixture.Tenancy.TenantA;
        var s = await ReadyAsync();
        var first = await AdminAsync();
        var second = await AdminAsync();
        var number = (await JsonAsync(await RequestAsync(s.Owner, s.Account))).GetProperty("number").GetInt64();
        var id = await CatalogAsync(db => db.ProductionReleaseRequests.Where(r => r.TenantId == tenant.Id && r.Number == number).Select(r => r.Id).SingleAsync());

        // Buraco A: as duas decisões chegam juntas; só uma fecha o pedido e a outra recebe "não está mais aguardando".
        var approveCode = first.Authenticator.Next();
        var refuseCode = second.Authenticator.Next();
        var responses = await Task.WhenAll(
            Platform(first.Cookie).PostAsJsonAsync($"/api/v1/platform/releases/{id}/approve", new { totpCode = approveCode }),
            Platform(second.Cookie).PostAsJsonAsync($"/api/v1/platform/releases/{id}/refuse", new { reason = "Recusa enviada junto com a aprovação.", totpCode = refuseCode }));
        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1, string.Join(" | ", await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()))));
        var loser = responses.Single(r => r.StatusCode != HttpStatusCode.OK);
        loser.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(loser)).Should().Be("production_release_not_pending");

        var status = await CatalogAsync(db => db.ProductionReleaseRequests.Where(r => r.Id == id).Select(r => r.Status).SingleAsync());
        status.Should().BeOneOf(ProductionReleaseStatus.Approved, ProductionReleaseStatus.Refused);
        (await CatalogAsync(db => db.Tenants.Where(t => t.Id == tenant.Id).Select(t => t.BankProductionAllowed).SingleAsync()))
            .Should().Be(status == ProductionReleaseStatus.Approved, "a marca segue a decisão que fechou o pedido");

        // Em sequência: a decisão tomada não é sobrescrita, nem por outra decisão nem pela tela do tenant.
        Code(await JsonAsync(await Platform(first.Cookie).PostAsJsonAsync($"/api/v1/platform/releases/{id}/refuse", new { reason = "Recusa depois da decisão.", totpCode = "000000" })))
            .Should().Be("production_release_not_pending");
        await ViewAsync(s.Owner, s.Account);
        (await CatalogAsync(db => db.ProductionReleaseRequests.Where(r => r.Id == id).Select(r => r.Status).SingleAsync())).Should().Be(status);
        await ResetAsync();
    }

    [Fact]
    public async Task Conta_de_outro_tenant_e_empresa_de_teste_ou_inativa_nao_sao_liberadas()
    {
        await ResetAsync();
        var tenant = fixture.Tenancy.TenantA;
        var s = await ReadyAsync();

        // IDOR: a conta do Inter de outro tenant não existe neste banco; nada é gravado.
        var (_, ownerB, _) = await fixture.ActorAsync(fixture.Tenancy.TenantB, HostB, owner: true, recentTwoFactor: true);
        var foreign = await BankAccountAsync(ownerB);
        var cross = await RequestAsync(s.Owner, foreign);
        cross.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(cross)).Should().Be("production_release_preconditions");
        (await CatalogAsync(db => db.ProductionReleaseRequests.AnyAsync(r => r.TenantId == tenant.Id))).Should().BeFalse();

        var number = (await JsonAsync(await RequestAsync(s.Owner, s.Account))).GetProperty("number").GetInt64();
        var id = await CatalogAsync(db => db.ProductionReleaseRequests.Where(r => r.TenantId == tenant.Id && r.Number == number).Select(r => r.Id).SingleAsync());
        var platform = Platform((await AdminAsync()).Cookie);
        var approve = $"/api/v1/platform/releases/{id}/approve";

        // Empresa suspensa no catálogo: não aprova (a recusa continua possível).
        await fixture.Tenancy.SetStatusAsync(tenant.Id, suspended: true);
        try
        {
            Code(await JsonAsync(await platform.PostAsJsonAsync(approve, new { totpCode = "000000" }))).Should().Be("production_release_tenant_not_active");
        }
        finally
        {
            await fixture.Tenancy.SetStatusAsync(tenant.Id, suspended: false);
        }

        // Empresa de teste (a marca de teste é imutável no catálogo: um tenant de teste só no catálogo, com um pedido pendente): não aprova.
        var key = "sbx-lib" + Guid.NewGuid().ToString("N")[..8];
        var sandbox = Tenant.CreateSandbox(Guid.CreateVersion7(), key, "Empresa de teste LIB", "tenant_" + key.Replace('-', '_'), "cifra-de-teste", DateTimeOffset.UtcNow, "dev@parceiro.test");
        var sandboxRequest = new ProductionReleaseRequest { TenantId = sandbox.Id, Kind = "bank", RequestedAt = DateTimeOffset.UtcNow, Evidence = "{}", Fingerprint = "x" };
        await CatalogAsync(async db =>
        {
            db.Tenants.Add(sandbox);
            await db.SaveChangesAsync();
            db.ProductionReleaseRequests.Add(sandboxRequest);
            return await db.SaveChangesAsync();
        });
        try
        {
            Code(await JsonAsync(await platform.PostAsJsonAsync($"/api/v1/platform/releases/{sandboxRequest.Id}/approve", new { totpCode = "000000" }))).Should().Be("live_only");
        }
        finally
        {
            await CatalogAsync(db => db.ProductionReleaseRequests.Where(r => r.TenantId == sandbox.Id).ExecuteDeleteAsync());
            await CatalogAsync(db => db.Tenants.Where(t => t.Id == sandbox.Id).ExecuteDeleteAsync());
        }

        (await CatalogAsync(db => db.ProductionReleaseRequests.Where(r => r.Id == id).Select(r => r.Status).SingleAsync())).Should().Be(ProductionReleaseStatus.Pending);
        (await CatalogAsync(db => db.Tenants.Where(t => t.Id == tenant.Id).Select(t => t.BankProductionAllowed).SingleAsync())).Should().BeFalse();
        await ResetAsync();
    }

    [Fact]
    public async Task Token_de_aplicativo_nao_pede_a_liberacao()
    {
        await ResetAsync();
        var tenant = fixture.Tenancy.TenantA;
        var s = await ReadyAsync();
        var token = AppClaims.AccessPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        await using (var scope = await fixture.ScopeAsync(tenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            var app = new ConnectedApp { ClientId = "lib-" + Guid.NewGuid().ToString("N")[..8], Name = "App LIB-01", RequiredModule = "conecta", CreatedAt = now };
            db.ConnectedApps.Add(app);
            await db.SaveChangesAsync();
            var connection = AppConnection.Create(app.Id, s.OwnerId, ["finance.view", "settings.edit"], "Loja de teste", now);
            db.AppConnections.Add(connection);
            db.AppTokens.Add(new AppToken
            {
                TokenHash = OpaqueToken.Hash(token), Kind = AppTokenKind.Access, ConnectionId = connection.Id, FamilyId = Guid.NewGuid(), CreatedAt = now,
                ExpiresAt = now + AppToken.AccessLifetime,
            });
            await db.SaveChangesAsync();
        }

        var app2 = fixture.Factory.CreateClient();
        app2.DefaultRequestHeaders.Host = HostA;
        app2.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await RequestAsync(app2, s.Account);
        response.IsSuccessStatusCode.Should().BeFalse();
        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        (await CatalogAsync(db => db.ProductionReleaseRequests.AnyAsync(r => r.TenantId == tenant.Id))).Should().BeFalse();
    }
}
