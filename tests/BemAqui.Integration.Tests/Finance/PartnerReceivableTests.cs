using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Application;
using BemAqui.Finance.Application.PartnerReceivables;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Finance.Infrastructure.Inter;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.ConnectedApps;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Messaging;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Hangfire;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// INT-08a: título a receber pela API dos aplicativos parceiros (<c>PUT/GET /api/v1/integration/receivables/{externalId}</c> e <c>POST …/cancel</c>, contrato
/// <c>partner-finance-v1</c>), com parceiro do catálogo, token gravado pelo hash, cliente e contrato externos (INT-07a/07b), o mapa de contas (INT-13) e o Inter de mentira
/// (BNK-01b) com os jobs capturados. Cada teste prova um grupo de critérios.
/// </summary>
public partial class PartnerReceivableTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string HostA = "a.localhost";
    private const string Base = "/api/v1/integration/receivables/";
    private const string Contracts = "/api/v1/integration/contracts/";
    private const string Parties = "/api/v1/integration/parties/";
    private static readonly string[] AllScopes =
        ["parties.view", "parties.create", "parties.edit", "projects.view", "projects.register_external", "finance.view", "finance.create", "finance.edit"];

    private static int _code = 700;

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private FakeInter Inter => tenancy.State<FakeInter>();

    private CapturingJobClient Jobs => tenancy.State<CapturingJobClient>();

    private WebApplicationFactory<Program> Factory => tenancy.Shared("parceiros-titulos", b =>
    {
        b.UseSetting("Integrations:AppRateLimit:TokenPerMinute", "100000");
        b.UseSetting("Integrations:PartnerApps:StaleGrace", "00:00:00");
        b.UseSetting("Inter:HandlerDisposeDelay", "00:00:00");
        b.UseSetting("Inter:BillingPollDelay", "00:00:00");
        b.UseSetting("Integrations:OutboundWebhooks:EventsReadLag", "00:00:00"); // INT-10: releitura sem o atraso de segurança
        b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IInterHandlerFactory>();
            s.AddSingleton<IInterHandlerFactory>(Inter);
            s.RemoveAll<IBackgroundJobClient>();
            s.AddSingleton<IBackgroundJobClient>(Jobs);
        });
    });

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static string MonthOf(DateOnly d) => d.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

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

    private async Task AddPartnerAsync(string clientId, string[]? events = null, string? webhookUrl = null)
    {
        var app = new PartnerApp
        {
            ClientId = clientId, Name = "Parceiro " + clientId, StartUrl = "https://" + clientId + ".test/iniciar", RedirectUris = ["https://" + clientId + ".test/cb"],
            AllowedScopes = [.. AllScopes], EventTypes = [.. events ?? []], Status = PartnerAppStatus.Homologated, CreatedAt = DateTimeOffset.UtcNow, WebhookUrl = webhookUrl ?? string.Empty,
            UpdatedAt = DateTimeOffset.UtcNow,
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

    private async Task<(Guid Id, string Stamp)> OwnerAsync()
    {
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "tit" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var groupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
        db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        var current = await db.Users.Where(u => u.Id == id).Select(u => u.SecurityStamp).SingleAsync();
        return (id, current);
    }

    /// <summary>Pessoa do Proprietário no ERP (com a prova recente do 2FA).</summary>
    private async Task<HttpClient> PersonAsync(bool recentTwoFactor = true)
    {
        await SetModulesAsync();
        var (id, stamp) = await OwnerAsync();
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            TestTokens.Create(tenancy.TenantA.Id, HostA, userId: id, stamp: stamp, otpAt: recentTwoFactor ? DateTimeOffset.UtcNow : null));
        return client;
    }

    private sealed record Accounts(Guid Revenue, Guid PassThrough);

    /// <summary>Aplicativo conectado com os escopos pedidos e o mapa do caminho Título: receita própria em conta de receita e repasse em conta Fora da DRE.</summary>
    private async Task<(HttpClient Client, Accounts Accounts)> AppAsync(string clientId, params string[] scopes)
    {
        var (client, accounts, _) = await ConnectAppAsync(clientId, scopes, null, null);
        return (client, accounts);
    }

    /// <summary>Como <see cref="AppAsync"/>, com os tipos de aviso e o endereço de avisos do cadastro do aplicativo (INT-10); devolve também a conexão.</summary>
    private async Task<(HttpClient Client, Accounts Accounts, Guid ConnectionId)> ConnectAppAsync(string clientId, string[] scopes, string[]? events, string? webhookUrl)
    {
        await SetModulesAsync();
        await AddPartnerAsync(clientId, events, webhookUrl);
        var (grantor, _) = await OwnerAsync();
        var token = AppClaims.AccessPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        await using var scope = await ScopeAsync();
        var identity = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var definition = scope.ServiceProvider.GetRequiredService<IAppDefinitions>().Find(clientId)!;
        var app = await scope.ServiceProvider.GetRequiredService<OAuthAuthorizeService>().EnsureAppAsync(definition, CancellationToken.None);
        var connection = AppConnection.Create(app.Id, grantor, scopes.Length == 0 ? AllScopes : scopes, "Empresa de teste", now);
        identity.AppConnections.Add(connection);
        identity.AppTokens.Add(new AppToken
        {
            TokenHash = OpaqueToken.Hash(token), Kind = AppTokenKind.Access, ConnectionId = connection.Id, FamilyId = Guid.NewGuid(), CreatedAt = now, ExpiresAt = now + AppToken.AccessLifetime,
        });
        await identity.SaveChangesAsync();

        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var revenue = new Account { Code = "9.8." + Interlocked.Increment(ref _code), Name = "Receita do aplicativo", Type = AccountType.Revenue, DreGroup = DreGroup.GrossRevenue };
        var outside = new Account { Code = "9.8." + Interlocked.Increment(ref _code), Name = "Repasse a terceiros", Type = AccountType.Liability, DreGroup = DreGroup.OutsideDre };
        var center = new CostCenter { Code = "9.6." + Interlocked.Increment(ref _code), Name = "Operação do aplicativo" };
        db.Accounts.AddRange(revenue, outside);
        db.CostCenters.Add(center);
        db.PartnerAccountRules.Add(new PartnerAccountRule { ClientId = clientId, Path = PartnerMapPath.Receivable, LineType = PartnerReceivablePart.OwnRevenue, AccountId = revenue.Id, UpdatedAt = now });
        db.PartnerAccountRules.Add(new PartnerAccountRule { ClientId = clientId, Path = PartnerMapPath.Receivable, LineType = PartnerReceivablePart.PassThrough, AccountId = outside.Id, UpdatedAt = now });
        db.PartnerAccountSettings.Add(new PartnerAccountSettings { ClientId = clientId, DefaultCostCenterId = center.Id, UpdatedAt = now });
        await db.SaveChangesAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (client, new Accounts(revenue.Id, outside.Id), connection.Id);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, object body, string? key = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private static string NewCnpj()
    {
        var digits = Guid.NewGuid().ToString("N").Where(char.IsAsciiDigit).Concat("12345678").Take(8).Select(c => c - '0').Concat([0, 0, 0, 1]).ToList();
        int Dv(int[] weights) { var r = digits.Select((x, i) => x * weights[i]).Sum() % 11; return r < 2 ? 0 : 11 - r; }
        digits.Add(Dv([5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]));
        digits.Add(Dv([6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]));
        return string.Concat(digits);
    }

    /// <summary>Cliente (com endereço de cobrança) e contrato externos do aplicativo; devolve os dois <c>externalId</c>.</summary>
    private static async Task<(string Party, string Contract)> PartyAndContractAsync(HttpClient app)
    {
        var party = NewId("cli");
        var address = new { zipCode = "01310100", street = "Avenida Paulista", number = "1000", district = "Bela Vista", city = "São Paulo", state = "SP" };
        (await SendAsync(app, HttpMethod.Put, Parties + party, new { document = NewCnpj(), legalName = "Pagadora " + party + " Ltda", address })).StatusCode.Should().Be(HttpStatusCode.Created);
        var contract = NewId("ctr");
        (await SendAsync(app, HttpMethod.Put, Contracts + contract, new { partyExternalId = party, title = "Contrato " + contract, startsOn = Iso(Today.AddMonths(-6)) }))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        return (party, contract);
    }

    private static object Title(string party, string? contract, decimal amount = 1000m, DateOnly? due = null, string collection = "none", object[]? composition = null,
        string? description = null, string? competence = null, object? settlement = null) => new
    {
        partyExternalId = party, contractExternalId = contract, category = "saas", description, competence, issueDate = Iso(Today), dueDate = Iso(due ?? Today.AddDays(10)), amount,
        composition, collection, settlement,
    };

    private static object Paid(decimal amount = 1000m, DateOnly? paidOn = null, string accountKey = "bank_main") =>
        new { paidOn = Iso(paidOn ?? Today), amount, accountKey, method = "pix" };

    private static object Part(string nature, decimal amount) => new { nature, amount };

    private Task<PartnerReceivable> PartnerAsync(string externalId) => QueryAsync(db => db.PartnerReceivables.AsNoTracking().SingleAsync(p => p.ExternalId == externalId));

    private async Task<Receivable> ReceivableAsync(string externalId)
    {
        var partner = await PartnerAsync(externalId);
        return await QueryAsync(db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == partner.ReceivableId));
    }

    private async Task DrainAsync()
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        for (var round = 0; round < 40; round++)
        {
            await using (var scope = await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
            {
                await scope.ServiceProvider.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(info);
            }

            if (await QueryAsync(db => db.OutboxMessages.CountAsync(m => m.ProcessedAt == null && m.DeadLetteredAt == null && m.NextAttemptAt <= DateTimeOffset.UtcNow.AddSeconds(1))) == 0)
            {
                return;
            }

            await Task.Delay(250);
        }
    }

    private async Task ProcessAsync(Func<BillingSlipProcessor, Task> job)
    {
        await using var scope = await ScopeAsync();
        await job(scope.ServiceProvider.GetRequiredService<BillingSlipProcessor>());
    }

    private async Task<string?> CollectionReasonAsync(Guid receivableId)
    {
        await using var scope = await ScopeAsync();
        return await scope.ServiceProvider.GetRequiredService<CollectionEligibility>().ReasonAsync(receivableId);
    }

    private Task<int> SetIntegrationAsync(Guid bankAccountId, BankIntegrationStatus status) =>
        QueryAsync(db => db.BankIntegrations.Where(i => i.BankAccountId == bankAccountId).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, status)));

    [Fact]
    public async Task Titulo_nasce_com_cliente_contrato_e_contas_do_mapa_e_so_a_receita_propria_entra_no_DRE()
    {
        var (app, accounts) = await AppAsync(NewId("tit"));
        var (party, contract) = await PartyAndContractAsync(app);
        var id = NewId("fat");

        var created = await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id,
            Title(party, contract, 1000m, composition: [Part("receita_propria", 300m), Part("repasse_terceiros", 700m)])), HttpStatusCode.Created);
        created.GetProperty("result").GetString().Should().Be("created");
        created.GetProperty("number").GetString().Should().StartWith("CR");
        created.GetProperty("status").GetString().Should().Be("open");
        created.GetProperty("collectionStatus").GetString().Should().Be(PartnerReceivableRules.NotCollected, "collection none: só o título");
        created.GetProperty("composition").GetArrayLength().Should().Be(2);
        created.GetProperty("invoice").ValueKind.Should().Be(JsonValueKind.Null, "nota só com a FIS-07");
        created.TryGetProperty("id", out _).Should().BeFalse("o aplicativo nunca recebe o id do ERP");
        created.TryGetProperty("accountId", out _).Should().BeFalse();

        var receivable = await ReceivableAsync(id);
        receivable.Origin.Should().Be(BemAqui.SharedKernel.DocumentOrigin.PartnerApp);
        receivable.AccountId.Should().Be(accounts.Revenue, "conta da receita própria (CA 1)");
        receivable.CostCenterId.Should().NotBeNull("centro padrão do mapa");
        receivable.ProjectId.Should().NotBeNull("o projeto do contrato");
        var parts = await QueryAsync(db => db.PartnerReceivableParts.AsNoTracking().Where(p => p.PartnerReceivableId == receivable.OriginId).ToListAsync());
        parts.Should().HaveCount(2);
        parts.Single(p => p.Nature == PartnerReceivablePart.PassThrough).AccountId.Should().Be(accounts.PassThrough, "CA 1b: repasse na conta Fora da DRE");

        // CA 8: no DRE (regime do título), a parte de receita própria na conta de receita; o título inteiro não entra de novo pela conta do título.
        await using (var scope = await ScopeAsync())
        {
            var recognition = ActivatorUtilities.CreateInstance<TitleRevenueRecognition>(scope.ServiceProvider);
            var month = new DateOnly(Today.Year, Today.Month, 1);
            var result = await recognition.RecognizeAsync(month, month.AddMonths(1).AddDays(-1), null);
            result.Amounts.Where(a => a.AccountId == accounts.Revenue).Sum(a => a.Amount).Should().Be(300m);
            result.Amounts.Where(a => a.AccountId == accounts.PassThrough).Sum(a => a.Amount).Should().Be(700m, "fica na conta Fora da DRE, que o DRE não soma");
        }

        // CA 1b: soma diferente, natureza desconhecida, repasse em conta de resultado e cliente desconhecido: 422, nada gravado.
        var before = await QueryAsync(db => db.Receivables.CountAsync());
        Code(await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + NewId("fat"), Title(party, contract, 1000m, composition: [Part("receita_propria", 999m)])),
            HttpStatusCode.UnprocessableEntity)).Should().Be(PartnerReceivableValidation.TotalsMismatchCode);
        Code(await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + NewId("fat"), Title(NewId("cli"), null)), HttpStatusCode.UnprocessableEntity)).Should().Be("validation");
        (await QueryAsync(db => db.Receivables.CountAsync())).Should().Be(before);

        // CA 1c: leitura igual ao que foi gravado, sem "result".
        var read = await BodyAsync(await app.GetAsync(Base + id), HttpStatusCode.OK);
        read.GetProperty("amount").GetDecimal().Should().Be(1000m);
        read.GetProperty("competence").GetString().Should().Be(MonthOf(Today));
        read.TryGetProperty("result", out _).Should().BeFalse();

        // CA 5: no ERP, valor e conta do título do aplicativo não mudam; a descrição muda.
        var person = await PersonAsync();
        var erp = await BodyAsync(await person.GetAsync("/api/v1/finance/receivables/" + receivable.Id), HttpStatusCode.OK);
        var version = erp.GetProperty("version").GetUInt32();
        Code(await BodyAsync(await person.PutAsJsonAsync("/api/v1/finance/receivables/" + receivable.Id,
            new ReceivableUpdateInput("Fatura", accounts.Revenue, receivable.CostCenterId, receivable.ProjectId, 1500m, version)), HttpStatusCode.Conflict))
            .Should().Be(ReceivableService.PartnerAppCode);
        // Revisão de segurança (B4): a descrição editada no ERP volta ao aplicativo; sem dado pessoal.
        Code(await BodyAsync(await person.PutAsJsonAsync("/api/v1/finance/receivables/" + receivable.Id,
            new ReceivableUpdateInput("Fatura do CPF 123.456.789-09", accounts.Revenue, receivable.CostCenterId, receivable.ProjectId, 1000m, version)), HttpStatusCode.UnprocessableEntity))
            .Should().Be(PartnerFreeText.PersonalDataCode);
        (await person.PutAsJsonAsync("/api/v1/finance/receivables/" + receivable.Id,
            new ReceivableUpdateInput("Fatura de dezembro", accounts.Revenue, receivable.CostCenterId, receivable.ProjectId, 1000m, version))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Cobranca_do_ERP_fica_pendente_sem_Inter_e_depois_emite_reemite_na_alteracao_e_cancela()
    {
        var (app, _) = await AppAsync(NewId("tit"));
        var (party, contract) = await PartyAndContractAsync(app);
        var id = NewId("fat");
        var body = Title(party, contract, 500m, collection: "erp");

        // CA 2: sem integração bancária o título nasce e a cobrança fica pendente, sem erro para o aplicativo.
        var pending = await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, body), HttpStatusCode.Created);
        pending.GetProperty("collectionStatus").GetString().Should().Be(PartnerReceivableRules.PendingSetup);
        pending.GetProperty("collectionMessage").GetString().Should().StartWith("Pendente de configuração");
        (await PartnerAsync(id)).CollectionPending.Should().Be(PartnerReceivableService.PendingNoBank);

        // Conta do Inter conectada e testada: o reenvio igual tenta a cobrança de novo e o boleto é pedido.
        var person = await PersonAsync();
        var bank = await BankIntegrationFixture.BankAccountAsync(person);
        var interClient = "tit-" + Guid.NewGuid().ToString("N")[..12];
        Inter.Account(interClient).ClientSecret = "segredo-titulo";
        var saved = await person.PutAsync($"{BankIntegrationFixture.Base}/{bank}", BankIntegrationFixture.Form(interClient, "segredo-titulo", TestInterCertificate.Create()));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

        var requested = await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, body), HttpStatusCode.OK);
        requested.GetProperty("result").GetString().Should().Be("unchanged");
        requested.GetProperty("collectionStatus").GetString().Should().Be("requested", "CA 1: boleto com Pix pedido");
        var receivable = await ReceivableAsync(id);
        var first = await QueryAsync(db => db.BillingSlips.AsNoTracking().SingleAsync(s => s.ReceivableId == receivable.Id));
        await ProcessAsync(p => p.IssueAsync(first.Id));
        var issued = await BodyAsync(await app.GetAsync(Base + id), HttpStatusCode.OK);
        issued.GetProperty("slip").GetProperty("status").GetString().Should().Be("issued");
        issued.GetProperty("slip").GetProperty("digitableLine").GetString().Should().NotBeNullOrEmpty("CA 1c");

        // CA 3: valor novo com boleto aberto: o título muda, o boleto antigo é cancelado no banco e o novo sai na confirmação.
        var changed = await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 650m, collection: "erp")), HttpStatusCode.OK);
        changed.GetProperty("result").GetString().Should().Be("updated");
        changed.GetProperty("amount").GetDecimal().Should().Be(650m);
        changed.GetProperty("revision").GetInt32().Should().Be(2);
        changed.GetProperty("collectionStatus").GetString().Should().Be(PartnerReceivableRules.Reissuing);
        await ProcessAsync(p => p.CancelAsync(first.Id));
        await DrainAsync();
        var slips = await QueryAsync(db => db.BillingSlips.AsNoTracking().Where(s => s.ReceivableId == receivable.Id).OrderBy(s => s.RequestedAt).ToListAsync());
        slips.Should().HaveCount(2);
        slips[0].Status.Should().Be(BillingSlipStatus.Cancelled);
        slips[1].Status.Should().Be(BillingSlipStatus.Requested);
        slips[1].Amount.Should().Be(650m, "o boleto novo com o valor novo");
        (await PartnerAsync(id)).ReissuePending.Should().BeFalse();

        // Revisão de segurança (M1): redução com o boleto novo emitido; o banco recusa o cancelamento do antigo (integração desligada). O título sai da reemissão,
        // a cobrança fica pendente, o aplicativo não recebe a linha do boleto de valor antigo e a régua não cobra o título.
        await ProcessAsync(p => p.IssueAsync(slips[1].Id));
        var reduced = await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 600m, collection: "erp")), HttpStatusCode.OK);
        reduced.GetProperty("collectionStatus").GetString().Should().Be(PartnerReceivableRules.Reissuing);
        (await CollectionReasonAsync(receivable.Id)).Should().Be(CollectionEligibility.ReissuingReason, "fora da régua durante a reemissão");
        (await QueryAsync(db => db.Notifications.CountAsync(n => n.Type == PartnerReceivableService.ChangeNotification && n.Link == "/app/financeiro/receber/" + receivable.Id)))
            .Should().BeGreaterThan(0, "M2: redução de valor pelo aplicativo avisa quem tem finance.edit");
        await SetIntegrationAsync(slips[1].BankAccountId, BankIntegrationStatus.Disabled);
        await ProcessAsync(p => p.CancelAsync(slips[1].Id));
        await DrainAsync();
        await SetIntegrationAsync(slips[1].BankAccountId, BankIntegrationStatus.Active);
        var stopped = await PartnerAsync(id);
        stopped.ReissuePending.Should().BeFalse("o cancelamento recusado tira o título da reemissão");
        stopped.CollectionPending.Should().Be(PartnerReceivableService.PendingRefused);
        var refusedView = await BodyAsync(await app.GetAsync(Base + id), HttpStatusCode.OK);
        refusedView.GetProperty("collectionStatus").GetString().Should().Be(PartnerReceivableRules.PendingSetup);
        refusedView.GetProperty("slip").GetProperty("digitableLine").ValueKind.Should().Be(JsonValueKind.Null, "o boleto ativo é o de valor antigo");
        (await app.GetAsync(Base + id + "/pdf")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CollectionReasonAsync(receivable.Id)).Should().Be(CollectionEligibility.ReissuingReason);

        // Boleto antigo expirado com a reemissão pendente: mesma saída.
        await QueryAsync(db => db.PartnerReceivables.Where(p => p.ExternalId == id)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.ReissuePending, true).SetProperty(p => p.CollectionPending, (string?)null)));
        await using (var scope = await ScopeAsync())
        {
            await scope.ServiceProvider.GetRequiredService<PartnerReceivableSlipConsumer>()
                .HandleAsync(new BillingSlipCancelled(slips[1].Id, receivable.Id, "Expired", Expired: true), CancellationToken.None);
        }

        (await PartnerAsync(id)).Should().Match<PartnerReceivable>(p => !p.ReissuePending && p.CollectionPending == PartnerReceivableService.PendingRefused);

        // Mudar o que a API não deixa: 409 com os campos.
        var locked = await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 650m, collection: "none")), HttpStatusCode.Conflict);
        Code(locked).Should().Be(PartnerReceivableService.NotEditableCode);

        // CA 4: cancelar sem pagamento cancela o título e pede o cancelamento do boleto; de novo, 200 igual.
        var cancelled = await BodyAsync(await SendAsync(app, HttpMethod.Post, Base + id + "/cancel", new { reason = "Fatura emitida em duplicidade" }), HttpStatusCode.OK);
        cancelled.GetProperty("status").GetString().Should().Be("cancelled");
        cancelled.GetProperty("cancelledAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        (await ReceivableAsync(id)).CancelReason.Should().StartWith(PartnerReceivableService.CancelPrefix);
        (await QueryAsync(db => db.Notifications.CountAsync(n => n.Type == PartnerReceivableService.ChangeNotification && n.Title.Contains("cancelou"))))
            .Should().BeGreaterThan(0, "M2: cancelamento pelo aplicativo avisa quem tem finance.edit");
        (await BodyAsync(await SendAsync(app, HttpMethod.Post, Base + id + "/cancel", new { reason = "De novo" }), HttpStatusCode.OK)).GetProperty("status").GetString().Should().Be("cancelled");
        Code(await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 700m, collection: "erp")), HttpStatusCode.Conflict))
            .Should().Be(PartnerReceivableService.NotEditableCode);
    }

    [Fact]
    public async Task Titulo_pago_nao_muda_nem_cancela_e_competencia_fechada_recusa()
    {
        var (app, _) = await AppAsync(NewId("tit"));
        var (party, contract) = await PartyAndContractAsync(app);
        var paidId = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + paidId, Title(party, contract))).StatusCode.Should().Be(HttpStatusCode.Created);
        var paid = await ReceivableAsync(paidId);
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
            var tracked = await db.Receivables.SingleAsync(r => r.Id == paid.Id);
            tracked.Status = ReceivableStatus.Paid;
            await db.SaveChangesAsync();
        }

        Code(await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + paidId, Title(party, contract, 1200m)), HttpStatusCode.Conflict)).Should().Be(PartnerReceivableService.NotEditableCode, "CA 3");
        Code(await BodyAsync(await SendAsync(app, HttpMethod.Post, Base + paidId + "/cancel", new { reason = "Desistência" }), HttpStatusCode.Conflict))
            .Should().Be(PartnerReceivableService.NotCancellableCode, "CA 4");
        (await BodyAsync(await app.GetAsync(Base + paidId), HttpStatusCode.OK)).GetProperty("status").GetString().Should().Be("paid");

        // CA 7: fechamento aceito da competência trava criar, alterar e cancelar título dela.
        var openId = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + openId, Title(party, contract))).StatusCode.Should().Be(HttpStatusCode.Created);
        var partner = await PartnerAsync(openId);
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
            db.PartnerPeriodClosings.Add(new PartnerPeriodClosing
            {
                AppId = partner.AppId, ClientId = partner.ClientId, AppName = partner.AppName, ConnectionId = partner.ConnectionId, ExternalId = NewId("fechamento"),
                Competence = partner.Competence, Status = PartnerClosingStatus.Accepted, BodyHash = "x", ReceivedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
                DecidedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        Code(await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + NewId("fat"), Title(party, contract)), HttpStatusCode.Conflict)).Should().Be(PartnerReceivableService.PeriodClosedCode);
        Code(await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + openId, Title(party, contract, 900m)), HttpStatusCode.Conflict)).Should().Be(PartnerReceivableService.PeriodClosedCode);
        Code(await BodyAsync(await SendAsync(app, HttpMethod.Post, Base + openId + "/cancel", new { reason = "Desistência" }), HttpStatusCode.Conflict))
            .Should().Be(PartnerReceivableService.PeriodClosedCode);
    }

    [Fact]
    public async Task Mesma_chave_nao_duplica_e_envios_em_paralelo_gravam_um_titulo_so()
    {
        var (app, _) = await AppAsync(NewId("tit"));
        var (party, contract) = await PartyAndContractAsync(app);

        // CA 6: a mesma Idempotency-Key em paralelo: um grava, os outros esperam (409 idempotency_in_progress) ou recebem a mesma resposta.
        var id = NewId("fat");
        var key = Guid.NewGuid().ToString();
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract), key)));
        foreach (var response in responses)
        {
            var text = await response.Content.ReadAsStringAsync();
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                text.Should().Contain("idempotency_in_progress");
            }
            else
            {
                response.StatusCode.Should().Be(HttpStatusCode.Created, text);
            }
        }

        var replay = await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract), key);
        replay.StatusCode.Should().Be(HttpStatusCode.Created, "a mesma chave devolve a mesma resposta");

        // Chaves diferentes, mesmo externalId: a trava por título põe em fila; um cria e os outros veem "unchanged".
        var other = NewId("fat");
        var parallel = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SendAsync(app, HttpMethod.Put, Base + other, Title(party, contract))));
        parallel.Select(r => r.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.Created || s == HttpStatusCode.OK);
        parallel.Count(r => r.StatusCode == HttpStatusCode.Created).Should().Be(1);

        (await QueryAsync(db => db.PartnerReceivables.CountAsync(p => p.ExternalId == id || p.ExternalId == other))).Should().Be(2);
        var partyId = (await ReceivableAsync(id)).PartyId;
        (await QueryAsync(db => db.Receivables.CountAsync(r => r.Origin == BemAqui.SharedKernel.DocumentOrigin.PartnerApp && r.PartyId == partyId))).Should().Be(2, "nada duplicou");
    }

    [Fact]
    public async Task Titulo_de_outro_aplicativo_responde_404_igual_e_sem_escopo_e_recusado()
    {
        var (appA, _) = await AppAsync(NewId("tit"));
        var (party, contract) = await PartyAndContractAsync(appA);
        var id = NewId("fat");
        (await SendAsync(appA, HttpMethod.Put, Base + id, Title(party, contract))).StatusCode.Should().Be(HttpStatusCode.Created);

        var (appB, _) = await AppAsync(NewId("tit"));
        var missing = await BodyAsync(await appB.GetAsync(Base + NewId("fat")), HttpStatusCode.NotFound);
        var foreign = await BodyAsync(await appB.GetAsync(Base + id), HttpStatusCode.NotFound);
        foreign.GetProperty("detail").GetString().Should().Be(missing.GetProperty("detail").GetString(), "o título de outro aplicativo é igual ao inexistente");
        (await SendAsync(appB, HttpMethod.Post, Base + id + "/cancel", new { reason = "Tentativa" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await appB.GetAsync(Base + id + "/pdf")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // O cliente e o contrato do aplicativo A não existem para o B.
        Code(await BodyAsync(await SendAsync(appB, HttpMethod.Put, Base + id, Title(party, null)), HttpStatusCode.UnprocessableEntity)).Should().Be("validation");
        (await ReceivableAsync(id)).Status.Should().Be(ReceivableStatus.Open);

        // Sem finance.edit o aplicativo não cancela.
        var (readOnly, _) = await AppAsync(NewId("tit"), "parties.view", "parties.create", "projects.view", "projects.register_external", "finance.view", "finance.create");
        (await SendAsync(readOnly, HttpMethod.Post, Base + NewId("fat") + "/cancel", new { reason = "Teste" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Revisão de segurança (M2): só com finance.create, cria e reenvia igual, mas não altera título que já existe.
        var (ownParty, ownContract) = await PartyAndContractAsync(readOnly);
        var own = NewId("fat");
        (await SendAsync(readOnly, HttpMethod.Put, Base + own, Title(ownParty, ownContract))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await SendAsync(readOnly, HttpMethod.Put, Base + own, Title(ownParty, ownContract))).StatusCode.Should().Be(HttpStatusCode.OK, "reenvio igual não altera");
        Code(await BodyAsync(await SendAsync(readOnly, HttpMethod.Put, Base + own, Title(ownParty, ownContract, 10m)), HttpStatusCode.Forbidden)).Should().Be("forbidden");
        (await ReceivableAsync(own)).Amount.Should().Be(1000m);
    }

    /// <summary>Conta financeira ligada à chave do aplicativo no mapa (INT-13 CA 6b).</summary>
    private async Task<Guid> AccountKeyAsync(string clientId, HttpClient person, string key = "bank_main")
    {
        var bank = await BankIntegrationFixture.BankAccountAsync(person);
        await QueryAsync(db =>
        {
            db.PartnerAccountKeys.Add(new PartnerAccountKey { ClientId = clientId, AccountKey = key, BankAccountId = bank, UpdatedAt = DateTimeOffset.UtcNow });
            return db.SaveChangesAsync();
        });
        return bank;
    }

    [Fact]
    public async Task Titulo_ja_liquidado_nasce_baixado_na_conta_da_chave_entra_na_conciliacao_e_o_estorno_pede_aprovacao_e_2FA()
    {
        var clientId = NewId("tit");
        var (app, _) = await AppAsync(clientId);
        var (party, contract) = await PartyAndContractAsync(app);
        var person = await PersonAsync();
        var bank = await AccountKeyAsync(clientId, person);

        // CA 2: valor recebido diferente do título e chave sem conta no mapa: 422, nada gravado.
        var before = await QueryAsync(db => db.ReceivableSettlements.CountAsync());
        var receivablesBefore = await QueryAsync(db => db.Receivables.CountAsync());
        Code(await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + NewId("fat"), Title(party, contract, 1000m, settlement: Paid(999.99m))), HttpStatusCode.UnprocessableEntity))
            .Should().Be(PartnerReceivableValidation.SettlementAmountMismatchCode);
        Code(await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + NewId("fat"), Title(party, contract, 1000m, settlement: Paid(accountKey: "conta_sem_mapa"))),
            HttpStatusCode.UnprocessableEntity)).Should().Be(PartnerAccountMapService.UnknownAccountKeyCode, "a conta precisa ser a da accountKey no mapa");
        (await QueryAsync(db => db.Receivables.CountAsync())).Should().Be(receivablesBefore);

        // CA 1 e idempotência: a mesma chave devolve a mesma resposta; nada duplica.
        var id = NewId("fat");
        var key = Guid.NewGuid().ToString();
        var created = await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 1000m, settlement: Paid()), key), HttpStatusCode.Created);
        created.GetProperty("status").GetString().Should().Be("paid");
        created.GetProperty("paidAmount").GetDecimal().Should().Be(1000m);
        created.GetProperty("paidOn").GetString().Should().Be(Iso(Today));
        (await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 1000m, settlement: Paid()), key)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 1000m, settlement: Paid())), HttpStatusCode.OK))
            .GetProperty("result").GetString().Should().Be("unchanged", "reenvio igual com outra chave não baixa de novo");

        var receivable = await ReceivableAsync(id);
        receivable.Status.Should().Be(ReceivableStatus.Paid);
        var settlement = await QueryAsync(db => db.ReceivableSettlements.AsNoTracking().SingleAsync(s => s.ReceivableId == receivable.Id));
        settlement.Source.Should().Be(SettlementSource.PartnerApp, "origem da baixa \"Aplicativo\"");
        settlement.BankAccountId.Should().Be(bank);
        settlement.Date.Should().Be(Today);
        settlement.Total.Should().Be(1000m);
        (await QueryAsync(db => db.ReceivableSettlements.CountAsync())).Should().Be(before + 1);
        (await PartnerAsync(id)).SettlementMethod.Should().Be("pix");
        var entry = await QueryAsync(db => db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.Id == settlement.TransactionId));
        entry.Should().Match<FinancialTransaction>(t => t.BankAccountId == bank && t.Amount == 1000m && t.Type == TransactionType.Receipt && !t.Reconciled);
        (await QueryAsync(db => db.Notifications.CountAsync(n => n.Type == PartnerReceivableService.ChangeNotification && n.Link == "/app/financeiro/receber/" + receivable.Id
            && n.Title.Contains("informou o recebimento")))).Should().BeGreaterThan(0, "quem tem finance.edit é avisado");

        // CA 5: o lançamento aparece na conciliação da conta, do lado do sistema, para parear com o extrato.
        var reconciliation = await BodyAsync(await person.GetAsync($"/api/v1/finance/bank-accounts/{bank}/reconciliation?from={Iso(Today)}&to={Iso(Today)}"), HttpStatusCode.OK);
        reconciliation.GetProperty("systemOnly").EnumerateArray().Select(t => t.GetProperty("transaction").GetProperty("id").GetGuid()).Should().Contain(entry.Id);

        // CA 3: já baixado, outro recebimento: 409 receivable_not_editable.
        Code(await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 1000m, settlement: new { paidOn = Iso(Today), amount = 1000m, accountKey = "bank_main", method = "boleto" })),
            HttpStatusCode.Conflict)).Should().Be(PartnerReceivableService.NotEditableCode);

        // CA 4: o estorno pela rota comum é recusado; pela rota da baixa do banco, sem 2FA recente, 403; com finance.approve e 2FA, estorna.
        var path = $"/api/v1/finance/receivables/{receivable.Id}/settlements/{settlement.Id}";
        var version = (await BodyAsync(await person.GetAsync("/api/v1/finance/receivables/" + receivable.Id), HttpStatusCode.OK)).GetProperty("version").GetUInt32();
        Code(await BodyAsync(await person.PostAsJsonAsync(path + "/reverse", new { reason = "Cliente não pagou", version }), HttpStatusCode.Forbidden))
            .Should().Be(ReceivableService.BankSettlementRequiresApproval);
        var noOtp = await PersonAsync(recentTwoFactor: false);
        Code(await BodyAsync(await noOtp.PostAsJsonAsync(path + "/reverse-bank", new { reason = "Cliente não pagou", version }), HttpStatusCode.Forbidden)).Should().Be("two_factor_required");
        (await person.PostAsJsonAsync(path + "/reverse-bank", new { reason = "Cliente não pagou", version })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReceivableAsync(id)).Status.Should().Be(ReceivableStatus.Open, "o estorno reabre o título");
        (await QueryAsync(db => db.FinancialTransactions.CountAsync(t => t.ReversesTransactionId == entry.Id && t.Amount == -1000m))).Should().Be(1, "a saída igual entra na conta");
    }

    [Fact]
    public async Task Titulo_aberto_reenviado_com_settlement_e_baixado_cancela_o_boleto_e_respeita_o_aplicativo_e_os_periodos()
    {
        var clientId = NewId("tit");
        var (app, _) = await AppAsync(clientId);
        var (party, contract) = await PartyAndContractAsync(app);
        var person = await PersonAsync();
        var bank = await AccountKeyAsync(clientId, person);

        // Título aberto com boleto emitido (cobrança do ERP).
        var interClient = "tit-" + Guid.NewGuid().ToString("N")[..12];
        Inter.Account(interClient).ClientSecret = "segredo-titulo";
        var interAccount = await BankIntegrationFixture.BankAccountAsync(person);
        (await person.PutAsync($"{BankIntegrationFixture.Base}/{interAccount}", BankIntegrationFixture.Form(interClient, "segredo-titulo", TestInterCertificate.Create())))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var id = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m, collection: "erp"))).StatusCode.Should().Be(HttpStatusCode.Created);
        var receivable = await ReceivableAsync(id);
        var slip = await QueryAsync(db => db.BillingSlips.AsNoTracking().SingleAsync(s => s.ReceivableId == receivable.Id));
        await ProcessAsync(p => p.IssueAsync(slip.Id));

        // IDOR: o outro aplicativo não usa a chave de conta deste (o mapa é por aplicativo) e não enxerga o título.
        var (other, _) = await AppAsync(NewId("tit"));
        var (otherParty, otherContract) = await PartyAndContractAsync(other);
        Code(await BodyAsync(await SendAsync(other, HttpMethod.Put, Base + NewId("fat"), Title(otherParty, otherContract, 800m, settlement: Paid(800m))), HttpStatusCode.UnprocessableEntity))
            .Should().Be(PartnerAccountMapService.UnknownAccountKeyCode);
        (await SendAsync(other, HttpMethod.Put, Base + id, Title(party, contract, 800m, collection: "erp", settlement: Paid(800m)))).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity, "o cliente do outro aplicativo não existe para ele");
        (await ReceivableAsync(id)).Status.Should().Be(ReceivableStatus.Open);

        // Conciliação da conta fechada na data paga: 409 period_closed, nada baixado.
        await QueryAsync(db =>
        {
            db.BankReconciliationClosings.Add(new BankReconciliationClosing { BankAccountId = bank, UntilDate = Today, ClosedAt = DateTimeOffset.UtcNow });
            return db.SaveChangesAsync();
        });
        Code(await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m, collection: "erp", settlement: Paid(800m))), HttpStatusCode.Conflict))
            .Should().Be(PartnerReceivableService.PeriodClosedCode);
        (await ReceivableAsync(id)).PaidAmount.Should().Be(0m);
        await QueryAsync(db => db.BankReconciliationClosings.Where(c => c.BankAccountId == bank).ExecuteDeleteAsync());

        // CA 3: reenviado com settlement, o título aberto é baixado e o boleto emitido vai para o cancelamento no banco.
        var settled = await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m, collection: "erp", settlement: Paid(800m))), HttpStatusCode.OK);
        settled.GetProperty("result").GetString().Should().Be("updated");
        settled.GetProperty("status").GetString().Should().Be("paid");
        var cancelling = await QueryAsync(db => db.BillingSlips.AsNoTracking().SingleAsync(s => s.Id == slip.Id));
        cancelling.CancelPending.Should().BeTrue("o cliente já pagou por fora: o boleto é cancelado no banco");
        cancelling.CancelReason.Should().Be(BillingSlipCancelReason.SettledOtherMeans);
        var partner = await PartnerAsync(id);
        partner.ReissuePending.Should().BeFalse();
        partner.CollectionPending.Should().BeNull();
        (await QueryAsync(db => db.ReceivableSettlements.CountAsync(s => s.ReceivableId == receivable.Id && s.Source == SettlementSource.PartnerApp))).Should().Be(1);
    }
}
