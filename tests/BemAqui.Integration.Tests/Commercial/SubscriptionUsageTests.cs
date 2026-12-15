using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Agenda;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Application;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.ConnectedApps;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// REC-01g, integração (Testcontainers, Commercial e Finance reais, parceiros do catálogo com token gravado pelo hash): a assinatura antiga cobra igual
/// (regressão); o uso do aplicativo grava, substitui antes do título, gera o título com uma linha por item e depois responde 409; outro aplicativo recebe o
/// mesmo 404; itemCode fora da assinatura 422; Idempotency-Key; variação acima do limite não gera título e entra na pauta até a confirmação; e a corrida entre
/// o uso e a geração do título.
/// </summary>
public partial class SubscriptionUsageTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string HostA = "a.localhost";
    private const string ConectaSecret = "segredo-do-conecta";
    private const string Contracts = "/api/v1/integration/contracts/";
    private const string Parties = "/api/v1/integration/parties/";
    private const string Subscriptions = "/api/v1/integration/subscriptions/";
    private static readonly string[] AllScopes = ["parties.view", "parties.create", "parties.edit", "projects.view", "projects.register_external", "subscriptions.view", "subscriptions.edit"];

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    private static string Competence => SubscriptionUsageRules.FormatCompetence(SubscriptionUsageRules.MonthOf(Today));

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private WebApplicationFactory<Program> Factory => tenancy.Shared("assinatura-uso", b =>
    {
        b.UseSetting("Integrations:Conecta:StartUrl", "https://conecta.test/conectar");
        b.UseSetting("Integrations:Conecta:RedirectUris:0", "https://conecta.test/oauth/callback");
        b.UseSetting("Integrations:Conecta:ClientSecretHash", Sha(ConectaSecret));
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

    private async Task<T> RunAsync<TService, T>(Func<TService, Task<T>> run)
        where TService : notnull
    {
        await using var scope = await ScopeAsync();
        return await run(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private Task<int> BillAsync() => RunAsync<SubscriptionInvoiceService, int>(s => s.GenerateAsync());

    private async Task SetModulesAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(tenancy.TenantA.Id,
            [
                new ModuleReleaseChange(ModuleCatalog.PartnerAppsCode, true), new ModuleReleaseChange("parties", true), new ModuleReleaseChange("projects", true),
                new ModuleReleaseChange("subscriptions", true), new ModuleReleaseChange("finance", true),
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
        var (id, _) = await tenancy.SeedUserAsync(tenancy.TenantA, "uso" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var groupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
        db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        return id;
    }

    private async Task<HttpClient> AppAsync(string clientId, params string[] scopes)
    {
        await SetModulesAsync();
        await AddPartnerAsync(clientId);
        var grantor = await OwnerIdAsync();
        var token = AppClaims.AccessPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        await using var scope = await ScopeAsync();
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
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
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

    private async Task<string> RecurringItemAsync(string name)
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var unit = await db.Units.Where(u => u.Code == "UN").Select(u => u.Id).SingleAsync();
        var item = new Item { Type = ItemType.Service, Code = "USR-" + Guid.NewGuid().ToString("N")[..8], Name = name, UnitId = unit, IsRecurring = true, CreatedAt = DateTimeOffset.UtcNow };
        db.Items.Add(item);
        await db.SaveChangesAsync();
        return item.Code;
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private sealed record Setup(HttpClient App, string Subscription, string Admin, string Operator, Guid SubscriptionId, string Contract);

    /// <summary>
    /// Contrato do aplicativo com uma assinatura de dois itens (2 × R$ 49,90 + 5 × R$ 19,90 = R$ 199,30), início hoje e vencimento no dia 10: a competência do
    /// mês corrente já está na janela da cobrança. Revisão A1: por padrão com <c>billingByErp: true</c> (opt-in) e sem o piso de cobrança, para o título do mês
    /// não depender do dia em que o teste roda; <paramref name="billingByErp"/> falso não manda o campo (quem não informa).
    /// </summary>
    private async Task<Setup> SetupAsync(string prefix, decimal adminPrice = 49.90m, int adminQuantity = 2, decimal operatorPrice = 19.90m, int operatorQuantity = 5,
        bool billingByErp = true)
    {
        var app = await AppAsync(NewId(prefix));
        var party = NewId("cli");
        (await SendAsync(app, HttpMethod.Put, Parties + party, new { document = NewCnpj(), legalName = "Pagadora " + party + " Ltda" })).StatusCode.Should().Be(HttpStatusCode.Created);
        var admin = await RecurringItemAsync("Usuário administrativo");
        var @operator = await RecurringItemAsync("Usuário operacional");
        var subscription = NewId("ass");
        var contract = NewId("ctr");
        var body = new
        {
            partyExternalId = party, title = "Plano por usuário", startsOn = Iso(Today),
            subscriptions = new[]
            {
                new
                {
                    externalId = subscription, billingDay = 10, startsOn = Iso(Today),
                    items = new[] { new { itemCode = admin, unitPrice = adminPrice, quantity = adminQuantity }, new { itemCode = @operator, unitPrice = operatorPrice, quantity = operatorQuantity } },
                    billingByErp = billingByErp ? true : (bool?)null,
                },
            },
        };
        await BodyAsync(await SendAsync(app, HttpMethod.Put, Contracts + contract, body), HttpStatusCode.Created);
        var id = await QueryAsync(db => db.ContractSubscriptions.Where(s => s.ExternalId == subscription).Select(s => s.Id).SingleAsync());
        if (billingByErp)
        {
            await ClearFloorAsync(id);
        }

        return new Setup(app, subscription, admin, @operator, id, contract);
    }

    /// <summary>Tira o piso de cobrança (o primeiro mês cobrado), para o título do mês corrente não depender do dia em que o teste roda.</summary>
    private Task<int> ClearFloorAsync(Guid id) =>
        QueryAsync(db => db.ContractSubscriptions.Where(x => x.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.BillingStartCompetence, (DateOnly?)null)));

    private Task<(Guid ContractId, uint Version)> UsageVersionAsync(Guid subscriptionId, DateOnly competence) =>
        QueryAsync(async db =>
        {
            var u = await db.SubscriptionUsages.AsNoTracking().SingleAsync(x => x.SubscriptionId == subscriptionId && x.Competence == competence);
            return (u.ContractId, u.Version);
        });

    private static object Usage(string competence, params (string Code, int Quantity)[] items) =>
        new { competence, items = items.Select(i => new { itemCode = i.Code, quantity = i.Quantity }).ToArray() };

    private static Task<HttpResponseMessage> PostUsageAsync(Setup s, object body, bool withKey = true) =>
        SendAsync(s.App, HttpMethod.Post, Subscriptions + s.Subscription + "/usage", body, withKey);

    private Task<List<(decimal Amount, string Description, List<(decimal Quantity, decimal UnitPrice, decimal Amount)> Lines)>> TitlesAsync(Guid subscriptionId) =>
        QueryAsync(async db =>
        {
            var invoices = await db.SubscriptionInvoices.AsNoTracking().Where(i => i.SubscriptionId == subscriptionId && i.ReceivableId != null).OrderBy(i => i.Competence).ToListAsync();
            var result = new List<(decimal, string, List<(decimal, decimal, decimal)>)>();
            foreach (var invoice in invoices)
            {
                var receivable = await db.Receivables.AsNoTracking().SingleAsync(r => r.Id == invoice.ReceivableId);
                var lines = await db.SubscriptionInvoiceLines.AsNoTracking().Where(l => l.InvoiceId == invoice.Id).OrderBy(l => l.Position)
                    .Select(l => new { l.Quantity, l.UnitPrice, l.Amount }).ToListAsync();
                result.Add((receivable.Amount, receivable.Description, lines.Select(l => (l.Quantity, l.UnitPrice, l.Amount)).ToList()));
            }

            return result;
        });

    [Fact]
    public async Task Assinatura_antiga_cobra_igual_um_item_quantidade_1_e_titulo_sem_linhas()
    {
        var seed = await SetupAsync("antiga");
        var partyId = await QueryAsync(db => db.ContractSubscriptions.Where(x => x.Id == seed.SubscriptionId).Select(x => x.PartyId).SingleAsync());
        var (contractId, subscriptionId) = await QueryAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var quote = new Quote { Number = "ORC-G-" + Guid.NewGuid().ToString("N")[..8], PartyId = partyId, Status = QuoteStatus.Approved, TotalPrice = 6_000m, CreatedAt = now };
            var contract = new Contract
            {
                Number = "CTR-G-" + Guid.NewGuid().ToString("N")[..8], QuoteId = quote.Id, PartyId = partyId, SignedAt = Today, TotalValue = 6_000m, RevenueAccountId = Guid.CreateVersion7(),
                CreatedAt = now,
            };
            var subscription = ContractSubscription.From(contract.Id, partyId, null, null, "Suporte mensal", SubscriptionTerms.Defaults(500m, 10), now);
            subscription.Activate(Today);
            // O que a migration faz com a assinatura antiga (e a aprovação faz com a nova de quantidade 1): um item, quantidade 1, preço = mensalidade.
            var item = new SubscriptionItem { SubscriptionId = subscription.Id, Description = "Suporte mensal", UnitPrice = 500m, Quantity = 1m, Position = 1, CreatedAt = now };
            db.AddRange(quote, contract, subscription, item);
            await db.SaveChangesAsync();
            return (contract.Id, subscription.Id);
        });

        await BillAsync();
        var titles = await TitlesAsync(subscriptionId);
        titles.Should().ContainSingle("a competência do mês, título único");
        titles[0].Amount.Should().Be(500m, "mesmo valor");
        titles[0].Description.Should().Contain("Suporte mensal", "mesma descrição de antes (SubscriptionSchedule.Description)");
        titles[0].Lines.Should().BeEmpty("a assinatura que não é por uso não ganha linha: o título fica igual ao de antes");

        var view = await RunAsync<ContractSubscriptionService, ContractSubscriptionView>(async s => (await s.GetAsync(contractId, subscriptionId)).Value!);
        view.ByUsage.Should().BeFalse();
        view.Items.Should().ContainSingle().Which.Should().Match<SubscriptionItemView>(i => i.Quantity == 1m && i.UnitPrice == 500m && i.Amount == 500m);
        var manual = await RunAsync<SubscriptionUsageService, BemAqui.SharedKernel.Result<UsageActionResult>>(s =>
            s.ReportManuallyAsync(contractId, subscriptionId, Competence, new ManualUsageInput([new ManualUsageItemInput(view.Items[0].Id, 3m)])));
        manual.Error!.Code.Should().Be(SubscriptionUsageService.NotByUsageCode, "a quantidade da assinatura do orçamento muda por troca de plano");
    }

    [Fact]
    public async Task Uso_do_aplicativo_substitui_antes_do_titulo_gera_uma_linha_por_item_e_depois_responde_409()
    {
        var s = await SetupAsync("uso");
        var other = await RecurringItemAsync("Fora da assinatura");

        (await BodyAsync(await PostUsageAsync(s, Usage(Competence, (s.Admin, 3)), withKey: false), HttpStatusCode.BadRequest))
            .GetProperty("code").GetString().Should().Be("idempotency_key_required");
        var outside = await BodyAsync(await PostUsageAsync(s, Usage(Competence, (other, 3))), HttpStatusCode.UnprocessableEntity);
        outside.GetProperty("errors").EnumerateObject().Select(f => f.Name).Should().Contain("items[0].itemCode", "CA 2: itemCode fora da assinatura");
        var unknown = await BodyAsync(await PostUsageAsync(s, Usage(Competence, ("NAO-EXISTE", 3))), HttpStatusCode.UnprocessableEntity);
        unknown.GetProperty("errors").EnumerateObject().Select(f => f.Name).Should().Contain("items[0].itemCode", "inexistente responde igual");
        (await BodyAsync(await PostUsageAsync(s, Usage("2027-13", (s.Admin, 3))), HttpStatusCode.UnprocessableEntity))
            .GetProperty("errors").TryGetProperty("competence", out _).Should().BeTrue("competência é AAAA-MM");

        // 2 → 3 administrativos: R$ 199,30 → R$ 249,20 (25%, dentro do limite de 30%).
        var first = await BodyAsync(await PostUsageAsync(s, Usage(Competence, (s.Admin, 3))), HttpStatusCode.OK);
        first.GetProperty("status").GetString().Should().Be("reported");
        first.GetProperty("amount").GetDecimal().Should().Be(249.20m);
        // Reenvio antes do título substitui (CA 2): 2 administrativos e 6 operacionais = R$ 219,20.
        var again = await BodyAsync(await PostUsageAsync(s, Usage(Competence, (s.Admin, 2), (s.Operator, 6))), HttpStatusCode.OK);
        again.GetProperty("amount").GetDecimal().Should().Be(219.20m);
        (await QueryAsync(db => db.SubscriptionUsages.CountAsync(u => u.SubscriptionId == s.SubscriptionId))).Should().Be(1, "um uso por competência");

        await BillAsync();
        var titles = await TitlesAsync(s.SubscriptionId);
        titles.Should().ContainSingle("título único por assinatura e mês (CA 2b)");
        titles[0].Amount.Should().Be(219.20m, "CA 4: a quantidade informada");
        titles[0].Lines.Should().Equal([(2m, 49.90m, 99.80m), (6m, 19.90m, 119.40m)], "uma linha por item, somando o título");

        var billed = await BodyAsync(await PostUsageAsync(s, Usage(Competence, (s.Admin, 9))), HttpStatusCode.Conflict);
        billed.GetProperty("code").GetString().Should().Be("usage_period_billed", "CA 3");

        var read = await BodyAsync(await s.App.GetAsync(Subscriptions + s.Subscription), HttpStatusCode.OK);
        read.GetProperty("items").GetArrayLength().Should().Be(2);
        var usage = read.GetProperty("usage").EnumerateArray().Single(u => u.GetProperty("competence").GetString() == Competence);
        usage.GetProperty("billed").GetBoolean().Should().BeTrue();
        read.TryGetProperty("id", out _).Should().BeFalse("o aplicativo nunca recebe o id do ERP");
    }

    [Fact]
    public async Task Assinatura_de_outro_aplicativo_responde_o_mesmo_404()
    {
        var s = await SetupAsync("dono");
        var intruder = await AppAsync(NewId("outro"));

        var foreign = await SendAsync(intruder, HttpMethod.Post, Subscriptions + s.Subscription + "/usage", Usage(Competence, (s.Admin, 3)));
        var missing = await SendAsync(intruder, HttpMethod.Post, Subscriptions + NewId("nada") + "/usage", Usage(Competence, (s.Admin, 3)));
        var foreignBody = await BodyAsync(foreign, HttpStatusCode.NotFound);
        var missingBody = await BodyAsync(missing, HttpStatusCode.NotFound);
        foreignBody.GetProperty("code").GetString().Should().Be(missingBody.GetProperty("code").GetString(), "o mesmo 404, sem oráculo");
        foreignBody.GetProperty("detail").GetString().Should().Be(missingBody.GetProperty("detail").GetString());
        (await intruder.GetAsync(Subscriptions + s.Subscription)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await s.App.GetAsync(Subscriptions + "52998224725")).StatusCode.Should().Be(HttpStatusCode.NotFound, "externalId que é CPF nem é procurado");
        (await QueryAsync(db => db.SubscriptionUsages.CountAsync(u => u.SubscriptionId == s.SubscriptionId))).Should().Be(0, "nada gravado pelo outro aplicativo");
    }

    [Fact]
    public async Task Sem_escopo_de_assinatura_o_aplicativo_recebe_403()
    {
        var s = await SetupAsync("escopo");
        var readOnly = await AppAsync(NewId("leitor"), "parties.view", "subscriptions.view");
        (await SendAsync(readOnly, HttpMethod.Post, Subscriptions + s.Subscription + "/usage", Usage(Competence, (s.Admin, 3)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Variacao_acima_do_limite_nao_gera_titulo_entra_na_pauta_e_sai_depois_da_confirmacao()
    {
        // 10 × R$ 10,00 + 1 × R$ 1,00 = R$ 101,00 → 20 administrativos = R$ 201,00: 99% de variação.
        var s = await SetupAsync("limite", adminPrice: 10m, adminQuantity: 10, operatorPrice: 1m, operatorQuantity: 1);
        var pending = await BodyAsync(await PostUsageAsync(s, Usage(Competence, (s.Admin, 20))), HttpStatusCode.OK);
        pending.GetProperty("status").GetString().Should().Be("pending_confirmation", "CA 5");

        await BillAsync();
        (await TitlesAsync(s.SubscriptionId)).Should().BeEmpty("variação acima do limite não gera título sozinha");

        await using (var scope = await ScopeAsync())
        {
            var source = scope.ServiceProvider.GetServices<IAgendaSource>().OfType<SubscriptionsAgendaSource>().Single();
            var request = new AgendaRequest(Guid.CreateVersion7(), new EffectivePermissions(new HashSet<string>(["subscriptions.approve"]), true),
                new HashSet<string>([SubscriptionsAgendaSource.UsagePending]), Today);
            var items = await source.ItemsAsync(request);
            items.Should().ContainSingle(i => i.Category == SubscriptionsAgendaSource.UsagePending && i.Action == "Confirmar quantidade");
            source.Categories.Single(c => c.Code == SubscriptionsAgendaSource.UsagePending).Permission.Should().Be("subscriptions.approve");
        }

        var (contractId, version) = await QueryAsync(async db =>
        {
            var u = await db.SubscriptionUsages.AsNoTracking().SingleAsync(x => x.SubscriptionId == s.SubscriptionId);
            return (u.ContractId, u.Version);
        });
        var stale = await RunAsync<SubscriptionUsageService, BemAqui.SharedKernel.Result<UsageActionResult>>(x =>
            x.ConfirmAsync(contractId, s.SubscriptionId, Competence, new ConfirmUsageInput(version + 1)));
        stale.Error!.Code.Should().Be("concurrency_conflict");
        var confirmed = await RunAsync<SubscriptionUsageService, BemAqui.SharedKernel.Result<UsageActionResult>>(x =>
            x.ConfirmAsync(contractId, s.SubscriptionId, Competence, new ConfirmUsageInput(version)));
        confirmed.IsSuccess.Should().BeTrue(confirmed.Error?.Message);
        confirmed.Value!.Usage.Status.Should().Be(UsageStatus.Confirmed);

        await BillAsync();
        var titles = await TitlesAsync(s.SubscriptionId);
        titles.Should().ContainSingle().Which.Amount.Should().Be(201m, "confirmada, a quantidade informada vale");
    }

    [Fact]
    public async Task Corrida_entre_o_uso_e_a_geracao_do_titulo_nunca_cobra_valor_diferente_do_gravado()
    {
        for (var round = 0; round < 3; round++)
        {
            var s = await SetupAsync("corrida" + round);
            // 2 → 3 administrativos (25%): dentro do limite, gera título se ganhar a corrida.
            var usage = PostUsageAsync(s, Usage(Competence, (s.Admin, 3)));
            var bill = BillAsync();
            await Task.WhenAll(usage, bill);
            var response = await usage;
            await BillAsync();
            var titles = await TitlesAsync(s.SubscriptionId);
            titles.Should().ContainSingle("um título só, quem quer que ganhe");
            if (response.StatusCode == HttpStatusCode.OK)
            {
                titles[0].Amount.Should().Be(249.20m, "o uso gravado antes do título vale no título");
            }
            else
            {
                (await BodyAsync(response, HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("usage_period_billed");
                titles[0].Amount.Should().Be(199.30m, "o título saiu antes: o uso foi recusado e nada mudou");
            }
        }
    }
}
