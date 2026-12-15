using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.ConnectedApps;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using BemAqui.Production.Contracts;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// INT-15: saúde da integração por aplicativo, com PostgreSQL real e o catálogo de verdade. Prova as regras desta story: a recusa gravada sem corpo pelo grupo do
/// contrato parceiro (CA 4), o lote que falta depois do prazo na saúde e na pauta de quem tem <c>finance.view</c> (CA 2), os valores só com <c>finance.view</c>, o prazo
/// configurável, o vazio (CA 6), e "Enviar teste" e "Trocar segredo" dos avisos do parceiro (2FA, Proprietário, segredo nunca devolvido, auditoria). As três camadas por
/// rota já são varridas por <c>EndpointAuthorizationTests</c>.
/// </summary>
public class PartnerHealthTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string HostA = "a.localhost";

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string NewApp() => "saude-" + Guid.NewGuid().ToString("N")[..8];

    private static string Health(string clientId) => "/api/v1/connected-apps/partners/" + clientId + "/health";

    private WebApplicationFactory<Program> Factory => tenancy.Shared("parceiros-saude", b =>
    {
        b.UseSetting("Integrations:Conecta:StartUrl", "https://conecta.test/conectar");
        b.UseSetting("Integrations:Conecta:RedirectUris:0", "https://conecta.test/oauth/callback");
        b.UseSetting("Integrations:Conecta:ClientSecretHash", Sha("segredo-do-conecta"));
        b.UseSetting("Integrations:AppRateLimit:TokenPerMinute", "100000");
        b.UseSetting("Integrations:PartnerApps:StaleGrace", "00:00:00");
        b.UseSetting("Agenda:SourceTimeoutMs", "5000");
    });

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    private async Task<AsyncServiceScope> ScopeAsync()
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task<T> DbAsync<T>(Func<TenantDbContext, Task<T>> action)
    {
        await using var scope = await ScopeAsync();
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    private async Task<string> PartnerAsync(string? webhookUrl = null)
    {
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(tenancy.TenantA.Id,
                [new ModuleReleaseChange(ModuleCatalog.PartnerAppsCode, true), new ModuleReleaseChange("finance", true)], null, null)).IsSuccess.Should().BeTrue();
        }

        var clientId = NewApp();
        var app = new PartnerApp
        {
            ClientId = clientId, Name = "Parceiro " + clientId, StartUrl = "https://" + clientId + ".test/iniciar", RedirectUris = ["https://" + clientId + ".test/cb"],
            AllowedScopes = ["finance.view", "finance.create"], EventTypes = ["billing_slip.issued"], Status = PartnerAppStatus.Homologated, CreatedAt = DateTimeOffset.UtcNow,
            WebhookUrl = webhookUrl ?? string.Empty, UpdatedAt = DateTimeOffset.UtcNow,
        };
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            db.PartnerApps.Add(app);
            db.PartnerAppSecrets.Add(new PartnerAppSecret { PartnerAppId = app.Id, Environment = PartnerAppEnvironment.Production, SecretHash = Sha(clientId + "-s"), CreatedAt = DateTimeOffset.UtcNow });
            db.TenantPartnerApps.Add(new TenantPartnerApp { TenantId = tenancy.TenantA.Id, PartnerAppId = app.Id, ReleasedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        await Factory.Services.GetRequiredService<IPartnerAppCatalog>().RefreshAsync();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        return clientId;
    }

    private sealed record User(Guid Id, string Stamp, HttpClient Client);

    /// <summary>Proprietário (<c>owner</c>) ou um grupo só com as ações dadas (<c>modulo.acao,modulo.acao</c>).</summary>
    private async Task<User> UserAsync(string grants, DateTimeOffset? otpAt = null)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "saude" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            Guid groupId;
            if (grants == "owner")
            {
                groupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
            }
            else
            {
                var group = new Group { Name = "INT-15 " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
                db.Groups.Add(group);
                var pairs = grants.Split(',').Select(g => g.Split('.')).ToList();
                db.GroupModules.AddRange(pairs.Select(p => p[0]).Distinct().Select(m => new GroupModule { GroupId = group.Id, ModuleCode = m, Enabled = true }));
                db.GroupPermissions.AddRange(pairs.Select(p => new GroupGrant { GroupId = group.Id, ModuleCode = p[0], Action = p[1] }));
                groupId = group.Id;
            }

            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        return new User(id, stamp, ClientFor(id, stamp, otpAt));
    }

    private HttpClient ClientFor(Guid id, string stamp, DateTimeOffset? otpAt)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenancy.TenantA.Id, HostA, userId: id, stamp: stamp, otpAt: otpAt));
        return client;
    }

    /// <summary>Conexão e token do aplicativo gravados direto; devolve o cliente HTTP do aplicativo e a conexão.</summary>
    private async Task<(HttpClient Client, Guid ConnectionId)> AppAsync(string clientId, User grantor)
    {
        var token = AppClaims.AccessPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var definition = scope.ServiceProvider.GetRequiredService<IAppDefinitions>().Find(clientId)!;
        var app = await scope.ServiceProvider.GetRequiredService<OAuthAuthorizeService>().EnsureAppAsync(definition, CancellationToken.None);
        var connection = AppConnection.Create(app.Id, grantor.Id, ["finance.view", "finance.create"], "Empresa de teste", now);
        db.AppConnections.Add(connection);
        db.AppTokens.Add(new AppToken
        {
            TokenHash = OpaqueToken.Hash(token), Kind = AppTokenKind.Access, ConnectionId = connection.Id, FamilyId = Guid.NewGuid(), CreatedAt = now, ExpiresAt = now + AppToken.AccessLifetime,
        });
        await db.SaveChangesAsync();
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (client, connection.Id);
    }

    private Task<Guid> BankAsync() => DbAsync(async db =>
    {
        var bank = new BankAccount { Name = "Gateway " + Guid.NewGuid().ToString("N")[..6], Kind = BankAccountKind.Cash, IsActive = true, CreatedAt = DateTimeOffset.UtcNow.AddDays(-400) };
        db.BankAccounts.Add(bank);
        await db.SaveChangesAsync();
        return bank.Id;
    });

    /// <summary>Lotes gravados direto (o que se prova é a leitura da saúde, não a entrada da INT-14a).</summary>
    private Task<int> BatchesAsync(string clientId, Guid account, IEnumerable<DateOnly> dates, decimal net = 100m) => DbAsync(async db =>
    {
        foreach (var date in dates)
        {
            db.SettlementBatches.Add(new SettlementBatch
            {
                AppId = Guid.NewGuid(), ClientId = clientId, AppName = "Parceiro " + clientId, ConnectionId = Guid.NewGuid(), ExternalId = "lote-" + Guid.NewGuid().ToString("N")[..10],
                AccountKey = "gateway", BankAccountId = account, Date = date, TotalIn = net, Net = net, LineCount = 0, BodyHash = new string('a', 64), ReceivedAt = DateTimeOffset.UtcNow,
            });
        }

        await db.SaveChangesAsync();
        return 0;
    });

    /// <summary>Uma linha de extrato por dia (houve movimento na conta).</summary>
    private Task<int> StatementAsync(Guid account, IEnumerable<DateOnly> dates) => DbAsync(async db =>
    {
        var batch = new BankStatementBatch { BankAccountId = account, Source = StatementSource.Api, Trigger = StatementTrigger.Manual, BankVerified = true, ImportedAt = DateTimeOffset.UtcNow };
        db.BankStatementBatches.Add(batch);
        var i = 0;
        foreach (var date in dates)
        {
            db.BankStatementLines.Add(new BankStatementLine
            {
                BankAccountId = account, BatchId = batch.Id, Date = date, Amount = 10m, Description = "PIX RECEBIDO", Kind = StatementLineKind.Pix, ExternalId = "x-" + Guid.NewGuid().ToString("N"),
                Source = StatementSource.Api, BankVerified = true, Sequence = i++, ImportedAt = DateTimeOffset.UtcNow,
            });
        }

        await db.SaveChangesAsync();
        return 0;
    });

    private async Task<IReadOnlyList<DateOnly>> WorkingAsync(DateOnly from, DateOnly to)
    {
        await using var scope = await ScopeAsync();
        return await scope.ServiceProvider.GetRequiredService<IBusinessCalendar>().WorkingDatesAsync(from, to);
    }

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Sem_nada_recebido_a_saude_vem_vazia()
    {
        var clientId = await PartnerAsync();
        var owner = await UserAsync("owner");

        var view = await OkAsync(await owner.Client.GetAsync(Health(clientId)));

        view.GetProperty("hasActivity").GetBoolean().Should().BeFalse("CA 6: \"Ainda não recebemos nada deste aplicativo.\"");
        view.GetProperty("missingBatchBusinessDays").GetInt32().Should().Be(2, "o prazo padrão é 2 dias úteis");
        view.GetProperty("items").GetArrayLength().Should().Be(0);
        (await owner.Client.GetAsync(Health("saude-naoexiste"))).StatusCode.Should().Be(HttpStatusCode.NotFound, "clientId fora da guarda responde 404 igual");
    }

    [Fact]
    public async Task Recusa_do_parceiro_fica_gravada_sem_corpo_e_aparece_nas_ultimas_recusas()
    {
        var clientId = await PartnerAsync();
        var owner = await UserAsync("owner");
        var (app, _) = await AppAsync(clientId, owner);
        const string memo = "cliente 123.456.789-09";

        // Sem Idempotency-Key (400, recusa do filtro) e com corpo inválido (422): as duas passam pelo filtro do grupo.
        (await app.PostAsJsonAsync("/api/v1/integration/settlement-batches", new { externalId = "x" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integration/settlement-batches")
               { Content = JsonContent.Create(new { externalId = "lote-ruim", accountKey = "gateway", date = Iso(Today), lines = new[] { new { type = "recebimento", amount = 10m, memo } } }) })
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            ((int)(await app.SendAsync(request)).StatusCode).Should().BeInRange(400, 499);
        }

        var rows = await DbAsync(db => db.PartnerApiRefusals.AsNoTracking().Where(r => r.ClientId == clientId).OrderBy(r => r.OccurredAt).ToListAsync());
        rows.Should().HaveCount(2);
        rows.Should().OnlyContain(r => r.Route == "/api/v1/integration/settlement-batches" && r.Method == "POST", "guarda o modelo da rota, nunca o caminho com valores");
        rows[0].Code.Should().Be("idempotency_key_required");
        rows[0].Status.Should().Be(400);
        rows.Should().OnlyContain(r => !r.Message.Contains("123.456.789", StringComparison.Ordinal) && !r.Message.Contains("lote-ruim", StringComparison.Ordinal),
            "sem corpo e sem dado pessoal (CA 4)");

        var view = await OkAsync(await owner.Client.GetAsync(Health(clientId)));
        view.GetProperty("hasActivity").GetBoolean().Should().BeTrue();
        var refusals = view.GetProperty("refusals").EnumerateArray().ToList();
        refusals.Should().HaveCount(2);
        refusals[0].GetProperty("route").GetString().Should().Be("/api/v1/integration/settlement-batches");
        refusals.Select(r => r.GetProperty("code").GetString()).Should().Contain("idempotency_key_required");
    }

    [Fact]
    public async Task Dia_util_com_extrato_e_sem_lote_vira_pendencia_depois_do_prazo_e_entra_na_pauta_do_financeiro()
    {
        var clientId = await PartnerAsync();
        var account = await BankAsync();
        var working = await WorkingAsync(Today.AddDays(-30), Today);
        working.Count.Should().BeGreaterThan(10, "calendário padrão com dias úteis");
        var missing = working[^5]; // 4 dias úteis depois dele até hoje: passou do prazo de 2
        var recent = working[^2]; // 1 dia útil depois: ainda no prazo
        await BatchesAsync(clientId, account, [working[^9], working[^8], working[^1]]);
        await StatementAsync(account, [working[^8], missing, recent]);

        var owner = await UserAsync("owner");
        var view = await OkAsync(await owner.Client.GetAsync(Health(clientId)));
        var row = view.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("bankAccountId").GetGuid() == account);
        row.GetProperty("missingDates").EnumerateArray().Select(d => d.GetString()).Should().Equal([Iso(missing)], "CA 2: só o dia com extrato, sem lote e depois do prazo");
        row.GetProperty("lastNet").GetDecimal().Should().Be(100m);
        var item = view.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("code").GetString() == "batch_missing");
        item.GetProperty("text").GetString().Should().StartWith("Falta o lote de " + missing.ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture));
        item.GetProperty("link").GetString().Should().Be("/app/financeiro/liquidacoes", "CA 3: direto à tela dona");

        // Só partner_apps.view: vê o item, mas sem valor e sem link para o Financeiro.
        var viewer = await UserAsync("partner_apps.view");
        var masked = await OkAsync(await viewer.Client.GetAsync(Health(clientId)));
        masked.GetProperty("canSeeValues").GetBoolean().Should().BeFalse();
        masked.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("bankAccountId").GetGuid() == account).GetProperty("lastNet").ValueKind.Should().Be(JsonValueKind.Null);
        masked.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("code").GetString() == "batch_missing").GetProperty("link").ValueKind.Should().Be(JsonValueKind.Null);

        // CA 2: a pauta de quem tem finance.view.
        var finance = await UserAsync("finance.view");
        var agenda = await OkAsync(await finance.Client.GetAsync("/api/v1/me/agenda?categories=finance.partner_batch_missing"));
        var entry = agenda.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("category").GetString() == "finance.partner_batch_missing");
        entry.GetProperty("entries").EnumerateArray().Should().Contain(e => e.GetProperty("title").GetString()!.StartsWith("Falta o lote de", StringComparison.Ordinal)
            && e.GetProperty("detail").GetString()!.Contains("Parceiro " + clientId, StringComparison.Ordinal));
        var noFinance = await OkAsync(await viewer.Client.GetAsync("/api/v1/me/agenda"));
        noFinance.GetProperty("items").EnumerateArray().Should().NotContain(i => i.GetProperty("category").GetString() == "finance.partner_batch_missing");

        // Prazo maior (5 dias úteis): o mesmo dia ainda está no prazo. Fora de 1 a 10: 422.
        (await owner.Client.PutAsJsonAsync(Health(clientId) + "/settings", new { missingBatchBusinessDays = 11 })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await viewer.Client.PutAsJsonAsync(Health(clientId) + "/settings", new { missingBatchBusinessDays = 5 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var saved = await OkAsync(await owner.Client.PutAsJsonAsync(Health(clientId) + "/settings", new { missingBatchBusinessDays = 5 }));
        saved.GetProperty("missingBatchBusinessDays").GetInt32().Should().Be(5);
        saved.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("bankAccountId").GetGuid() == account).GetProperty("missingDates").GetArrayLength().Should().Be(0);
        var audited = await DbAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.Entity.Contains("PartnerAccountSettings")).Select(a => a.Changes).ToListAsync());
        audited.Should().Contain(c => c.Contains("issingBatchBusinessDays", StringComparison.Ordinal), "o prazo vai pela entidade auditada");
    }

    [Fact]
    public async Task Trocar_segredo_do_parceiro_exige_Proprietario_e_2FA_nunca_devolve_segredo_e_e_auditado()
    {
        var clientId = await PartnerAsync("https://parceiro.test/avisos");
        var owner = await UserAsync("owner");
        var (_, connectionId) = await AppAsync(clientId, owner);
        var subscriptionId = await DbAsync(async db =>
        {
            var s = OutboundSubscription.Create(connectionId, clientId, "https://parceiro.test/avisos", ["billing_slip.issued"], "cifra-anterior", DateTimeOffset.UtcNow);
            db.OutboundSubscriptions.Add(s);
            await db.SaveChangesAsync();
            return s.Id;
        });
        var rotate = "/api/v1/connected-apps/partners/" + clientId + "/webhooks/subscriptions/" + subscriptionId + "/secret/rotate";

        var noProof = await owner.Client.PostAsJsonAsync(rotate, new { immediate = false });
        noProof.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await noProof.Content.ReadAsStringAsync()).Should().Contain(RecentTwoFactorEndpoints.Code);

        var editor = await UserAsync("partner_apps.view,partner_apps.edit", DateTimeOffset.UtcNow);
        (await editor.Client.PostAsJsonAsync(rotate, new { immediate = false })).StatusCode.Should().Be(HttpStatusCode.Forbidden, "trocar exige o Proprietário (settings.edit)");
        var test = await editor.Client.PostAsync("/api/v1/connected-apps/partners/" + clientId + "/webhooks/subscriptions/" + subscriptionId + "/test", null);
        test.StatusCode.Should().Be(HttpStatusCode.OK, "enviar teste exige só partner_apps.edit");

        var proven = ClientFor(owner.Id, owner.Stamp, DateTimeOffset.UtcNow);
        var response = await proven.PostAsJsonAsync(rotate, new { immediate = true });
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        JsonDocument.Parse(body).RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["rotatedAt", "previousValidUntil"], "nunca o segredo, nem o novo nem o anterior");

        var stored = await DbAsync(db => db.OutboundSubscriptions.AsNoTracking().SingleAsync(s => s.Id == subscriptionId));
        stored.SecretCipher.Should().NotBe("cifra-anterior");
        stored.PreviousSecretCipher.Should().BeNull("invalidar agora apaga o anterior");
        stored.PendingSecretDelivery.Should().BeTrue("o aplicativo recebe o novo pelo /oauth/token");
        var audit = await DbAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.EntityId == subscriptionId.ToString() && a.Action == "Updated").ToListAsync());
        audit.Should().NotBeEmpty("a troca fica na auditoria");
        audit.Should().OnlyContain(a => !a.Changes.Contains("cifra-anterior", StringComparison.Ordinal) && !a.Changes.Contains(stored.SecretCipher, StringComparison.Ordinal));
        audit.Should().Contain(a => a.UserId == owner.Id);
    }

    /// <summary>B3: acima do teto de 1.000 recusas em 24 h a resposta ao parceiro é a mesma e nada mais é gravado.</summary>
    [Fact]
    public async Task Acima_do_teto_de_1000_recusas_a_resposta_continua_igual_e_a_gravacao_para()
    {
        var clientId = await PartnerAsync();
        var owner = await UserAsync("owner");
        var (app, _) = await AppAsync(clientId, owner);
        var appId = Guid.NewGuid();
        await DbAsync(async db =>
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                 INSERT INTO shared.partner_api_refusals (id, client_id, app_id, occurred_at, method, route, status, code, message)
                 SELECT gen_random_uuid(), {clientId}, {appId}, now() - (g * interval '1 second'), 'POST', '/api/v1/integration/settlement-batches', 422, 'validation', 'Campo inválido.'
                 FROM generate_series(1, {PartnerApiRefusalStore.DailyCapPerApp}) AS g
                 """);
            return 0;
        });

        var response = await app.PostAsJsonAsync("/api/v1/integration/settlement-batches", new { externalId = "x" });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "a recusa ao parceiro não muda por causa do teto");
        (await response.Content.ReadAsStringAsync()).Should().Contain("idempotency_key_required");
        (await app.PostAsJsonAsync("/api/v1/integration/settlement-batches", new { externalId = "y" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var count = await DbAsync(db => db.PartnerApiRefusals.AsNoTracking().CountAsync(r => r.ClientId == clientId));
        count.Should().Be(PartnerApiRefusalStore.DailyCapPerApp, "o teto de 1.000 em 24 h por aplicativo segura a gravação");
    }

    /// <summary>B3: o expurgo diário tira só o que passou de 30 dias.</summary>
    [Fact]
    public async Task Expurgo_tira_so_as_recusas_com_mais_de_30_dias()
    {
        var clientId = await PartnerAsync();
        await DbAsync(async db =>
        {
            foreach (var days in new[] { 40, 31, 29, 1 })
            {
                db.PartnerApiRefusals.Add(new PartnerApiRefusal
                {
                    Id = Guid.CreateVersion7(), ClientId = clientId, AppId = Guid.NewGuid(), OccurredAt = DateTimeOffset.UtcNow.AddDays(-days), Method = "POST",
                    Route = "/api/v1/integration/receivables", Status = 422, Code = "validation", Message = "d" + days,
                });
            }

            await db.SaveChangesAsync();
            return 0;
        });

        var removed = await DbAsync(db => new PartnerApiRefusalStore(db, TimeProvider.System).PurgeAsync());
        removed.Should().BeGreaterThanOrEqualTo(2);
        var left = await DbAsync(db => db.PartnerApiRefusals.AsNoTracking().Where(r => r.ClientId == clientId).Select(r => r.Message).ToListAsync());
        left.Should().BeEquivalentTo(["d29", "d1"]);
    }

    /// <summary>B1: "Enviar teste" tem teto de 5 por minuto por inscrição; acima, 429 em PT-BR.</summary>
    [Fact]
    public async Task Enviar_teste_acima_de_5_por_minuto_na_mesma_inscricao_responde_429()
    {
        var clientId = await PartnerAsync("https://parceiro.test/avisos");
        var owner = await UserAsync("owner");
        var (_, connectionId) = await AppAsync(clientId, owner);
        var subscriptionId = await DbAsync(async db =>
        {
            var sub = OutboundSubscription.Create(connectionId, clientId, "https://parceiro.test/avisos", ["billing_slip.issued"], "cifra", DateTimeOffset.UtcNow);
            db.OutboundSubscriptions.Add(sub);
            await db.SaveChangesAsync();
            return sub.Id;
        });
        var test = "/api/v1/connected-apps/partners/" + clientId + "/webhooks/subscriptions/" + subscriptionId + "/test";
        for (var i = 0; i < 5; i++)
        {
            (await owner.Client.PostAsync(test, null)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var limited = await owner.Client.PostAsync(test, null);
        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await limited.Content.ReadAsStringAsync()).Should().Contain("testes demais");
    }

    /// <summary>CA 6: 12 meses de lotes em 3 contas, extrato de todo dia útil, 12 fechamentos e 1.000 recusas: a saúde responde em menos de 2 s.</summary>
    [Fact]
    [Trait(LoadTest.Trait, LoadTest.Value)]
    public async Task Saude_com_12_meses_de_dados_responde_em_menos_de_2_segundos()
    {
        var clientId = await PartnerAsync();
        var owner = await UserAsync("owner");
        var working = await WorkingAsync(Today.AddDays(-365), Today);
        for (var k = 0; k < 3; k++)
        {
            var account = await BankAsync();
            await BatchesAsync(clientId, account, working.Where((_, i) => i % 7 != 3));
            await StatementAsync(account, working);
        }

        // M1: linhas de verdade nos lotes recentes (cerca de 200 por lote; um terço com 2 revisões, a vigente é a 2).
        await DbAsync(async db =>
        {
            var recent = await db.SettlementBatches.Where(b => b.ClientId == clientId && b.Date >= Today.AddDays(-60)).ToListAsync();
            var n = 0;
            foreach (var batch in recent)
            {
                var revisions = n++ % 3 == 0 ? 2 : 1;
                batch.Revision = revisions;
                for (var r = 1; r <= revisions; r++)
                {
                    for (var i = 0; i < 200; i++)
                    {
                        db.SettlementBatchLines.Add(new SettlementBatchLine
                        {
                            BatchId = batch.Id, Revision = r, Sequence = i, Type = "recebimento", Amount = 1m, Effect = 1m, Count = 1, Fingerprint = Guid.NewGuid().ToString("N"),
                            CreatedAt = DateTimeOffset.UtcNow, SupersededAt = r < revisions ? DateTimeOffset.UtcNow : null,
                        });
                    }
                }
            }

            await db.SaveChangesAsync();
            return 0;
        });

        await DbAsync(async db =>
        {
            for (var m = 12; m >= 1; m--)
            {
                var month = new DateOnly(Today.Year, Today.Month, 1).AddMonths(-m);
                db.PartnerPeriodClosings.Add(new PartnerPeriodClosing
                {
                    AppId = Guid.NewGuid(), ClientId = clientId, AppName = "Parceiro", ConnectionId = Guid.NewGuid(), ExternalId = "f-" + m, Competence = month,
                    Status = m == 1 ? PartnerClosingStatus.AwaitingAcceptance : PartnerClosingStatus.Accepted, BodyHash = new string('b', 64), ReceivedAt = DateTimeOffset.UtcNow.AddDays(-30 * m),
                    UpdatedAt = DateTimeOffset.UtcNow,
                });
            }

            for (var i = 0; i < 1000; i++)
            {
                db.PartnerApiRefusals.Add(new PartnerApiRefusal
                {
                    Id = Guid.CreateVersion7(), ClientId = clientId, AppId = Guid.NewGuid(), OccurredAt = DateTimeOffset.UtcNow.AddMinutes(-i), Method = "POST",
                    Route = i % 2 == 0 ? "/api/v1/integration/receivables" : "/api/v1/integration/settlement-batches", Status = 422, Code = "validation", Message = "Campo inválido.",
                });
            }

            await db.SaveChangesAsync();
            return 0;
        });

        (await owner.Client.GetAsync(Health(clientId))).EnsureSuccessStatusCode(); // aquece
        var watch = Stopwatch.StartNew();
        var view = await OkAsync(await owner.Client.GetAsync(Health(clientId)));
        watch.Stop();

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        view.GetProperty("accounts").GetArrayLength().Should().Be(3);
        view.GetProperty("receivablesRefusedLast7Days").GetInt32().Should().Be(500);
        view.GetProperty("refusals").GetArrayLength().Should().Be(20);
    }
}
