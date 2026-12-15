using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.ConnectedApps;
using BemAqui.Identity.Application.Shopfloor;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Integration.Tests.Webhooks;
using BemAqui.Platform.Application.Modules;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Identity;

/// <summary>
/// INT-06a-1: todo ponto que tratava o Conecta como fixo passa a ler a definição do aplicativo (<c>IAppDefinitions</c>). Os testes acrescentam, só aqui,
/// três definições falsas (outro <c>client_id</c>, módulo, URL e contrato) ao lado do Conecta e provam, ponto a ponto, que o valor vem da definição:
/// <c>alfa</c> (aplicativo comum), <c>beta</c> (primeira parte) e <c>gama</c> (sem contrato). Sem catálogo (INT-06a-2).
/// </summary>
public class AppDefinitionTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string HostA = "a.localhost";
    private const string AppModule = "assets";
    private const string ConectaStart = "https://conecta.test/conectar";

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static AppDefinition Fake(string id, string name, bool firstParty, params string[] contracts) => new()
    {
        ClientId = id,
        Name = name,
        IsFirstParty = firstParty,
        Status = AppStatus.Homologated,
        RequiredModule = AppModule,
        Contracts = new HashSet<string>(contracts, StringComparer.Ordinal),
        AllowedScopes = ["catalog.view", "parties.view", "finance.view"],
        RedirectUris = ["https://" + id + ".test/cb"],
        StartUrl = "https://" + id + ".test/iniciar",
        RequiresPairing = false,
        WebhookUrl = "https://" + id + ".test/avisos",
        WebhookAllowedHosts = [id + ".test"],
        DefaultEventTypes = ["billing_slip.issued"],
        SecretHashes = [new AppSecretHash(Sha(id + "-segredo"))],
        Notifications = AppNotificationTexts.For(id + "-aviso", name),
        SettingsPath = "/app/" + id,
    };

    private static readonly AppDefinition[] Fakes =
    [
        Fake("alfa", "Alfa", false, AppContracts.IntegrationV1),
        Fake("beta", "Beta", true, AppContracts.IntegrationV1),
        Fake("gama", "Gama", false),
    ];

    private sealed class TestAppDefinitions(IAppDefinitions inner, IReadOnlyList<AppDefinition> extra) : IAppDefinitions
    {
        public AppDefinition Conecta => inner.Conecta;

        public IReadOnlyList<AppDefinition> All => [inner.Conecta, .. extra];

        public AppDefinition? Find(string? clientId) => inner.Find(clientId) ?? extra.FirstOrDefault(d => string.Equals(d.ClientId, clientId, StringComparison.Ordinal));
    }

    private sealed class WarningCapture : ILogger<AppTokenAuthenticator>
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> messages = new();

        public IEnumerable<string> Messages => messages.ToArray();


        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                messages.Enqueue(formatter(state, exception));
            }
        }

    }

    private WebApplicationFactory<Program> Factory => tenancy.Shared("definicoes", b =>
    {
        b.UseSetting("Integrations:Conecta:StartUrl", ConectaStart);
        b.UseSetting("Integrations:Conecta:RedirectUris:0", "https://conecta.test/oauth/callback");
        b.UseSetting("Integrations:Conecta:ClientSecretHash", Sha("segredo-do-conecta"));
        b.UseSetting("Integrations:Conecta:WebhookUrl", "https://conecta.test/avisos");
        b.UseSetting("Integrations:Conecta:WebhookAllowedHosts:0", "conecta.test");
        b.UseSetting("Integrations:AppRateLimit:TokenPerMinute", "100000");
        b.ConfigureTestServices(s =>
        {
            s.AddSingleton<IAppDefinitions>(sp => new TestAppDefinitions(
                new ConfiguredAppDefinitions(sp.GetRequiredService<IOptions<ConnectedAppOptions>>(), sp.GetRequiredService<IOptions<ConectaWebhookOptions>>()), Fakes));
            s.AddHttpClient(OutboundWebhookDeliveryJob.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new FakeReceiver.Handler(tenancy.State<FakeReceiver>()));
        });
    });

    private async Task<AsyncServiceScope> ScopeAsync()
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task SetModulesAsync(params (string Code, bool Released)[] modules)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(tenancy.TenantA.Id, [.. modules.Select(m => new ModuleReleaseChange(m.Code, m.Released))], null, null))
            .IsSuccess.Should().BeTrue();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    private sealed record Owner(Guid Id, HttpClient Client);

    private async Task<Owner> OwnerAsync()
    {
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "def" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            var groupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenancy.TenantA.Id, HostA, userId: id, stamp: stamp));
        return new Owner(id, client);
    }

    private sealed record Connected(Guid ConnectionId, string Token, HttpClient Client);

    /// <summary>Conexão e token gravados direto para o aplicativo (a linha nasce com o módulo da definição, como no fluxo real).</summary>
    private async Task<Connected> ConnectAsync(Owner owner, string clientId, params string[] scopes)
    {
        var token = AppClaims.AccessPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var definition = scope.ServiceProvider.GetRequiredService<IAppDefinitions>().Find(clientId)!;
        var app = await scope.ServiceProvider.GetRequiredService<OAuthAuthorizeService>().EnsureAppAsync(definition, CancellationToken.None);
        foreach (var open in await db.AppConnections.Where(c => c.AppId == app.Id && c.Status != AppConnectionStatus.Revoked).ToListAsync())
        {
            open.Revoke(AppConnectionReason.Replaced, "teste", null, now);
        }

        await db.SaveChangesAsync();
        var connection = AppConnection.Create(app.Id, owner.Id, scopes, "Loja de teste", now);
        db.AppConnections.Add(connection);
        db.AppTokens.Add(new AppToken
        {
            TokenHash = OpaqueToken.Hash(token), Kind = AppTokenKind.Access, ConnectionId = connection.Id, FamilyId = Guid.NewGuid(), CreatedAt = now, ExpiresAt = now + AppToken.AccessLifetime,
        });
        await db.SaveChangesAsync();
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return new Connected(connection.Id, token, client);
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public async Task Camada_1_do_aplicativo_e_o_modulo_da_definicao_e_nao_o_conecta()
    {
        var owner = await OwnerAsync();
        var alfa = await ConnectAsync(owner, "alfa", "parties.view");

        await SetModulesAsync((AppModule, true), ("conecta", false));
        var self = await BodyAsync(await alfa.Client.GetAsync("/api/v1/integration/connection"), HttpStatusCode.OK);
        self.GetProperty("app").GetString().Should().Be("alfa", "CA 9: a conexão própria devolve o client_id da conexão do token, não o do Conecta");

        await SetModulesAsync((AppModule, false), ("conecta", true));
        var refused = await BodyAsync(await alfa.Client.GetAsync("/api/v1/integration/connection"), HttpStatusCode.Forbidden);
        refused.GetProperty("code").GetString().Should().Be("module_not_released");
        refused.GetProperty("module").GetString().Should().Be(AppModule);
        (await alfa.Client.GetAsync("/api/v1/integration/customers/" + Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.Forbidden, "o PermissionHandler também confere o módulo do aplicativo");
    }

    [Fact]
    public async Task Contrato_da_rota_e_conferido_na_definicao_do_aplicativo()
    {
        var owner = await OwnerAsync();
        await SetModulesAsync((AppModule, true), ("parties", true));
        var gama = await ConnectAsync(owner, "gama", "parties.view");
        var alfa = await ConnectAsync(owner, "alfa", "parties.view");

        var noContract = await BodyAsync(await gama.Client.GetAsync("/api/v1/integration/connection"), HttpStatusCode.Forbidden);
        noContract.GetProperty("code").GetString().Should().Be("insufficient_scope");
        (await gama.Client.GetAsync("/api/v1/integration/customers/" + Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await alfa.Client.GetAsync("/api/v1/integration/customers/" + Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.NotFound, "alfa tem o integration-v1");
    }

    [Fact]
    public async Task Rotas_exclusivas_da_primeira_parte_pedem_o_aplicativo_primeira_parte()
    {
        var owner = await OwnerAsync();
        await SetModulesAsync((AppModule, true), ("parties", true));
        var alfa = await ConnectAsync(owner, "alfa", "parties.view");
        var beta = await ConnectAsync(owner, "beta", "parties.view");

        foreach (var (method, url, passed) in new[]
        {
            (HttpMethod.Get, "/api/v1/integration/customers?phone=%2B5511999998888", HttpStatusCode.OK),
            (HttpMethod.Post, "/api/v1/integration/customers/" + Guid.NewGuid() + "/identity-challenges", HttpStatusCode.NotFound),
            (HttpMethod.Post, "/api/v1/integration/whatsapp-opt-outs", HttpStatusCode.UnprocessableEntity),
            (HttpMethod.Get, "/api/v1/integration/whatsapp-opt-outs/" + Guid.NewGuid(), HttpStatusCode.NotFound),
            (HttpMethod.Get, "/api/v1/integration/whatsapp-opt-outs", HttpStatusCode.NotFound), // só o Conecta da empresa lê (revisão E5)
        })
        {
            var refused = await BodyAsync(await alfa.Client.SendAsync(Request(method, url)), HttpStatusCode.Forbidden);
            refused.GetProperty("code").GetString().Should().Be("insufficient_scope", url);
            (await beta.Client.SendAsync(Request(method, url))).StatusCode.Should().Be(passed, "a primeira parte passa na camada 1 e chega ao caso de uso: " + url);
        }
    }

    private static HttpRequestMessage Request(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            request.Content = JsonContent.Create(new { });
        }

        return request;
    }

    [Fact]
    public async Task Conectar_usa_o_aplicativo_do_pedido_e_o_conecta_e_o_padrao()
    {
        var owner = await OwnerAsync();
        await SetModulesAsync((AppModule, true), ("conecta", true));

        var alfa = await BodyAsync(await owner.Client.PostAsJsonAsync("/api/v1/oauth/connect", new { clientId = "alfa" }), HttpStatusCode.OK);
        alfa.GetProperty("redirectUrl").GetString().Should().StartWith("https://alfa.test/iniciar?", "StartUrl da definição; sem pareamento para quem não o exige");
        var conecta = await BodyAsync(await owner.Client.PostAsJsonAsync("/api/v1/oauth/connect", new { pairingCode = "ABCD-2345" }), HttpStatusCode.OK);
        conecta.GetProperty("redirectUrl").GetString().Should().StartWith(ConectaStart + "?", "sem clientId o padrão é o Conecta");
        // INT-11 CA 28: neste tenant o módulo partner_apps está desligado; id que não é o do Conecta nem de definição configurada cai no gate dele.
        (await BodyAsync(await owner.Client.PostAsJsonAsync("/api/v1/oauth/connect", new { clientId = "nao-existe" }), HttpStatusCode.Forbidden))
            .GetProperty("code").GetString().Should().Be("module_not_released");

        await SetModulesAsync((AppModule, false), ("conecta", true));
        var refused = await BodyAsync(await owner.Client.PostAsJsonAsync("/api/v1/oauth/connect", new { clientId = "alfa" }), HttpStatusCode.Forbidden);
        refused.GetProperty("code").GetString().Should().Be("module_not_released");
        refused.GetProperty("module").GetString().Should().Be(AppModule);
        (await owner.Client.PostAsJsonAsync("/api/v1/oauth/connect", new { pairingCode = "ABCD-2345" })).StatusCode.Should().Be(HttpStatusCode.OK, "o Conecta segue pelo módulo dele");
    }

    [Fact]
    public async Task Token_autentica_o_cliente_pela_definicao_e_confere_o_modulo_do_aplicativo()
    {
        await SetModulesAsync((AppModule, true), ("conecta", false));
        HttpClient App(string clientId, string secret)
        {
            var client = Factory.CreateClient();
            client.DefaultRequestHeaders.Host = HostA;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(clientId + ":" + secret)));
            return client;
        }

        static Task<HttpResponseMessage> Refresh(HttpClient client) => client.PostAsync("/api/v1/oauth/token",
            new FormUrlEncodedContent([new("grant_type", "refresh_token"), new("refresh_token", AppClaims.RefreshPrefix + "inexistente")]));

        (await BodyAsync(await Refresh(App("alfa", "alfa-segredo")), HttpStatusCode.BadRequest)).GetProperty("error").GetString().Should().Be("invalid_grant");
        (await Refresh(App("alfa", "outro"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Refresh(App("conecta", "alfa-segredo"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "o segredo é o da definição de cada aplicativo");

        await SetModulesAsync((AppModule, false), ("conecta", true));
        var refused = await BodyAsync(await Refresh(App("alfa", "alfa-segredo")), HttpStatusCode.Forbidden);
        refused.GetProperty("module").GetString().Should().Be(AppModule);
        (await App("alfa", "alfa-segredo").PostAsync("/api/v1/oauth/revoke", new FormUrlEncodedContent([new("token", AppClaims.RefreshPrefix + "x")]))).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Token_do_conecta_com_o_modulo_conecta_desligado_e_credencial_valida_responde_module_not_released()
    {
        await SetModulesAsync((AppModule, true), ("conecta", false));
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("conecta:segredo-do-conecta")));
        var refused = await BodyAsync(await client.PostAsync("/api/v1/oauth/token",
            new FormUrlEncodedContent([new("grant_type", "refresh_token"), new("refresh_token", AppClaims.RefreshPrefix + "inexistente")])), HttpStatusCode.Forbidden);
        refused.GetProperty("code").GetString().Should().Be("module_not_released");
        refused.GetProperty("module").GetString().Should().Be(ModuleCatalog.ConectaCode);

        await SetModulesAsync((AppModule, true), ("conecta", true));
        (await BodyAsync(await client.PostAsync("/api/v1/oauth/token",
            new FormUrlEncodedContent([new("grant_type", "refresh_token"), new("refresh_token", AppClaims.RefreshPrefix + "inexistente")])), HttpStatusCode.BadRequest))
            .GetProperty("error").GetString().Should().Be("invalid_grant", "com o módulo ligado a mesma credencial passa");
    }

    [Fact]
    public async Task Linha_de_aplicativo_sem_definicao_responde_401_nunca_vira_primeira_parte_e_deixa_aviso_com_o_client_id()
    {
        var owner = await OwnerAsync();
        await SetModulesAsync((AppModule, true), ("conecta", true));
        var token = AppClaims.AccessPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        var clientId = "orfao-" + Guid.NewGuid().ToString("N")[..8];
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var app = new ConnectedApp { ClientId = clientId, Name = clientId, RequiredModule = AppModule, CreatedAt = now };
        db.ConnectedApps.Add(app);
        await db.SaveChangesAsync();
        var connection = AppConnection.Create(app.Id, owner.Id, ["parties.view"], "Loja de teste", now);
        db.AppConnections.Add(connection);
        db.AppTokens.Add(new AppToken
        {
            TokenHash = OpaqueToken.Hash(token), Kind = AppTokenKind.Access, ConnectionId = connection.Id, FamilyId = Guid.NewGuid(), CreatedAt = now, ExpiresAt = now + AppToken.AccessLifetime,
        });
        await db.SaveChangesAsync();

        scope.ServiceProvider.GetRequiredService<IAppDefinitions>().Find(clientId).Should().BeNull();
        var captured = new WarningCapture();
        var result = await ActivatorUtilities.CreateInstance<AppTokenAuthenticator>(scope.ServiceProvider, captured).AuthenticateAsync(token, null);
        result.Status.Should().Be(AppTokenStatus.Invalid, "INT-06a-2 CA 26: sem definição não há fallback");
        result.Grant.Should().BeNull("nunca recebe primeira parte nem integration-v1");
        captured.Messages.Should().Contain(w => w.Contains(clientId, StringComparison.Ordinal) && w.Contains("sem definição", StringComparison.Ordinal), "a recusa deixa aviso estruturado com o client_id");
        captured.Messages.Should().NotContain(w => w.Contains(token, StringComparison.Ordinal), "sem segredo no log");

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        (await client.GetAsync("/api/v1/integration/connection")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.GetAsync("/api/v1/integration/customers/" + Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Avisos_usam_url_hosts_e_tipos_da_definicao_do_aplicativo_da_conexao()
    {
        var owner = await OwnerAsync();
        await SetModulesAsync((AppModule, true), ("conecta", true), ("finance", true));
        var alfa = await ConnectAsync(owner, "alfa", "finance.view", "parties.view");
        await using (var scope = await ScopeAsync())
        {
            var secret = await scope.ServiceProvider.GetRequiredService<IOutboundSubscriptions>().CreateForConnectionAsync(alfa.ConnectionId, "alfa", null, ["finance.view"]);
            secret.Should().NotBeNull();
            await scope.ServiceProvider.GetRequiredService<TenantDbContext>().SaveChangesAsync();
            var subscription = await scope.ServiceProvider.GetRequiredService<TenantDbContext>().OutboundSubscriptions.AsNoTracking().SingleAsync(s => s.ConnectionId == alfa.ConnectionId);
            subscription.Url.Should().Be("https://alfa.test/avisos");
            subscription.ClientId.Should().Be("alfa");
            subscription.Events.Should().Equal("billing_slip.issued");
            (await scope.ServiceProvider.GetRequiredService<IOutboundSubscriptions>().MissingEventsAsync(alfa.ConnectionId, ["finance.view"])).Should().BeEmpty("os tipos padrão são os da definição");

            // Aplicativo sem URL de avisos fica sem inscrição.
            (await scope.ServiceProvider.GetRequiredService<IOutboundSubscriptions>().CreateForConnectionAsync(Guid.NewGuid(), "desconhecido", null, ["finance.view"])).Should().BeNull();

            // Host fora da lista da definição é recusado ao mudar a URL.
            var admin = scope.ServiceProvider.GetRequiredService<OutboundSubscriptionService>();
            (await admin.UpdateAsync(subscription.Id, new OutboundSubscriptionInput("https://conecta.test/avisos", null))).IsFailure.Should().BeTrue("conecta.test não é host de alfa");
            (await admin.UpdateAsync(subscription.Id, new OutboundSubscriptionInput("https://alfa.test/outro", ["billing_slip.issued"]))).IsSuccess.Should().BeTrue();
        }
    }

    [Fact]
    public async Task Envio_confere_o_modulo_do_aplicativo_da_inscricao_e_a_administracao_filtra_pelo_aplicativo()
    {
        var owner = await OwnerAsync();
        await SetModulesAsync((AppModule, true), ("conecta", true), ("finance", true));
        var alfa = await ConnectAsync(owner, "alfa", "finance.view");
        Guid subscriptionId;
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            foreach (var old in await db.OutboundSubscriptions.Where(s => s.Status != OutboundSubscriptionStatus.Ended).ToListAsync())
            {
                old.End(DateTimeOffset.UtcNow);
            }

            await scope.ServiceProvider.GetRequiredService<IOutboundSubscriptions>().CreateForConnectionAsync(alfa.ConnectionId, "alfa", null, ["finance.view"]);
            await db.SaveChangesAsync();
            subscriptionId = await db.OutboundSubscriptions.Where(s => s.ConnectionId == alfa.ConnectionId).Select(s => s.Id).SingleAsync();
        }

        // INT-06a-2 CA 27: a página do Conecta não age na inscrição de alfa (404); o teste é disparado pelo serviço, sem filtro de aplicativo.
        (await owner.Client.PostAsync($"/api/v1/outbound-webhooks/subscriptions/{subscriptionId}/test", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        async Task<Guid> PingAsync()
        {
            await using var scope = await ScopeAsync();
            var created = await scope.ServiceProvider.GetRequiredService<OutboundSubscriptionService>().TestAsync(subscriptionId, "alfa");
            created.IsSuccess.Should().BeTrue();
            return created.Value;
        }
        async Task<OutboundDelivery> RunAsync(Guid deliveryId)
        {
            await using var scope = await ScopeAsync();
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            await db.OutboundDeliveries.Where(d => d.Id == deliveryId).ExecuteUpdateAsync(s => s.SetProperty(d => d.NextAttemptAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
            await ActivatorUtilities.CreateInstance<OutboundWebhookDeliveryJob>(Factory.Services).ExecuteAsync(tenancy.TenantA.Id, new OutboundDeliveryJobArgs(deliveryId), CancellationToken.None);
            return await db.OutboundDeliveries.AsNoTracking().SingleAsync(d => d.Id == deliveryId);
        }

        var first = await PingAsync();
        var second = await PingAsync();

        // CA 6: o módulo conferido no envio é o do aplicativo da inscrição (alfa = assets), não o do Conecta.
        await SetModulesAsync((AppModule, false), ("conecta", true));
        var skipped = await RunAsync(first);
        skipped.Status.Should().Be(OutboundDeliveryStatus.Skipped);
        skipped.LastError.Should().Be("Módulo não liberado");
        await SetModulesAsync((AppModule, true), ("conecta", false));
        (await RunAsync(second)).Status.Should().Be(OutboundDeliveryStatus.Delivered);
        await SetModulesAsync((AppModule, true), ("conecta", true));

        // CA 7: a página do Conecta só vê as inscrições do Conecta.
        var summary = await BodyAsync(await owner.Client.GetAsync("/api/v1/outbound-webhooks/summary"), HttpStatusCode.OK);
        summary.GetProperty("connected").GetBoolean().Should().BeFalse("a única inscrição ativa é a de alfa");
        var deliveries = await BodyAsync(await owner.Client.GetAsync("/api/v1/outbound-webhooks/deliveries"), HttpStatusCode.OK);
        deliveries.GetProperty("deadLettered").GetInt32().Should().Be(0);
        deliveries.GetProperty("page").GetProperty("items").GetArrayLength().Should().Be(0, "as entregas de alfa não aparecem na página do Conecta");
    }

    [Fact]
    public async Task Manutencao_diaria_avalia_por_conexao_o_modulo_e_usa_textos_e_link_da_definicao()
    {
        var owner = await OwnerAsync();
        await SetModulesAsync((AppModule, false), ("conecta", true));
        var alfa = await ConnectAsync(owner, "alfa", "parties.view");
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            (await db.AppConnections.SingleAsync(c => c.Id == alfa.ConnectionId)).MarkModuleOff(true, DateTimeOffset.UtcNow.AddDays(-31));
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<ConnectedAppMaintenance>().ReconsentAsync();
        }

        await using var check = await ScopeAsync();
        var connection = await check.ServiceProvider.GetRequiredService<IIdentityDb>().AppConnections.AsNoTracking().SingleAsync(c => c.Id == alfa.ConnectionId);
        connection.Status.Should().Be(AppConnectionStatus.Revoked);
        connection.RevokedReason.Should().Be("Desconectada porque o módulo Alfa ficou desligado por mais de 30 dias.");
        var notification = await check.ServiceProvider.GetRequiredService<TenantDbContext>().Notifications.AsNoTracking()
            .FirstAsync(n => n.UserId == owner.Id && n.Type == "alfa-aviso");
        notification.Link.Should().Be("/app/alfa");
        notification.Title.Should().StartWith("Alfa: ");
    }

    [Fact]
    public async Task Concessao_leva_nome_modulo_primeira_parte_e_contratos_da_definicao_e_a_origem_conecta_e_so_dele()
    {
        var owner = await OwnerAsync();
        await SetModulesAsync((AppModule, true), ("conecta", true));
        var alfa = await ConnectAsync(owner, "alfa", "parties.view");
        var beta = await ConnectAsync(owner, "beta", "parties.view");
        var conecta = await ConnectAsync(owner, "conecta", "parties.view");

        await using var scope = await ScopeAsync();
        var authenticator = scope.ServiceProvider.GetRequiredService<IConnectedAppAuthenticator>();
        var grantAlfa = (await authenticator.AuthenticateAsync(alfa.Token, null)).Grant!;
        grantAlfa.AppName.Should().Be("Alfa", "CA 10: o nome na auditoria vem da definição");
        grantAlfa.RequiredModule.Should().Be(AppModule);
        grantAlfa.IsFirstParty.Should().BeFalse();
        grantAlfa.Contracts.Should().BeEquivalentTo([AppContracts.IntegrationV1]);
        grantAlfa.IsConecta.Should().BeFalse();
        var grantBeta = (await authenticator.AuthenticateAsync(beta.Token, null)).Grant!;
        grantBeta.IsFirstParty.Should().BeTrue();
        grantBeta.IsConecta.Should().BeFalse("primeira parte não é, por si, a origem Conecta");
        var grantConecta = (await authenticator.AuthenticateAsync(conecta.Token, null)).Grant!;
        grantConecta.IsConecta.Should().BeTrue();
        grantConecta.RequiredModule.Should().Be(ModuleCatalog.ConectaCode);
        grantConecta.AppName.Should().Be("Conecta");
    }

    [Fact]
    public async Task Conexoes_e_inscricoes_sao_auditadas_no_modulo_settings()
    {
        await using var scope = await ScopeAsync();
        var registry = scope.ServiceProvider.GetRequiredService<AuditableEntityRegistry>();
        registry.OwnerOf(nameof(AppConnection)).Should().Be("settings");
        registry.OwnerOf(nameof(OutboundSubscription)).Should().Be("settings");
    }

    [Fact]
    public void Definicao_do_conecta_e_montada_da_configuracao_e_do_registro_e_o_client_id_e_reservado()
    {
        var options = new ConnectedAppOptions
        {
            ClientId = "meu-conecta", Name = "Meu Conecta", StartUrl = "https://c.test/ini", RedirectUris = ["https://c.test/cb"], ClientSecretHash = new string('a', 64),
            RegisteredSecretHashes = [new string('b', 64)],
        };
        var webhook = new ConectaWebhookOptions { WebhookUrl = "https://c.test/avisos", DefaultEvents = ["billing_slip.paid"], WebhookAllowedHosts = ["c.test"] };
        var definitions = new ConfiguredAppDefinitions(new StaticOptions<ConnectedAppOptions>(options), new StaticOptions<ConectaWebhookOptions>(webhook));

        var conecta = definitions.Conecta;
        conecta.ClientId.Should().Be("meu-conecta");
        conecta.Name.Should().Be("Meu Conecta");
        conecta.IsFirstParty.Should().BeTrue();
        conecta.RequiredModule.Should().Be(ModuleCatalog.ConectaCode);
        conecta.Contracts.Should().BeEquivalentTo([AppContracts.IntegrationV1]);
        conecta.AllowedScopes.Should().Equal(ConnectedAppScopes.Conecta);
        conecta.RequiresPairing.Should().BeTrue();
        conecta.WebhookUrl.Should().Be("https://c.test/avisos");
        conecta.DefaultEventTypes.Should().Equal("billing_slip.paid");
        conecta.SecretHashes.Select(h => h.Hash).Should().Equal(new string('a', 64), new string('b', 64));
        conecta.SecretHashes.Should().OnlyContain(h => h.ExpiresAt == null);
        conecta.Status.Should().Be(AppStatus.Homologated);
        conecta.SettingsPath.Should().Be("/app/configuracoes/integracoes/conecta");
        conecta.Notifications.ReconsentSuspended.Should().Be("Meu Conecta: autorização vencida. Autorize de novo para continuar.");
        definitions.Find("meu-conecta").Should().NotBeNull();
        definitions.Find("conecta").Should().BeNull("o client_id é o configurado, nunca outro");
        definitions.All.Should().ContainSingle();

        AppNotificationTexts.For("conecta", "Conecta").GrantorSuspendedFormat.Should().Be("Conecta suspenso: {0}, que autorizou a conexão, perdeu o acesso. Autorize de novo.");
        AppNotificationTexts.For("conecta", "Conecta").TwoFactorResetFormat.Should().Be("O 2FA de {0}, que autorizou o Conecta, foi zerado em {1}. Ver conexão.");
        AppNotificationTexts.For("conecta", "Conecta").ReuseText.Should().Be(AppConnectionLifecycle.ReuseText);
    }

    [Fact]
    public void Acoes_reservadas_ficam_num_lugar_so_e_o_conteudo_nao_mudou()
    {
        ModuleCatalog.ReservedActions.Should().Equal("finance.pay", "hr.view_sensitive", "hr.view_health", "identity.edit", "settings.edit", "marketplaces.view_buyer_data");
        foreach (var action in ModuleCatalog.ReservedActions)
        {
            ConnectedAppScopes.IsNeverGranted(action).Should().BeTrue(action);
            PinProfile.IsSensitive(action).Should().BeTrue(action);
        }

        ConnectedAppScopes.IsNeverGranted("pos.manage_devices").Should().BeTrue("a única a mais do aplicativo");
        PinProfile.IsSensitive("pos.manage_devices").Should().BeFalse("o PIN nunca a tratou como reservada");
    }

    private sealed class StaticOptions<T>(T value) : IOptions<T>
        where T : class
    {
        public T Value => value;
    }
}
