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
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.ConnectedApps;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// INT-09a: fechamento de competência pela API dos aplicativos parceiros (<c>POST/GET /api/v1/integration/period-closings</c>, contrato <c>partner-finance-v1</c>), com
/// parceiro do catálogo, token gravado pelo hash, contratos externos (INT-07b) e o mapa de contas do aplicativo (INT-13). Cada teste prova um grupo de critérios.
/// </summary>
public partial class PartnerClosingTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string HostA = "a.localhost";
    private const string Closings = "/api/v1/integration/period-closings";
    private const string Contracts = "/api/v1/integration/contracts/";
    private const string Parties = "/api/v1/integration/parties/";
    private static readonly string[] AllScopes =
        ["parties.view", "parties.create", "parties.edit", "projects.view", "projects.register_external", "finance.view", "finance.create"];

    private static int _code = 500;

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private WebApplicationFactory<Program> Factory => tenancy.Shared("parceiros-fechamentos", b =>
    {
        b.UseSetting("Integrations:AppRateLimit:TokenPerMinute", "100000");
        b.UseSetting("Integrations:PartnerApps:StaleGrace", "00:00:00");
    });

    private async Task<AsyncServiceScope> ScopeAsync()
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task<T> QueryAsync<T>(Func<TenantDbContext, Task<T>> query)
    {
        await using var scope = await ScopeAsync();
        return await query(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    private async Task SetModulesAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(tenancy.TenantA.Id,
            [
                new ModuleReleaseChange(ModuleCatalog.PartnerAppsCode, true), new ModuleReleaseChange("parties", true), new ModuleReleaseChange("projects", true),
                new ModuleReleaseChange("finance", true),
            ], null, null)).IsSuccess.Should().BeTrue();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    private static string NewId(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..8];

    private async Task AddPartnerAsync(string clientId)
    {
        var app = new PartnerApp
        {
            ClientId = clientId, Name = "Parceiro " + clientId, StartUrl = "https://" + clientId + ".test/iniciar", RedirectUris = ["https://" + clientId + ".test/cb"],
            AllowedScopes = [.. AllScopes], EventTypes = [], Status = PartnerAppStatus.Homologated, CreatedAt = DateTimeOffset.UtcNow, WebhookUrl = string.Empty, UpdatedAt = DateTimeOffset.UtcNow,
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
    }

    private async Task<Guid> OwnerIdAsync()
    {
        var (id, _) = await tenancy.SeedUserAsync(tenancy.TenantA, "fch" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var groupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
        db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        return id;
    }

    /// <summary>Aplicativo conectado com os escopos pedidos e, com <paramref name="mapped"/>, o mapa de contas do Fechamento completo (INT-13).</summary>
    private async Task<HttpClient> AppAsync(string clientId, bool mapped = true, params string[] scopes)
    {
        await SetModulesAsync();
        await AddPartnerAsync(clientId);
        var grantor = await OwnerIdAsync();
        var token = AppClaims.AccessPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            var definition = scope.ServiceProvider.GetRequiredService<IAppDefinitions>().Find(clientId)!;
            var app = await scope.ServiceProvider.GetRequiredService<OAuthAuthorizeService>().EnsureAppAsync(definition, CancellationToken.None);
            var connection = AppConnection.Create(app.Id, grantor, scopes.Length == 0 ? AllScopes : scopes, "Empresa de teste", now);
            db.AppConnections.Add(connection);
            db.AppTokens.Add(new AppToken
            {
                TokenHash = OpaqueToken.Hash(token), Kind = AppTokenKind.Access, ConnectionId = connection.Id, FamilyId = Guid.NewGuid(), CreatedAt = now, ExpiresAt = now + AppToken.AccessLifetime,
            });
            await db.SaveChangesAsync();
        }

        if (mapped)
        {
            await MapAsync(clientId);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task MapAsync(string clientId)
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var account = new Account { Code = "9.7." + Interlocked.Increment(ref _code), Name = "Receita do aplicativo", Type = AccountType.Revenue, DreGroup = DreGroup.GrossRevenue };
        var center = new CostCenter { Code = "9.6." + Interlocked.Increment(ref _code), Name = "Operação do aplicativo" };
        db.Accounts.Add(account);
        db.CostCenters.Add(center);
        foreach (var type in PartnerClosingRules.Types)
        {
            db.PartnerAccountRules.Add(new PartnerAccountRule { ClientId = clientId, Path = PartnerMapPath.Closing, LineType = type, AccountId = account.Id, UpdatedAt = DateTimeOffset.UtcNow });
        }

        db.PartnerAccountSettings.Add(new PartnerAccountSettings { ClientId = clientId, DefaultCostCenterId = center.Id, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, object body, bool withKey = true)
    {
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        if (withKey)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, object body, bool withKey = true) => SendAsync(client, HttpMethod.Post, Closings, body, withKey);

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string NewCnpj()
    {
        var digits = Guid.NewGuid().ToString("N").Where(char.IsAsciiDigit).Concat("12345678").Take(8).Select(c => c - '0').Concat([0, 0, 0, 1]).ToList();
        int Dv(int[] weights) { var r = digits.Select((x, i) => x * weights[i]).Sum() % 11; return r < 2 ? 0 : 11 - r; }
        digits.Add(Dv([5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]));
        digits.Add(Dv([6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]));
        return string.Concat(digits);
    }

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>Competência <paramref name="monthsAgo"/> meses antes da atual (já encerrada).</summary>
    private static string Month(int monthsAgo) => new DateOnly(Today.Year, Today.Month, 1).AddMonths(-monthsAgo).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Cliente e contrato externo do aplicativo (INT-07a e INT-07b); devolve o <c>externalId</c> do contrato.</summary>
    private static async Task<string> ContractAsync(HttpClient app)
    {
        var party = NewId("cli");
        (await SendAsync(app, HttpMethod.Put, Parties + party, new { document = NewCnpj(), legalName = "Pagadora " + party + " Ltda" })).StatusCode.Should().Be(HttpStatusCode.Created);
        var id = NewId("ctr");
        var start = Today.AddMonths(-14).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        (await SendAsync(app, HttpMethod.Put, Contracts + id, new { partyExternalId = party, title = "Contrato " + id, startsOn = start })).StatusCode.Should().Be(HttpStatusCode.Created);
        return id;
    }

    private static object Closing(string externalId, string competence, string contract, decimal revenue = 1000m, decimal fee = 50m, object? advances = null, object? cashCheck = null,
        int? contracts = null, string? memo = null) => new
    {
        externalId,
        competence,
        lines = new object[]
        {
            new { contractExternalId = contract, type = "receita", amount = revenue, category = "saas" },
            new { contractExternalId = contract, type = "taxa", amount = fee, memo },
        },
        totals = new
        {
            byType = new Dictionary<string, decimal> { ["receita"] = revenue, ["taxa"] = fee },
            contracts = contracts ?? 1,
            lines = 2,
            result = revenue - fee,
            customerAdvances = advances,
        },
        cashCheck,
    };

    [Fact]
    public async Task Fechamento_valido_fica_aguardando_aceite_sem_DRE_le_pelo_externalId_e_reenvio_igual_nao_grava_de_novo()
    {
        var app = await AppAsync(NewId("fch"));
        var contract = await ContractAsync(app);
        var id = NewId("fechamento");
        var transactionsBefore = await QueryAsync(db => db.FinancialTransactions.CountAsync());

        var created = await BodyAsync(await PostAsync(app, Closing(id, Month(2), contract, cashCheck: new { received = 900m, passedThrough = 0m, fees = 50m })), HttpStatusCode.Created);
        created.GetProperty("outcome").GetString().Should().Be("created");
        created.GetProperty("status").GetString().Should().Be("awaiting_acceptance", "CA 1");
        created.GetProperty("totals").GetProperty("result").GetDecimal().Should().Be(950m);
        created.GetProperty("contracts")[0].GetProperty("number").GetString().Should().StartWith("CTR");
        created.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString()).Should().Contain("cash_check_unavailable", "CA 6 sem lotes no mês");
        created.TryGetProperty("id", out _).Should().BeFalse("o aplicativo nunca recebe o id do ERP");

        (await QueryAsync(db => db.FinancialTransactions.CountAsync())).Should().Be(transactionsBefore, "nada entra no DRE antes do aceite (CA 1)");
        var stored = await QueryAsync(db => db.PartnerPeriodClosingLines.Where(l => l.ContractExternalId == contract).ToListAsync());
        stored.Should().HaveCount(2).And.OnlyContain(l => l.AccountId != Guid.Empty && l.CostCenterId != null, "conta e centro do mapa na chegada");

        var read = await BodyAsync(await app.GetAsync(Closings + "/" + id), HttpStatusCode.OK);
        read.GetProperty("competence").GetString().Should().Be(Month(2));
        read.TryGetProperty("outcome", out _).Should().BeFalse();

        var again = await BodyAsync(await PostAsync(app, Closing(id, Month(2), contract, cashCheck: new { received = 900m, passedThrough = 0m, fees = 50m })), HttpStatusCode.OK);
        again.GetProperty("outcome").GetString().Should().Be("unchanged");
        (await BodyAsync(await PostAsync(app, Closing(id, Month(2), contract, revenue: 1200m)), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be("external_id_conflict", "uma tentativa por externalId");
        (await BodyAsync(await PostAsync(app, Closing(NewId("fechamento"), Month(2), contract)), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be("closing_pending");
        (await BodyAsync(await PostAsync(app, Closing(NewId("fechamento"), Month(1), contract)), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString()
            .Should().Be("previous_period_open", "CA 3: a anterior ainda não foi aceita");
        (await BodyAsync(await PostAsync(app, Closing(NewId("fechamento"), Month(0), contract)), HttpStatusCode.UnprocessableEntity)).GetProperty("errors").TryGetProperty("competence", out _)
            .Should().BeTrue("CA 3: competência em andamento");
        (await PostAsync(app, Closing(NewId("fechamento"), Month(3), contract), withKey: false)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Contrato_desconhecido_soma_errada_e_chave_sem_mapa_recusam_com_a_lista_por_contrato_e_registram_a_tentativa()
    {
        var clientId = NewId("rec");
        var app = await AppAsync(clientId, mapped: false);
        var contract = await ContractAsync(app);
        var id = NewId("fechamento");
        var body = new
        {
            externalId = id,
            competence = Month(2),
            lines = new object[]
            {
                new { contractExternalId = contract, type = "receita", amount = 100m },
                new { contractExternalId = "ctr-nao-enviado", type = "receita", amount = 50m },
            },
            totals = new { byType = new Dictionary<string, decimal> { ["receita"] = 140m }, contracts = 2, lines = 2, result = 140m },
        };

        var refused = await BodyAsync(await PostAsync(app, body), HttpStatusCode.UnprocessableEntity);
        refused.GetProperty("code").GetString().Should().Be("closing_rejected", "CA 2");
        var codes = refused.GetProperty("reasons").EnumerateArray().Select(r => r.GetProperty("code").GetString()).ToList();
        codes.Should().Contain(["totals_mismatch", "account_mapping_missing"]);
        var perContract = refused.GetProperty("contracts").EnumerateArray().ToList();
        perContract.Should().ContainSingle(c => c.GetProperty("contractExternalId").GetString() == "ctr-nao-enviado");
        perContract.Single().GetProperty("reasons")[0].GetProperty("code").GetString().Should().Be("contract_not_found");

        (await QueryAsync(db => db.PartnerPeriodClosings.CountAsync(c => c.ExternalId == id))).Should().Be(0, "nada grava como fechamento válido");
        (await QueryAsync(db => db.PartnerClosingRefusals.CountAsync(r => r.ExternalId == id && r.ClientId == clientId))).Should().Be(1, "a recusa fica para a tela e a saúde");
        (await QueryAsync(db => db.PartnerAccountPending.CountAsync(p => p.ClientId == clientId && p.Path == "closing" && p.LineType == "receita")))
            .Should().Be(1, "a chave sem mapa aparece como pendente no mapa (INT-13 CA 3)");
        (await app.GetAsync(Closings + "/" + id)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Fechamento_de_outro_aplicativo_responde_404_e_o_contrato_dele_e_desconhecido_e_sem_escopo_responde_403()
    {
        var one = await AppAsync(NewId("um"));
        var two = await AppAsync(NewId("dois"));
        var contract = await ContractAsync(one);
        var id = NewId("fechamento");
        (await PostAsync(one, Closing(id, Month(2), contract))).StatusCode.Should().Be(HttpStatusCode.Created);

        (await two.GetAsync(Closings + "/" + id)).StatusCode.Should().Be(HttpStatusCode.NotFound, "404 igual ao inexistente");
        var foreign = await BodyAsync(await PostAsync(two, Closing(NewId("fechamento"), Month(2), contract)), HttpStatusCode.UnprocessableEntity);
        foreign.GetProperty("contracts")[0].GetProperty("reasons")[0].GetProperty("code").GetString().Should().Be("contract_not_found", "o contrato do outro aplicativo é desconhecido");

        var reader = await AppAsync(NewId("leitor"), true, "finance.view");
        var denied = await PostAsync(reader, Closing(NewId("fechamento"), Month(2), contract));
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden, "sem finance.create");
        (await denied.Content.ReadAsStringAsync()).Should().Contain("insufficient_scope");
    }

    [Fact]
    public async Task Competencia_aceita_responde_period_closed_e_a_seguinte_entra_e_ajuste_exige_competencia_anterior()
    {
        var app = await AppAsync(NewId("ordem"));
        var contract = await ContractAsync(app);
        var first = NewId("fechamento");
        (await PostAsync(app, Closing(first, Month(3), contract))).StatusCode.Should().Be(HttpStatusCode.Created);
        await QueryAsync(async db =>
        {
            var closing = await db.PartnerPeriodClosings.SingleAsync(c => c.ExternalId == first);
            closing.Status = PartnerClosingStatus.Accepted; // o aceite é da INT-09b
            return await db.SaveChangesAsync();
        });

        (await BodyAsync(await PostAsync(app, Closing(NewId("fechamento"), Month(3), contract)), HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("period_closed", "CA 4");

        var withAdjustment = new
        {
            externalId = NewId("fechamento"),
            competence = Month(2),
            lines = new object[]
            {
                new { contractExternalId = contract, type = "receita", amount = 100m },
                new { contractExternalId = contract, type = "ajuste", amount = -20m, adjustsCompetence = Month(3) },
            },
            totals = new { byType = new Dictionary<string, decimal> { ["receita"] = 100m, ["ajuste"] = -20m }, contracts = 1, lines = 2, result = 80m },
        };
        (await BodyAsync(await PostAsync(app, withAdjustment), HttpStatusCode.Created)).GetProperty("totals").GetProperty("result").GetDecimal().Should().Be(80m, "CA 5");
    }

    [Fact]
    public async Task Adiantamento_que_nao_fecha_recusa_o_contrato_e_memo_com_dado_pessoal_e_recusado()
    {
        var app = await AppAsync(NewId("adt"));
        var contract = await ContractAsync(app);
        var advances = new
        {
            opening = 100m, topups = 50m, consumed = 30m, closing = 120m,
            byContract = new[] { new { contractExternalId = contract, opening = 100m, topups = 50m, consumed = 30m, closing = 119m } },
        };
        var refused = await BodyAsync(await PostAsync(app, Closing(NewId("fechamento"), Month(2), contract, advances: advances)), HttpStatusCode.UnprocessableEntity);
        refused.GetProperty("contracts")[0].GetProperty("reasons")[0].GetProperty("code").GetString().Should().Be("advances_mismatch", "CA 5b");

        // INT-09b (decisão do PO): saldo inicial que o ERP não conhece recusa o primeiro fechamento; aqui a carteira começa zerada.
        var good = new { opening = 0m, topups = 150m, consumed = 30m, closing = 120m, byContract = new[] { new { contractExternalId = contract, opening = 0m, topups = 150m, consumed = 30m, closing = 120m } } };
        var created = await BodyAsync(await PostAsync(app, Closing(NewId("fechamento"), Month(2), contract, advances: good)), HttpStatusCode.Created);
        created.GetProperty("customerAdvances").GetProperty("ledgerChecked").GetBoolean().Should().BeFalse("sem lotes de liquidação para comparar");

        var personal = await BodyAsync(await PostAsync(app, Closing(NewId("fechamento"), Month(4), contract, memo: "Pago por fulano@email.com")), HttpStatusCode.UnprocessableEntity);
        personal.GetProperty("code").GetString().Should().Be("personal_data_not_allowed");
    }

    [Fact]
    public async Task Contrato_com_fechamento_aguardando_aceite_nao_encerra()
    {
        var app = await AppAsync(NewId("fim"));
        var party = NewId("cli");
        (await SendAsync(app, HttpMethod.Put, Parties + party, new { document = NewCnpj(), legalName = "Pagadora " + party + " Ltda" })).StatusCode.Should().Be(HttpStatusCode.Created);
        var contract = NewId("ctr");
        var start = Today.AddMonths(-14).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        (await SendAsync(app, HttpMethod.Put, Contracts + contract, new { partyExternalId = party, title = "Contrato " + contract, startsOn = start })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await PostAsync(app, Closing(NewId("fechamento"), Month(2), contract))).StatusCode.Should().Be(HttpStatusCode.Created);

        var blocked = await BodyAsync(await SendAsync(app, HttpMethod.Put, Contracts + contract,
            new { partyExternalId = party, title = "Contrato " + contract, startsOn = start, status = "ended" }), HttpStatusCode.Conflict);
        blocked.GetProperty("code").GetString().Should().Be("contract_has_pending_closing", "INT-07b CA 4: fechamento pendente");
    }

    [Fact]
    public async Task Tela_lista_os_fechamentos_e_as_recusas_e_o_detalhe_traz_as_conferencias_e_as_linhas_por_contrato()
    {
        var clientId = NewId("tela");
        var app = await AppAsync(clientId);
        var contract = await ContractAsync(app);
        var id = NewId("fechamento");
        (await PostAsync(app, Closing(NewId("fechamento"), Month(2), "ctr-desconhecido"))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await PostAsync(app, Closing(id, Month(2), contract))).StatusCode.Should().Be(HttpStatusCode.Created);

        await using var scope = await ScopeAsync();
        var service = scope.ServiceProvider.GetRequiredService<PartnerClosingService>();
        var page = await service.ListAsync(clientId);
        page.Closings.Should().ContainSingle().Which.Status.Should().Be(PartnerClosingStatus.AwaitingAcceptance, "CA 7");
        page.Refusals.Should().ContainSingle().Which.Reasons.Should().Contain(r => r.ContractExternalId == "ctr-desconhecido");
        page.Apps.Should().ContainSingle(a => a.ClientId == clientId);

        var detail = (await service.DetailAsync(page.Closings[0].Id)).Value;
        detail.Checks.Select(c => c.Code).Should().Equal("totals", "contracts", "account_map", "advances", "cash", "receivables");
        detail.Contracts.Single().Lines.Should().HaveCount(2).And.OnlyContain(l => l.AccountName == "Receita do aplicativo");
    }

    private async Task<Guid> AppIdAsync(string clientId)
    {
        await using var scope = await ScopeAsync();
        return await scope.ServiceProvider.GetRequiredService<IIdentityDb>().ConnectedApps.Where(a => a.ClientId == clientId).Select(a => a.Id).SingleAsync();
    }

    private async Task AddBatchAsync(Guid appId, string clientId, DateOnly date, params (string Type, decimal Amount, string? Contract, bool Superseded)[] lines)
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var batch = new SettlementBatch
        {
            AppId = appId, ClientId = clientId, AppName = "Parceiro", ExternalId = NewId("lote"), AccountKey = "conta", BankAccountId = Guid.NewGuid(), Date = date,
            ReceivedAt = DateTimeOffset.UtcNow, LineCount = lines.Length,
        };
        db.SettlementBatches.Add(batch);
        var sequence = 0;
        foreach (var (type, amount, contract, superseded) in lines)
        {
            db.SettlementBatchLines.Add(new SettlementBatchLine
            {
                BatchId = batch.Id, Revision = 1, Sequence = ++sequence, Type = type, Amount = amount, Effect = SettlementBatchRules.Effect(type, amount), Count = 1,
                ContractExternalId = contract, Fingerprint = Sha(type + sequence), CreatedAt = DateTimeOffset.UtcNow, SupersededAt = superseded ? DateTimeOffset.UtcNow : null,
            });
        }

        await db.SaveChangesAsync();
    }

    private static DateOnly MonthStart(int monthsAgo) => new DateOnly(Today.Year, Today.Month, 1).AddMonths(-monthsAgo);

    [Fact]
    public async Task Conferencias_de_caixa_e_adiantamentos_usam_os_lotes_de_liquidacao_reais()
    {
        // Revisão M3: o IPartnerSettlementTotals registrado é o dos lotes (INT-14a), não um stub.
        await using (var scope = await ScopeAsync())
        {
            scope.ServiceProvider.GetRequiredService<IPartnerSettlementTotals>().Should().BeOfType<BemAqui.Finance.Application.PartnerSettlement.SettlementLedgerTotals>();
        }

        var clientId = NewId("lotes");
        var app = await AppAsync(clientId);
        var contract = await ContractAsync(app);
        var appId = await AppIdAsync(clientId);
        // Mês do fechamento: recebido 900, repasse 300 (o substituído não conta), taxa 40, recarga 50. Mês anterior: recarga 150. Outro aplicativo: ignorado.
        await AddBatchAsync(appId, clientId, MonthStart(2).AddDays(3),
            ("recebimento", 900m, null, false), ("repasse_terceiros", 300m, null, false), ("repasse_terceiros", 999m, null, true), ("taxa_gateway", 40m, null, false),
            ("adiantamento_cliente", 50m, contract, false));
        await AddBatchAsync(appId, clientId, MonthStart(3).AddDays(10), ("adiantamento_cliente", 150m, contract, false));
        await AddBatchAsync(Guid.NewGuid(), clientId, MonthStart(2).AddDays(3), ("recebimento", 5000m, null, false), ("adiantamento_cliente", 777m, contract, false));

        // Recargas dos lotes até o fim do mês = 200 (150 no mês anterior: o saldo inicial que o ERP conhece, INT-09b); consumo 30 → o ERP espera saldo final 170.
        object Advances(decimal topups, decimal closing) => new
        {
            opening = 150m, topups, consumed = 30m, closing,
            byContract = new[] { new { contractExternalId = contract, opening = 150m, topups, consumed = 30m, closing } },
        };

        var refused = await BodyAsync(await PostAsync(app, Closing(NewId("fechamento"), Month(2), contract, advances: Advances(40m, 160m))), HttpStatusCode.UnprocessableEntity);
        var reason = refused.GetProperty("contracts")[0].GetProperty("reasons")[0];
        reason.GetProperty("code").GetString().Should().Be("advances_mismatch", "CA 5b: o saldo não bate com o acumulado dos lotes");
        reason.GetProperty("computed").GetDecimal().Should().Be(170m);

        var created = await BodyAsync(await PostAsync(app, Closing(NewId("fechamento"), Month(2), contract, advances: Advances(50m, 170m),
            cashCheck: new { received = 950m, passedThrough = 300m, fees = 40m })), HttpStatusCode.Created);
        created.GetProperty("customerAdvances").GetProperty("ledgerChecked").GetBoolean().Should().BeTrue();
        var cash = created.GetProperty("cashCheck");
        (cash.GetProperty("batchReceived").GetDecimal(), cash.GetProperty("batchPassedThrough").GetDecimal(), cash.GetProperty("batchFees").GetDecimal()).Should().Be((900m, 300m, 40m));
        created.GetProperty("warnings").EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("code").GetString().Should().Be("cash_in_transit", "CA 6: 950 informado − 900 dos lotes");
    }

    [Fact]
    public async Task Fechamento_com_milhares_de_contratos_inventados_e_recusado_sem_travar_os_inexistentes()
    {
        // Revisão de segurança: 2.000 externalIds que não existem não pegam trava (a tabela de travas é de todos os tenants); a resposta é a recusa de sempre.
        var app = await AppAsync(NewId("inventados"));
        var contract = await ContractAsync(app);
        var lines = Enumerable.Range(0, 1999).Select(i => (object)new { contractExternalId = "inventado-" + i, type = "receita", amount = 1m })
            .Append(new { contractExternalId = contract, type = "receita", amount = 1m }).ToArray();
        var body = new
        {
            externalId = NewId("fechamento"), competence = Month(2), lines,
            totals = new { byType = new Dictionary<string, decimal> { ["receita"] = 2000m }, contracts = 2000, lines = 2000, result = 2000m },
        };
        var refused = await BodyAsync(await PostAsync(app, body), HttpStatusCode.UnprocessableEntity);
        refused.GetProperty("code").GetString().Should().Be("closing_rejected");
        var perContract = refused.GetProperty("contracts").EnumerateArray().ToList();
        perContract.Should().HaveCount(1999).And.OnlyContain(c => c.GetProperty("reasons")[0].GetProperty("code").GetString() == "contract_not_found");
        perContract.Should().NotContain(c => c.GetProperty("contractExternalId").GetString() == contract, "o contrato que existe passa e é o único travado");
    }

    [Fact]
    public async Task Customer_advances_sem_byContract_responde_validation()
    {
        var app = await AppAsync(NewId("bycontract"));
        var contract = await ContractAsync(app);
        var response = await BodyAsync(await PostAsync(app, Closing(NewId("fechamento"), Month(2), contract, advances: new { opening = 0m, topups = 10m, consumed = 0m, closing = 10m })),
            HttpStatusCode.UnprocessableEntity);
        response.GetProperty("errors").TryGetProperty("totals.customerAdvances.byContract", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Reenvio_com_o_mesmo_valor_em_outra_escala_e_o_mesmo_corpo()
    {
        // Revisão B3: 1000.0 e 1000.00 são o mesmo valor; o reenvio responde unchanged, não 409.
        var app = await AppAsync(NewId("escala"));
        var contract = await ContractAsync(app);
        var id = NewId("fechamento");
        (await PostAsync(app, Closing(id, Month(2), contract, revenue: 1000.0m, fee: 50.0m))).StatusCode.Should().Be(HttpStatusCode.Created);
        var again = await BodyAsync(await PostAsync(app, Closing(id, Month(2), contract, revenue: 1000.00m, fee: 50.00m)), HttpStatusCode.OK);
        again.GetProperty("outcome").GetString().Should().Be("unchanged");
    }

    [Fact]
    public async Task Competencia_sem_movimento_e_aceita_e_registrada_com_zero()
    {
        // Revisão B4 (decisão conservadora): fechamento vazio é aceito e gravado "Aguardando aceite" com tudo zero.
        var app = await AppAsync(NewId("vazio"));
        var id = NewId("fechamento");
        var body = new
        {
            externalId = id, competence = Month(2), lines = Array.Empty<object>(),
            totals = new { byType = new Dictionary<string, decimal>(), contracts = 0, lines = 0, result = 0m },
        };
        var created = await BodyAsync(await PostAsync(app, body), HttpStatusCode.Created);
        created.GetProperty("status").GetString().Should().Be("awaiting_acceptance");
        created.GetProperty("totals").GetProperty("result").GetDecimal().Should().Be(0m);
        created.GetProperty("contracts").GetArrayLength().Should().Be(0);
        var stored = await QueryAsync(db => db.PartnerPeriodClosings.SingleAsync(c => c.ExternalId == id));
        (stored.LineCount, stored.ContractCount, stored.Result).Should().Be((0, 0, 0m));
    }

    [Fact]
    public async Task Fechamento_espera_o_contrato_que_esta_mudando_e_confere_a_situacao_nova()
    {
        // Revisão M1: quem muda a situação do contrato segura a trava do contrato externo; o fechamento espera e confere o contrato já cancelado.
        var clientId = NewId("trava");
        var app = await AppAsync(clientId);
        var contract = await ContractAsync(app);
        var appId = await AppIdAsync(clientId);

        await using var holder = await ScopeAsync();
        var db = holder.ServiceProvider.GetRequiredService<BemAqui.Commercial.Application.ICommercialDb>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await AdvisoryLocks.LockAllAsync(db.Database, [PartnerContractLocks.KeyOf(appId, contract)]);

        var pending = PostAsync(app, Closing(NewId("fechamento"), Month(2), contract));
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        pending.IsCompleted.Should().BeFalse("o fechamento espera a trava do contrato");

        var contractId = await db.ContractExternalRefs.Where(r => r.AppId == appId && r.ExternalId == contract).Select(r => r.ContractId).SingleAsync();
        var entity = await db.Contracts.SingleAsync(c => c.Id == contractId);
        entity.Status = BemAqui.Commercial.Domain.ContractStatus.Cancelled;
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        var refused = await BodyAsync(await pending, HttpStatusCode.UnprocessableEntity);
        refused.GetProperty("contracts")[0].GetProperty("reasons")[0].GetProperty("code").GetString().Should().Be("contract_not_active");
    }

    [Fact]
    public async Task Cancelar_o_contrato_espera_o_fechamento_que_esta_conferindo()
    {
        // Revisão M1, o outro lado: o cancelamento pelo ERP espera a trava do contrato externo (a que o fechamento segura enquanto confere).
        var clientId = NewId("cancela");
        var app = await AppAsync(clientId);
        var contract = await ContractAsync(app);
        var appId = await AppIdAsync(clientId);

        await using var holder = await ScopeAsync();
        var lockDb = holder.ServiceProvider.GetRequiredService<TenantDbContext>();
        await using var transaction = await lockDb.Database.BeginTransactionAsync();
        await AdvisoryLocks.LockAllAsync(lockDb.Database, [PartnerContractLocks.KeyOf(appId, contract)]);

        await using var other = await ScopeAsync();
        var commercial = other.ServiceProvider.GetRequiredService<BemAqui.Commercial.Application.ICommercialDb>();
        var contractId = await commercial.ContractExternalRefs.Where(r => r.AppId == appId && r.ExternalId == contract).Select(r => r.ContractId).SingleAsync();
        var version = await commercial.Contracts.Where(c => c.Id == contractId).Select(c => c.Version).SingleAsync();
        var cancel = other.ServiceProvider.GetRequiredService<BemAqui.Commercial.Application.ContractService>()
            .CancelAsync(contractId, new BemAqui.Commercial.Application.ContractCancelInput("Encerrado pelo cliente", version));
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        cancel.IsCompleted.Should().BeFalse("o cancelamento espera a trava do contrato externo");

        await transaction.CommitAsync();
        (await cancel).IsSuccess.Should().BeTrue();
    }

    [Fact]
    [Trait(LoadTest.Trait, LoadTest.Value)]
    public async Task Fechamento_com_2000_linhas_valida_em_menos_de_5_segundos()
    {
        var app = await AppAsync(NewId("carga"));
        var contracts = new List<string>();
        for (var i = 0; i < 20; i++)
        {
            contracts.Add(await ContractAsync(app));
        }

        var lines = Enumerable.Range(0, 2000).Select(i => new { contractExternalId = contracts[i % contracts.Count], type = "receita", amount = 10.25m, category = "c" + (i % 50) }).ToArray();
        var body = new
        {
            externalId = NewId("fechamento"),
            competence = Month(2),
            lines,
            totals = new { byType = new Dictionary<string, decimal> { ["receita"] = 20_500m }, contracts = contracts.Count, lines = 2000, result = 20_500m },
        };

        var watch = Stopwatch.StartNew();
        var response = await PostAsync(app, body);
        watch.Stop();
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), "CA 8");
    }
}
