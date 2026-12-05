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
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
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
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// INT-07b: contrato externo pela API dos aplicativos parceiros (<c>PUT/GET /api/v1/integration/contracts/{externalId}</c>, contrato <c>partner-finance-v1</c>), com parceiros
/// do catálogo de verdade e token gravado pelo hash. Cada teste prova um grupo de critérios: criar sem orçamento (CA 1), acordo novo sem contrato novo (CA 0), cliente
/// desconhecido (CA 5), assinatura (CA 3), encerrar (CA 4), isolamento entre aplicativos, escopo, externalId que é CPF e travas do ERP (CA 7).
/// </summary>
public class PartnerContractTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string HostA = "a.localhost";
    private const string ConectaSecret = "segredo-do-conecta";
    private const string Contracts = "/api/v1/integration/contracts/";
    private const string Parties = "/api/v1/integration/parties/";
    private static readonly string[] AllScopes = ["parties.view", "parties.create", "parties.edit", "projects.view", "projects.register_external"];

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private WebApplicationFactory<Program> Factory => tenancy.Shared("parceiros-contratos", b =>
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

    private async Task SetModulesAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(tenancy.TenantA.Id,
            [new ModuleReleaseChange(ModuleCatalog.PartnerAppsCode, true), new ModuleReleaseChange("parties", true), new ModuleReleaseChange("projects", true)], null, null)).IsSuccess.Should().BeTrue();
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
        var (id, _) = await tenancy.SeedUserAsync(tenancy.TenantA, "ctr" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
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

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string url, object body, bool withKey = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(body) };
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

    /// <summary>Cliente enviado pelo aplicativo (INT-07a); devolve o <c>externalId</c> dele.</summary>
    private static async Task<string> PartyAsync(HttpClient app)
    {
        var id = NewId("cli");
        (await PutAsync(app, Parties + id, new { document = NewCnpj(), legalName = "Pagadora " + id + " Ltda" })).StatusCode.Should().Be(HttpStatusCode.Created);
        return id;
    }

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static object Body(string party, string title = "Contrato do cliente", object? agreement = null, object? subscriptions = null, string? status = null) => new
    {
        partyExternalId = party, title, startsOn = Iso(Today.AddDays(-30)), category = "marketplace", agreement, subscriptions, status,
    };

    private async Task<string> RecurringItemAsync()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var unit = await db.Units.Where(u => u.Code == "UN").Select(u => u.Id).SingleAsync();
        var item = new Item { Type = ItemType.Service, Code = "LIC-" + Guid.NewGuid().ToString("N")[..8], Name = "Licença por usuário", UnitId = unit, IsRecurring = true, CreatedAt = DateTimeOffset.UtcNow };
        db.Items.Add(item);
        await db.SaveChangesAsync();
        return item.Code;
    }

    [Fact]
    public async Task Cria_contrato_e_projeto_de_servico_sem_orcamento_sem_orcado_e_sem_marco_e_le_pelo_externalId()
    {
        var app = await AppAsync(NewId("cria"));
        var party = await PartyAsync(app);
        var id = NewId("ctr");

        var created = await BodyAsync(await PutAsync(app, Contracts + id, Body(party)), HttpStatusCode.Created);
        created.GetProperty("outcome").GetString().Should().Be("created", "CA 1");
        created.GetProperty("status").GetString().Should().Be("active");
        created.GetProperty("partyExternalId").GetString().Should().Be(party);
        created.GetProperty("number").GetString().Should().StartWith("CTR");
        created.TryGetProperty("id", out _).Should().BeFalse("o aplicativo nunca recebe o id do ERP");

        var read = await BodyAsync(await app.GetAsync(Contracts + id), HttpStatusCode.OK);
        read.TryGetProperty("outcome", out _).Should().BeFalse("o GET não traz o resultado do PUT");
        read.GetProperty("title").GetString().Should().Be("Contrato do cliente");

        var (contract, project, milestones, budgets, count) = await QueryAsync(async db =>
        {
            var link = await db.ContractExternalRefs.SingleAsync(r => r.ExternalId == id);
            var c = await db.Contracts.SingleAsync(x => x.Id == link.ContractId);
            var p = await db.Projects.SingleAsync(x => x.ContractId == c.Id);
            return (c, p, await db.ContractMilestones.CountAsync(m => m.ContractId == c.Id), await db.ProjectBudgets.CountAsync(b => b.ProjectId == p.Id), await db.Contracts.CountAsync(x => x.PartyId == c.PartyId));
        });
        contract.QuoteId.Should().BeNull("sem orçamento");
        contract.ExternalOrigin.Should().StartWith("Aplicativo ");
        contract.Status.Should().Be(ContractStatus.Active);
        project.ExecutionKind.Should().Be(ExecutionKind.Service);
        project.Name.Should().Be("Contrato do cliente");
        (milestones, budgets, count).Should().Be((0, 0, 1), "sem marco, sem orçado");
    }

    [Fact]
    public async Task Acordo_novo_no_mesmo_externalId_atualiza_o_atributo_e_guarda_o_historico_sem_contrato_nem_projeto_novo()
    {
        var app = await AppAsync(NewId("acordo"));
        var party = await PartyAsync(app);
        var id = NewId("ctr");
        (await PutAsync(app, Contracts + id, Body(party, agreement: new { reference = "acordo-1", startsOn = Iso(Today.AddDays(-30)) }))).StatusCode.Should().Be(HttpStatusCode.Created);

        var again = await BodyAsync(await PutAsync(app, Contracts + id, Body(party, agreement: new { reference = "acordo-2", startsOn = Iso(Today) })), HttpStatusCode.OK);
        again.GetProperty("outcome").GetString().Should().Be("updated", "CA 0");
        again.GetProperty("agreement").GetProperty("reference").GetString().Should().Be("acordo-2");
        again.GetProperty("agreementHistory").EnumerateArray().Select(a => a.GetProperty("reference").GetString()).Should().Equal("acordo-2", "acordo-1");

        (await QueryAsync(async db =>
        {
            var link = await db.ContractExternalRefs.SingleAsync(r => r.ExternalId == id);
            return (await db.Contracts.CountAsync(c => c.Id == link.ContractId), await db.Projects.CountAsync(p => p.ContractId == link.ContractId),
                await db.ContractExternalAgreements.CountAsync(a => a.RefId == link.Id), await db.ContractExternalAgreements.CountAsync(a => a.RefId == link.Id && a.SupersededAt == null));
        })).Should().Be((1, 1, 2, 1), "um contrato, um projeto, dois acordos e só um vigente");

        var sameAgain = await BodyAsync(await PutAsync(app, Contracts + id, Body(party, agreement: new { reference = "acordo-2", startsOn = Iso(Today) })), HttpStatusCode.OK);
        sameAgain.GetProperty("agreementHistory").GetArrayLength().Should().Be(2, "o mesmo acordo reenviado não grava nada");
    }

    [Fact]
    public async Task Cliente_desconhecido_ou_de_outro_aplicativo_responde_422_em_partyExternalId_e_outro_externalId_do_mesmo_cliente_responde_409()
    {
        var one = await AppAsync(NewId("um"));
        var two = await AppAsync(NewId("dois"));
        var party = await PartyAsync(one);

        var unknown = await BodyAsync(await PutAsync(one, Contracts + NewId("c"), Body("nao-enviado")), HttpStatusCode.UnprocessableEntity);
        unknown.GetProperty("code").GetString().Should().Be("validation", "CA 5");
        unknown.GetProperty("fields").TryGetProperty("partyExternalId", out _).Should().BeTrue();
        var other = await BodyAsync(await PutAsync(two, Contracts + NewId("c"), Body(party)), HttpStatusCode.UnprocessableEntity);
        other.GetProperty("fields").TryGetProperty("partyExternalId", out _).Should().BeTrue("o cliente do outro aplicativo responde igual ao inexistente");

        (await PutAsync(one, Contracts + NewId("c"), Body(party))).StatusCode.Should().Be(HttpStatusCode.Created);
        var duplicate = await BodyAsync(await PutAsync(one, Contracts + NewId("c"), Body(party)), HttpStatusCode.Conflict);
        duplicate.GetProperty("code").GetString().Should().Be("contract_exists_for_party", "um contrato por cliente pagador (CA 0)");
    }

    [Fact]
    public async Task Contrato_de_outro_aplicativo_responde_404_e_o_externalId_do_outro_cria_o_proprio()
    {
        var one = await AppAsync(NewId("iso1"));
        var two = await AppAsync(NewId("iso2"));
        var partyOne = await PartyAsync(one);
        var partyTwo = await PartyAsync(two);
        var shared = NewId("ctr");
        (await PutAsync(one, Contracts + shared, Body(partyOne, "Do primeiro"))).StatusCode.Should().Be(HttpStatusCode.Created);

        (await two.GetAsync(Contracts + shared)).StatusCode.Should().Be(HttpStatusCode.NotFound, "404 uniforme: nem sinal de que o externalId existe");
        (await two.GetAsync(Contracts + NewId("nunca"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var mine = await BodyAsync(await PutAsync(two, Contracts + shared, Body(partyTwo, "Do segundo")), HttpStatusCode.Created);
        mine.GetProperty("title").GetString().Should().Be("Do segundo");
        (await BodyAsync(await one.GetAsync(Contracts + shared), HttpStatusCode.OK)).GetProperty("title").GetString().Should().Be("Do primeiro", "o outro aplicativo não alterou o contrato do primeiro");
    }

    [Fact]
    public async Task Escopo_idempotency_key_e_externalId_que_e_documento()
    {
        var reader = await AppAsync(NewId("leitor"), "parties.view", "parties.create", "projects.view");
        var party = await PartyAsync(reader);
        var denied = await PutAsync(reader, Contracts + NewId("c"), Body(party));
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden, "sem projects.register_external");
        (await denied.Content.ReadAsStringAsync()).Should().Contain("insufficient_scope");

        var app = await AppAsync(NewId("escopo"));
        var mine = await PartyAsync(app);
        var noKey = await BodyAsync(await PutAsync(app, Contracts + NewId("c"), Body(mine), withKey: false), HttpStatusCode.BadRequest);
        noKey.GetProperty("code").GetString().Should().Be("idempotency_key_required");
        foreach (var bad in new[] { "52998224725", "529.982.247-25", NewCnpj() })
        {
            var rejected = await BodyAsync(await PutAsync(app, Contracts + Uri.EscapeDataString(bad), Body(mine)), HttpStatusCode.UnprocessableEntity);
            rejected.GetProperty("code").GetString().Should().Be("validation", "o externalId nunca é CPF nem CNPJ");
        }

        (await app.GetAsync(Contracts + "52998224725")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Assinatura_cria_uma_linha_por_item_recorrente_e_itemCode_desconhecido_responde_422_igual()
    {
        var app = await AppAsync(NewId("assina"));
        var party = await PartyAsync(app);
        var code = await RecurringItemAsync();
        var subscription = new { externalId = "lic-1", billingDay = 10, items = new[] { new { itemCode = code, unitPrice = 49.90m, quantity = 3 } } };

        var unknown = await BodyAsync(await PutAsync(app, Contracts + NewId("c"),
            Body(party, subscriptions: new[] { new { externalId = "lic-1", billingDay = 10, items = new[] { new { itemCode = "NAO-EXISTE", unitPrice = 10m, quantity = 1 } } } })), HttpStatusCode.UnprocessableEntity);
        unknown.GetProperty("fields").EnumerateObject().Select(f => f.Name).Should().Contain("subscriptions[0].items[0].itemCode", "CA 3");

        var id = NewId("ctr");
        var created = await BodyAsync(await PutAsync(app, Contracts + id, Body(party, subscriptions: new[] { subscription })), HttpStatusCode.Created);
        var view = created.GetProperty("subscriptions")[0];
        view.GetProperty("externalId").GetString().Should().Be("lic-1");
        view.GetProperty("billingDay").GetInt32().Should().Be(10);
        view.GetProperty("status").GetString().Should().Be("active", "o início já passou");
        view.GetProperty("items")[0].GetProperty("itemCode").GetString().Should().Be(code);
        view.GetProperty("items")[0].GetProperty("unitPrice").GetDecimal().Should().Be(49.90m);

        var row = await QueryAsync(async db =>
        {
            var link = await db.ContractExternalRefs.SingleAsync(r => r.ExternalId == id);
            return await db.ContractSubscriptions.SingleAsync(s => s.ContractId == link.ContractId && s.ExternalId == "lic-1");
        });
        row.MonthlyAmount.Should().Be(149.70m);
        row.StartMode.Should().Be(SubscriptionStartMode.Date);

        (await PutAsync(app, Contracts + id, Body(party, subscriptions: new[] { subscription }))).StatusCode.Should().Be(HttpStatusCode.OK, "reenviar igual não muda nada");
        var changed = await BodyAsync(await PutAsync(app, Contracts + id,
            Body(party, subscriptions: new[] { new { externalId = "lic-1", billingDay = 10, items = new[] { new { itemCode = code, unitPrice = 60m, quantity = 3 } } } })), HttpStatusCode.Conflict);
        changed.GetProperty("code").GetString().Should().Be("field_change_requires_backoffice");
    }

    [Fact]
    public async Task Encerrar_sem_titulo_em_aberto_conclui_e_com_titulo_em_aberto_responde_409()
    {
        var app = await AppAsync(NewId("fim"));
        var (open, clean) = (await PartyAsync(app), await PartyAsync(app));
        var (openId, cleanId) = (NewId("ctr"), NewId("ctr"));
        (await PutAsync(app, Contracts + openId, Body(open))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await PutAsync(app, Contracts + cleanId, Body(clean))).StatusCode.Should().Be(HttpStatusCode.Created);

        var projectId = await QueryAsync(async db =>
        {
            var link = await db.ContractExternalRefs.SingleAsync(r => r.ExternalId == openId);
            var project = await db.Projects.SingleAsync(p => p.ContractId == link.ContractId);
            var account = await db.Accounts.Where(a => a.Code == "1.1").Select(a => a.Id).SingleAsync();
            db.Add(new Receivable
            {
                Number = "I7B-" + Guid.NewGuid().ToString("N")[..10], PartyId = project.PartyId, AccountId = account, ProjectId = project.Id, ContractId = link.ContractId, Description = "Título do teste",
                Amount = 100m, IssueDate = Today, DueDate = Today.AddDays(10), Status = ReceivableStatus.Open, Origin = DocumentOrigin.Manual, CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
            return project.Id;
        });

        var blocked = await BodyAsync(await PutAsync(app, Contracts + openId, Body(open, status: "ended")), HttpStatusCode.Conflict);
        blocked.GetProperty("code").GetString().Should().Be("contract_has_open_receivables", "CA 4");
        (await BodyAsync(await app.GetAsync(Contracts + openId), HttpStatusCode.OK)).GetProperty("status").GetString().Should().Be("active");

        var ended = await BodyAsync(await PutAsync(app, Contracts + cleanId, Body(clean, status: "ended")), HttpStatusCode.OK);
        ended.GetProperty("status").GetString().Should().Be("ended");
        (await QueryAsync(async db =>
        {
            var link = await db.ContractExternalRefs.SingleAsync(r => r.ExternalId == cleanId);
            return ((await db.Contracts.SingleAsync(c => c.Id == link.ContractId)).Status, (await db.Projects.SingleAsync(p => p.ContractId == link.ContractId)).Status);
        })).Should().Be((ContractStatus.Completed, ProjectStatus.Closed));
        (await PutAsync(app, Contracts + cleanId, Body(clean, status: "ended"))).StatusCode.Should().Be(HttpStatusCode.OK, "reenviar ended é idempotente");
        var reopen = await BodyAsync(await PutAsync(app, Contracts + cleanId, Body(clean)), HttpStatusCode.Conflict);
        reopen.GetProperty("code").GetString().Should().Be("contract_not_active", "o contrato encerrado não reabre pela API");
        projectId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Cliente_e_inicio_nao_mudam_pela_API_e_o_ERP_trava_titulo_e_aditivo_do_contrato_externo()
    {
        var app = await AppAsync(NewId("trava"));
        var party = await PartyAsync(app);
        var id = NewId("ctr");
        (await PutAsync(app, Contracts + id, Body(party))).StatusCode.Should().Be(HttpStatusCode.Created);
        var otherParty = await PartyAsync(app);
        var swap = await BodyAsync(await PutAsync(app, Contracts + id, Body(otherParty)), HttpStatusCode.Conflict);
        swap.GetProperty("code").GetString().Should().Be("field_change_requires_backoffice");

        var retitled = await BodyAsync(await PutAsync(app, Contracts + id, Body(party, "Título novo do aplicativo")), HttpStatusCode.OK);
        retitled.GetProperty("title").GetString().Should().Be("Título novo do aplicativo", "o aplicativo muda o título");

        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var link = await db.ContractExternalRefs.SingleAsync(r => r.ExternalId == id);
        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.ContractId == link.ContractId);
        var edit = await scope.ServiceProvider.GetRequiredService<ProjectService>().UpdateAsync(project.Id, new ProjectUpdateInput("Título digitado no ERP", null, null, project.Version));
        edit.IsFailure.Should().BeTrue("CA 7: o título é só leitura no ERP");
        edit.Error!.Code.Should().Be("external_contract_read_only");
        var amendment = await scope.ServiceProvider.GetRequiredService<AmendmentService>()
            .CreateAsync(link.ContractId, new AmendmentInput("Mudar o contrato", 0m, 0, null, null, null, null));
        amendment.IsFailure.Should().BeTrue("contrato externo não recebe aditivo");
    }

    [Fact]
    public async Task ERP_nao_suspende_nem_propoe_troca_em_assinatura_externa_e_encerrar_com_assinatura_nova_responde_422()
    {
        var app = await AppAsync(NewId("assext"));
        var party = await PartyAsync(app);
        var code = await RecurringItemAsync();
        var id = NewId("ctr");
        var subscription = new { externalId = "lic-1", billingDay = 10, items = new[] { new { itemCode = code, unitPrice = 20m, quantity = 1 } } };
        (await PutAsync(app, Contracts + id, Body(party, subscriptions: new[] { subscription }))).StatusCode.Should().Be(HttpStatusCode.Created);

        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            var link = await db.ContractExternalRefs.SingleAsync(r => r.ExternalId == id);
            var s = await db.ContractSubscriptions.AsNoTracking().SingleAsync(x => x.ContractId == link.ContractId && x.ExternalId == "lic-1");
            var lifecycle = scope.ServiceProvider.GetRequiredService<SubscriptionLifecycleService>();
            var suspend = await lifecycle.SuspendAsync(link.ContractId, s.Id, new SuspendSubscriptionInput("Teste de suspensão", s.Version));
            suspend.IsFailure.Should().BeTrue();
            suspend.Error!.Code.Should().Be("external_contract_read_only");
            var change = await lifecycle.ProposeChangeAsync(link.ContractId, s.Id, new PlanChangeInput(null, 30m, null, false, true, null, false, "Teste de troca", s.Version));
            change.IsFailure.Should().BeTrue();
            change.Error!.Code.Should().Be("external_contract_read_only");
        }

        var ending = await BodyAsync(await PutAsync(app, Contracts + id,
            Body(party, status: "ended", subscriptions: new object[] { subscription, new { externalId = "lic-2", billingDay = 10, items = new[] { new { itemCode = code, unitPrice = 5m, quantity = 1 } } } })),
            HttpStatusCode.UnprocessableEntity);
        ending.GetProperty("fields").EnumerateObject().Select(f => f.Name).Should().Contain("subscriptions");
        (await QueryAsync(db => db.ContractSubscriptions.CountAsync(x => x.ExternalId == "lic-2"))).Should().Be(0, "nada foi gravado");
    }
}
