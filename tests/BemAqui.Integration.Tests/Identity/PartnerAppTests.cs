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
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.ConnectedApps;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Identity;

/// <summary>
/// INT-06a-2: aplicativos parceiros vindos do catálogo (tabelas reais <c>catalog.partner_apps</c>, <c>partner_app_secrets</c> e <c>tenant_partner_apps</c>),
/// sem tela. Cada teste prova um grupo de critérios de isolamento: carga, credencial, liberação e situação, catálogo fora do ar, escopo atual e
/// isolamento entre dois aplicativos no mesmo tenant. <c>delta</c> e <c>epsilon</c> são definições de teste fora da primeira parte com o contrato
/// <c>integration-v1</c> (o <c>partner-finance-v1</c> ainda não tem rotas), para exercitar as rotas existentes.
/// </summary>
public class PartnerAppTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string HostA = "a.localhost";
    private const string ConectaSecret = "segredo-do-conecta";

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>Liga e desliga a leitura do catálogo (CA 3).</summary>
    public sealed class CatalogSwitch
    {
        private volatile bool _down;

        public bool Down
        {
            get => _down;
            set => _down = value;
        }
    }

    private sealed class FlakyStore(IPartnerAppStore inner, CatalogSwitch state) : IPartnerAppStore
    {
        public Task<IReadOnlyList<PartnerAppRecord>> LoadAsync(DateTimeOffset now, CancellationToken cancellationToken = default) =>
            state.Down ? throw new InvalidOperationException("catálogo fora do ar") : inner.LoadAsync(now, cancellationToken);
    }

    private static AppDefinition Outside(string id) => new()
    {
        ClientId = id,
        Name = id,
        IsFirstParty = false,
        Status = AppStatus.Homologated,
        RequiredModule = ModuleCatalog.ConectaCode,
        Contracts = new HashSet<string>(StringComparer.Ordinal) { AppContracts.IntegrationV1 },
        AllowedScopes = ["parties.view", "parties.create", "quotes.create", "sales.view"],
        SecretHashes = [new AppSecretHash(Sha(id + "-segredo"))],
        Notifications = AppNotificationTexts.For(id, id),
        SettingsPath = "/app/" + id,
    };

    private sealed class WithOutsideApps(IAppDefinitions inner) : IAppDefinitions
    {
        private static readonly AppDefinition[] Extra = [Outside("delta"), Outside("epsilon")];

        public AppDefinition Conecta => inner.Conecta;

        public IReadOnlyList<AppDefinition> All => [.. inner.All, .. Extra];

        public AppDefinition? Find(string? clientId) => inner.Find(clientId) ?? Extra.FirstOrDefault(d => d.ClientId == clientId);
    }

    private WebApplicationFactory<Program> Factory => tenancy.Shared("parceiros", b =>
    {
        b.UseSetting("Integrations:Conecta:StartUrl", "https://conecta.test/conectar");
        b.UseSetting("Integrations:Conecta:RedirectUris:0", "https://conecta.test/oauth/callback");
        b.UseSetting("Integrations:Conecta:ClientSecretHash", Sha(ConectaSecret));
        b.UseSetting("Integrations:AppRateLimit:TokenPerMinute", "100000");
        b.UseSetting("Integrations:AppRateLimit:ConsentPerMinute", "100000"); // a varredura do CA 28 faz 16 pedidos de consentimento seguidos
        // Sem tolerância: a primeira leitura que falha já esvazia a foto (a tolerância de 2 min é provada em PartnerAppCatalogTests).
        b.UseSetting("Integrations:PartnerApps:StaleGrace", "00:00:00");
        // INT-11 B5: toda entrega de parceiro recarrega a foto antes de conferir o host (em produção, só a foto com mais de 10 s).
        b.UseSetting("Integrations:OutboundWebhooks:PartnerPhotoMaxAge", "00:00:00");
        b.ConfigureTestServices(s =>
        {
            var state = tenancy.State<CatalogSwitch>();
            s.Replace(ServiceDescriptor.Scoped<IPartnerAppStore>(sp => new FlakyStore(new CatalogPartnerAppStore(sp.GetRequiredService<IPartnerAppsDb>()), state)));
            s.AddSingleton<IAppDefinitions>(sp => new WithOutsideApps(new ConfiguredAppDefinitions(
                sp.GetRequiredService<IOptions<ConnectedAppOptions>>(), sp.GetRequiredService<IOptions<BemAqui.BuildingBlocks.Webhooks.ConectaWebhookOptions>>(),
                sp.GetRequiredService<IPartnerAppCatalog>())));
        });
    });

    private IAppDefinitions Apps => Factory.Services.GetRequiredService<IAppDefinitions>();

    private async Task<AsyncServiceScope> ScopeAsync()
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task CatalogAsync(Func<CatalogDbContext, Task> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        await action(db);
        await db.SaveChangesAsync();
    }

    /// <summary>Recarrega a foto dos parceiros e o tenant resolvido (o NOTIFY faria o mesmo, sem a espera).</summary>
    private async Task RefreshAsync()
    {
        await Factory.Services.GetRequiredService<IPartnerAppCatalog>().RefreshAsync();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    private async Task SetModulesAsync(params (string Code, bool Released)[] modules)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(tenancy.TenantA.Id, [.. modules.Select(m => new ModuleReleaseChange(m.Code, m.Released))], null, null))
            .IsSuccess.Should().BeTrue();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    private sealed record Secret(string Value, PartnerAppEnvironment Environment = PartnerAppEnvironment.Production, DateTimeOffset? ExpiresAt = null);

    private static string NewId(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..8];

    private async Task<Guid> AddPartnerAsync(string clientId, bool release, PartnerAppStatus status = PartnerAppStatus.Homologated, string[]? scopes = null,
        string[]? events = null, string? startUrl = null, string? webhookUrl = null, params Secret[] secrets)
    {
        var app = new PartnerApp
        {
            ClientId = clientId, Name = "Parceiro " + clientId, StartUrl = startUrl ?? "https://" + clientId + ".test/iniciar", RedirectUris = ["https://" + clientId + ".test/cb"],
            AllowedScopes = scopes ?? ["parties.view", "finance.view"], EventTypes = events ?? [], Status = status, CreatedAt = DateTimeOffset.UtcNow, WebhookUrl = webhookUrl ?? string.Empty,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        await CatalogAsync(db =>
        {
            db.PartnerApps.Add(app);
            foreach (var secret in secrets)
            {
                db.PartnerAppSecrets.Add(new PartnerAppSecret
                {
                    PartnerAppId = app.Id, Environment = secret.Environment, SecretHash = Sha(secret.Value), CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = secret.ExpiresAt,
                });
            }

            if (release)
            {
                db.TenantPartnerApps.Add(new TenantPartnerApp { TenantId = tenancy.TenantA.Id, PartnerAppId = app.Id, ReleasedAt = DateTimeOffset.UtcNow });
            }

            return Task.CompletedTask;
        });
        await RefreshAsync();
        return app.Id;
    }

    private async Task ReleaseAsync(Guid partnerAppId, bool released)
    {
        await CatalogAsync(async db =>
        {
            var row = await db.TenantPartnerApps.FirstOrDefaultAsync(r => r.TenantId == tenancy.TenantA.Id && r.PartnerAppId == partnerAppId);
            if (released && row is null)
            {
                db.TenantPartnerApps.Add(new TenantPartnerApp { TenantId = tenancy.TenantA.Id, PartnerAppId = partnerAppId, ReleasedAt = DateTimeOffset.UtcNow });
            }
            else if (!released && row is not null)
            {
                db.TenantPartnerApps.Remove(row);
            }
        });
        await RefreshAsync();
    }

    private async Task SetStatusAsync(Guid partnerAppId, PartnerAppStatus status)
    {
        await CatalogAsync(async db => (await db.PartnerApps.SingleAsync(a => a.Id == partnerAppId)).Status = status);
        await RefreshAsync();
    }

    private sealed record Owner(Guid Id, HttpClient Client);

    private async Task<Owner> OwnerAsync()
    {
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "par" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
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

    /// <summary>Conexão e token gravados direto (a linha do aplicativo nasce como no "Conectar").</summary>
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

    private HttpClient Basic(string clientId, string secret)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(clientId + ":" + secret)));
        return client;
    }

    /// <summary>Renovação com token inexistente: 400 <c>invalid_grant</c> = o cliente autenticou; 401 = <c>invalid_client</c>.</summary>
    private static Task<HttpResponseMessage> RefreshAsync(HttpClient client) => client.PostAsync("/api/v1/oauth/token",
        new FormUrlEncodedContent([new("grant_type", "refresh_token"), new("refresh_token", AppClaims.RefreshPrefix + "inexistente")]));

    private Task<int> RowsAsync(string clientId) => QueryAsync(db => db.ConnectedApps.CountAsync(a => a.ClientId == clientId));

    private async Task<T> QueryAsync<T>(Func<IIdentityDb, Task<T>> query)
    {
        await using var scope = await ScopeAsync();
        return await query(scope.ServiceProvider.GetRequiredService<IIdentityDb>());
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public async Task Carga_tira_escopo_e_aviso_proibidos_exige_https_e_o_client_id_do_conecta_e_reservado()
    {
        var id = NewId("carga");
        var http = NewId("http");
        await AddPartnerAsync(id, release: true, scopes: ["parties.view", "conecta.send_whatsapp", "settings.edit", "identity.view", "kiosk.view", "nao.existe"],
            events: [OutboundWebhookCatalog.WhatsAppMessageRequested, "billing_slip.issued"], secrets: new Secret(id + "-s"));
        await AddPartnerAsync(http, release: true, startUrl: "http://" + http + ".test/iniciar", secrets: new Secret(http + "-s"));
        // INT-06b CA 19: o impostor nasce em Rascunho e nunca sai dele, a única situação cuja linha o gatilho do catálogo deixa apagar na limpeza.
        var impostor = await AddPartnerAsync(Apps.Conecta.ClientId, release: true, status: PartnerAppStatus.Draft, scopes: ["parties.view"], secrets: new Secret("impostor-" + id));

        var loaded = Apps.Find(id)!;
        loaded.AllowedScopes.Should().Equal(["parties.view"], "CA 4: proibido a parceiro, reservado ou fora do catálogo sai na carga");
        loaded.DefaultEventTypes.Should().Equal(["billing_slip.issued"], "CA 17: o WhatsApp do Conecta nunca vai para parceiro");
        loaded.Contracts.Should().BeEquivalentTo([AppContracts.PartnerFinanceV1]);
        loaded.RequiredModule.Should().Be(ModuleCatalog.PartnerAppsCode);
        loaded.IsFirstParty.Should().BeFalse();
        loaded.RequiresPairing.Should().BeFalse();
        Apps.Find(http).Should().BeNull("StartUrl fora de https: o aplicativo é ignorado");

        // CA 2: o Conecta vem primeiro, da configuração; o cadastro com o client_id dele é ignorado.
        Apps.Find(Apps.Conecta.ClientId)!.IsFirstParty.Should().BeTrue();
        Apps.All.Count(a => a.ClientId == Apps.Conecta.ClientId).Should().Be(1);
        (await RefreshAsync(Basic(Apps.Conecta.ClientId, "impostor-" + id))).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "o segredo do impostor não vale para o Conecta");
        await CatalogAsync(async db =>
        {
            db.PartnerAppSecrets.RemoveRange(db.PartnerAppSecrets.Where(s => s.PartnerAppId == impostor));
            db.TenantPartnerApps.RemoveRange(db.TenantPartnerApps.Where(s => s.PartnerAppId == impostor));
            await db.SaveChangesAsync();
            db.PartnerApps.Remove(await db.PartnerApps.SingleAsync(a => a.Id == impostor));
        });
        await RefreshAsync();
    }

    [Fact]
    public async Task Token_confere_so_o_segredo_de_producao_valido_do_proprio_aplicativo_e_client_id_desconhecido_responde_igual()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        var p1 = NewId("um");
        var p2 = NewId("dois");
        await AddPartnerAsync(p1, release: true, secrets:
        [
            new Secret(p1 + "-atual"), new Secret(p1 + "-vencido", ExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-1)),
            new Secret(p1 + "-sobreposto", ExpiresAt: DateTimeOffset.UtcNow.AddHours(23)), new Secret(p1 + "-teste", PartnerAppEnvironment.Test),
        ]);
        await AddPartnerAsync(p2, release: true, secrets: new Secret(p2 + "-atual"));
        var owner = await OwnerAsync();
        await owner.Client.PostAsJsonAsync("/api/v1/oauth/connect", new { clientId = p1 });
        await owner.Client.PostAsJsonAsync("/api/v1/oauth/connect", new { clientId = p2 });

        (await BodyAsync(await RefreshAsync(Basic(p1, p1 + "-atual")), HttpStatusCode.BadRequest)).GetProperty("error").GetString().Should().Be("invalid_grant");
        (await RefreshAsync(Basic(p1, p1 + "-sobreposto"))).StatusCode.Should().Be(HttpStatusCode.BadRequest, "CA 10: dentro das 24 h de sobreposição");
        var wrong = await RefreshAsync(Basic(p1, "errado"));
        wrong.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var wrongBody = await wrong.Content.ReadAsStringAsync();
        foreach (var (secret, because) in new[]
        {
            (p2 + "-atual", "segredo de outro aplicativo"), (ConectaSecret, "segredo do Conecta"), (p1 + "-vencido", "hash vencido"), (p1 + "-teste", "CA 11: credencial de teste"),
        })
        {
            var refused = await RefreshAsync(Basic(p1, secret));
            refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized, because);
            (await refused.Content.ReadAsStringAsync()).Should().Be(wrongBody, "sem dizer o que falhou: " + because);
        }

        // CA 12: client_id desconhecido tem o mesmo status e o mesmo corpo do segredo errado.
        var unknown = await RefreshAsync(Basic(NewId("ninguem"), "qualquer"));
        unknown.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await unknown.Content.ReadAsStringAsync()).Should().Be(wrongBody);
        unknown.Headers.WwwAuthenticate.ToString().Should().Be(wrong.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task Parceiro_nao_liberado_suspenso_ou_sem_o_modulo_e_recusado_no_oauth_e_na_api_sem_criar_linha()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        var id = NewId("lib");
        var appId = await AddPartnerAsync(id, release: false, secrets: new Secret(id + "-s"));
        var owner = await OwnerAsync();

        // CA 7: não liberado.
        (await BodyAsync(await owner.Client.PostAsJsonAsync("/api/v1/oauth/connect", new { clientId = id }), HttpStatusCode.Forbidden))
            .GetProperty("code").GetString().Should().Be(OAuthAuthorizeService.AppNotReleasedCode);
        (await RefreshAsync(Basic(id, id + "-s"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await RowsAsync(id)).Should().Be(0, "o /oauth/token e o Conectar recusado não criam linha");

        // CA 8 e 9: liberado vale na requisição seguinte; a linha nasce no "Conectar".
        await ReleaseAsync(appId, released: true);
        (await owner.Client.PostAsJsonAsync("/api/v1/oauth/connect", new { clientId = id })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await RowsAsync(id)).Should().Be(1);
        (await RefreshAsync(Basic(id, id + "-s"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var app = await ConnectAsync(owner, id, "parties.view");
        (await BodyAsync(await app.Client.GetAsync("/api/v1/integration/connection"), HttpStatusCode.Forbidden)).GetProperty("code").GetString()
            .Should().Be("insufficient_scope", "CA 16: autenticado, mas parceiro não chama rota do integration-v1");
        (await BodyAsync(await app.Client.GetAsync("/api/v1/integration/customers?document=12345678909"), HttpStatusCode.Forbidden)).GetProperty("code").GetString()
            .Should().Be("insufficient_scope", "CA 16: nem rota exclusiva da primeira parte");

        // CA 13: suspenso.
        await SetStatusAsync(appId, PartnerAppStatus.Suspended);
        (await app.Client.GetAsync("/api/v1/integration/connection")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await RefreshAsync(Basic(id, id + "-s"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await BodyAsync(await owner.Client.PostAsJsonAsync("/api/v1/oauth/connect", new { clientId = id }), HttpStatusCode.Forbidden))
            .GetProperty("code").GetString().Should().Be(OAuthAuthorizeService.AppNotReleasedCode);
        await SetStatusAsync(appId, PartnerAppStatus.Draft);
        (await app.Client.GetAsync("/api/v1/integration/connection")).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "rascunho também");

        // CA 7: a liberação retirada derruba o token antigo.
        await SetStatusAsync(appId, PartnerAppStatus.Homologated);
        (await app.Client.GetAsync("/api/v1/integration/connection")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ReleaseAsync(appId, released: false);
        (await app.Client.GetAsync("/api/v1/integration/connection")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await RefreshAsync(Basic(id, id + "-s"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // CA 6: liberado, mas o tenant sem o módulo partner_apps: 403 module_not_released.
        await ReleaseAsync(appId, released: true);
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, false), (ModuleCatalog.ConectaCode, true));
        var off = await BodyAsync(await app.Client.GetAsync("/api/v1/integration/connection"), HttpStatusCode.Forbidden);
        off.GetProperty("code").GetString().Should().Be("module_not_released");
        off.GetProperty("module").GetString().Should().Be(ModuleCatalog.PartnerAppsCode);
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
    }

    [Fact]
    public async Task Catalogo_fora_do_ar_recusa_o_parceiro_e_o_conecta_segue_autenticando_e_chamando()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        var id = NewId("fora");
        await AddPartnerAsync(id, release: true, secrets: new Secret(id + "-s"));
        var owner = await OwnerAsync();
        var partner = await ConnectAsync(owner, id, "parties.view");
        var conecta = await ConnectAsync(owner, Apps.Conecta.ClientId, "parties.view");
        (await partner.Client.GetAsync("/api/v1/integration/connection")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var state = tenancy.State<CatalogSwitch>();
        state.Down = true;
        try
        {
            await RefreshAsync();
            Apps.Find(id).Should().BeNull("falha fechada: a foto fica vazia");
            (await partner.Client.GetAsync("/api/v1/integration/connection")).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "CA 26: sem definição, 401");
            (await RefreshAsync(Basic(id, id + "-s"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await RefreshAsync(Basic(Apps.Conecta.ClientId, ConectaSecret))).StatusCode.Should().Be(HttpStatusCode.BadRequest, "o Conecta autentica pela configuração");
            (await BodyAsync(await conecta.Client.GetAsync("/api/v1/integration/connection"), HttpStatusCode.OK)).GetProperty("app").GetString().Should().Be(Apps.Conecta.ClientId);
        }
        finally
        {
            state.Down = false;
            await RefreshAsync();
        }

        (await partner.Client.GetAsync("/api/v1/integration/connection")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "a foto volta na recarga seguinte");
    }

    [Fact]
    public async Task Permissao_do_parceiro_segue_os_escopos_permitidos_atuais_a_cada_requisicao()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        var id = NewId("esc");
        var appId = await AddPartnerAsync(id, release: true, scopes: ["parties.view", "finance.view"], secrets: new Secret(id + "-s"));
        var owner = await OwnerAsync();
        var partner = await ConnectAsync(owner, id, "parties.view", "finance.view");

        async Task<ConnectedAppGrant> GrantAsync()
        {
            await using var scope = await ScopeAsync();
            var result = await scope.ServiceProvider.GetRequiredService<IConnectedAppAuthenticator>().AuthenticateAsync(partner.Token, null);
            result.Status.Should().Be(AppTokenStatus.Valid);
            return result.Grant!;
        }

        var before = await GrantAsync();
        before.Scopes.Should().BeEquivalentTo(["parties.view", "finance.view"]);
        before.AppName.Should().Be("Parceiro " + id, "CA 25: o nome da trilha é o da definição");
        before.IsFirstParty.Should().BeFalse();
        before.Contracts.Should().BeEquivalentTo([AppContracts.PartnerFinanceV1]);

        // CA 15: tirar o escopo do aplicativo vale na chamada seguinte, mesmo com o token no cache.
        await CatalogAsync(async db => (await db.PartnerApps.SingleAsync(a => a.Id == appId)).AllowedScopes = ["parties.view"]);
        await RefreshAsync();
        (await GrantAsync()).Scopes.Should().BeEquivalentTo(["parties.view"]);
        await using (var scope = await ScopeAsync())
        {
            var app = scope.ServiceProvider.GetRequiredService<ConnectedAppContext>();
            app.Current = await GrantAsync();
            (await scope.ServiceProvider.GetRequiredService<IPermissionService>().GetAsync(owner.Id)).Has("finance.view").Should().BeFalse();
        }
    }

    [Fact]
    public async Task Dois_aplicativos_no_mesmo_tenant_tem_chave_de_idempotencia_conexao_e_inscricao_proprias()
    {
        await SetModulesAsync((ModuleCatalog.ConectaCode, true), ("parties", true));
        var owner = await OwnerAsync();
        var delta = await ConnectAsync(owner, "delta", "parties.view", "parties.create");
        var epsilon = await ConnectAsync(owner, "epsilon", "parties.view", "parties.create");
        var conecta = await ConnectAsync(owner, Apps.Conecta.ClientId, "parties.view", "parties.create");
        var key = Guid.NewGuid().ToString();

        async Task<HttpResponseMessage> CreateAsync(Connected app, string name)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integration/customers") { Content = JsonContent.Create(new { kind = "PF", name }) };
            request.Headers.Add("Idempotency-Key", key);
            return await app.Client.SendAsync(request);
        }

        // CA 19: a mesma chave em dois aplicativos não colide (nunca 409 nem a resposta do outro); a do Conecta fica como era.
        var fromDelta = (await BodyAsync(await CreateAsync(delta, "Cliente Delta"), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var fromEpsilon = (await BodyAsync(await CreateAsync(epsilon, "Cliente Epsilon"), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var fromConecta = (await BodyAsync(await CreateAsync(conecta, "Cliente Conecta"), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        new[] { fromDelta, fromEpsilon, fromConecta }.Should().OnlyHaveUniqueItems();
        (await BodyAsync(await CreateAsync(delta, "Cliente Delta"), HttpStatusCode.Created)).GetProperty("id").GetGuid().Should().Be(fromDelta, "o reenvio do próprio aplicativo devolve o original");
        (await CreateAsync(delta, "Outro corpo")).StatusCode.Should().Be(HttpStatusCode.Conflict, "outro corpo com a chave do próprio aplicativo continua 409");
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            (await db.IdempotencyRecords.CountAsync(r => r.Key == Guid.Parse(key))).Should().Be(1, "só a do Conecta (primeira parte) é gravada como veio");
            (await db.IdempotencyRecords.CountAsync(r => r.Key == BemAqui.BuildingBlocks.Web.IdempotencyFilter.PartnerKey("delta", Guid.Parse(key)))).Should().Be(1);
        }

        // CA 21: cada token só vê a própria conexão.
        var self = await BodyAsync(await delta.Client.GetAsync("/api/v1/integration/connection"), HttpStatusCode.OK);
        self.GetProperty("app").GetString().Should().Be("delta");
        self.GetProperty("connection_id").GetGuid().Should().Be(delta.ConnectionId);
        (await BodyAsync(await epsilon.Client.GetAsync("/api/v1/integration/connection"), HttpStatusCode.OK)).GetProperty("connection_id").GetGuid().Should().Be(epsilon.ConnectionId);
    }

    [Fact]
    public async Task Administracao_dos_avisos_por_id_so_age_no_aplicativo_da_pagina_e_aviso_com_dono_vai_so_para_ele()
    {
        await SetModulesAsync((ModuleCatalog.ConectaCode, true), ("finance", true));
        var owner = await OwnerAsync();
        var delta = await ConnectAsync(owner, "delta", "finance.view");
        Guid subscriptionId;
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            db.OutboundSubscriptions.Add(OutboundSubscription.Create(delta.ConnectionId, "delta", "https://delta.test/avisos", ["billing_slip.issued"], "cifra", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
            subscriptionId = await db.OutboundSubscriptions.Where(s => s.ConnectionId == delta.ConnectionId).Select(s => s.Id).SingleAsync();
        }

        // CA 27: a página do Conecta (client_id dele) não age na inscrição de outro aplicativo.
        (await owner.Client.PostAsync($"/api/v1/outbound-webhooks/subscriptions/{subscriptionId}/test", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.Client.PutAsJsonAsync($"/api/v1/outbound-webhooks/subscriptions/{subscriptionId}", new { url = "https://delta.test/x", events = Array.Empty<string>() }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.Client.PostAsJsonAsync($"/api/v1/outbound-webhooks/subscriptions/{subscriptionId}/secret/rotate", new { immediate = false }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        Guid deliveryId;
        await using (var scope = await ScopeAsync())
        {
            var service = scope.ServiceProvider.GetRequiredService<OutboundSubscriptionService>();
            (await service.TestAsync(subscriptionId, Apps.Conecta.ClientId)).IsFailure.Should().BeTrue();
            deliveryId = (await service.TestAsync(subscriptionId, "delta")).Value;
        }

        (await owner.Client.GetAsync($"/api/v1/outbound-webhooks/deliveries/{deliveryId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.Client.PostAsync($"/api/v1/outbound-webhooks/deliveries/{deliveryId}/resend", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // CA 18: aviso com dono vai só para a inscrição do dono; dono desconhecido não vai para ninguém.
        var epsilon = await ConnectAsync(owner, "epsilon", "finance.view");
        Guid epsilonAppId;
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            db.OutboundSubscriptions.Add(OutboundSubscription.Create(epsilon.ConnectionId, "epsilon", "https://epsilon.test/avisos", ["billing_slip.issued"], "cifra", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
            epsilonAppId = await scope.ServiceProvider.GetRequiredService<IIdentityDb>().ConnectedApps.Where(a => a.ClientId == "epsilon").Select(a => a.Id).SingleAsync();
        }

        async Task<List<string>> PublishAsync(Guid? ownerAppId)
        {
            await using var scope = await ScopeAsync();
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            var resource = Guid.NewGuid();
            await scope.ServiceProvider.GetRequiredService<IOutboundWebhookPublisher>().PublishAsync(new OutboundWebhookMessage("billing_slip.issued", resource, DateTimeOffset.UtcNow,
                new Dictionary<string, object?>(), ownerAppId));
            await db.SaveChangesAsync();
            return await (from d in db.OutboundDeliveries
                          join e in db.OutboundEvents on d.EventId equals e.Id
                          join s in db.OutboundSubscriptions on d.SubscriptionId equals s.Id
                          where e.ResourceId == resource && (s.ClientId == "delta" || s.ClientId == "epsilon")
                          select s.ClientId).ToListAsync();
        }

        (await PublishAsync(epsilonAppId)).Should().Equal(["epsilon"]);
        (await PublishAsync(Guid.NewGuid())).Should().BeEmpty("dono que não se acha: ninguém recebe");
        (await PublishAsync(null)).Should().BeEquivalentTo(["delta", "epsilon"], "sem dono, todo inscrito no tipo recebe, como hoje");
    }

    /// <summary>
    /// CA 16 (varredura): todo escopo permitido a parceiro no contrato <c>partner-finance-v1</c> é exigido por alguma rota do contrato, e nenhuma rota do
    /// contrato é só da primeira parte. Desde a INT-07a o contrato tem rotas e o teste morde, com a lista dos escopos que ainda não têm rota.
    /// </summary>
    [Fact]
    public void Contrato_partner_finance_v1_exige_cada_escopo_do_parceiro_em_alguma_rota()
    {
        var routes = Factory.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints.OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<BemAqui.BuildingBlocks.Web.ConnectedAppEndpointAttribute>()?.Contract == AppContracts.PartnerFinanceV1)
            .Where(e => !("/" + e.RoutePattern.RawText?.TrimStart('/')).StartsWith(BemAqui.BuildingBlocks.Sandbox.SandboxRoutes.Prefix, StringComparison.OrdinalIgnoreCase)) // INT-12a CA 28: o grupo do sandbox fica fora
            .ToList();
        if (routes.Count == 0)
        {
            return; // sem rota do contrato (host sem módulo de terceiros): nada a varrer.
        }

        var required = routes.SelectMany(e => e.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>())
            .Select(a => a.Policy).OfType<string>().Where(p => p.StartsWith(BemAqui.BuildingBlocks.Web.ModuleEndpoints.PermissionPolicyPrefix, StringComparison.Ordinal))
            .SelectMany(p => p[BemAqui.BuildingBlocks.Web.ModuleEndpoints.PermissionPolicyPrefix.Length..].Split('|')).ToHashSet(StringComparer.Ordinal);
        // INT-07a/07b/09a: `parties.*`, `projects.*`, `finance.view` e `finance.create` têm rota. Cada história seguinte tira da lista os escopos que passa a exigir; a lista nunca cresce.
        string[] withoutRoutesYet = ["finance.edit", "fiscal.view", "subscriptions.view", "subscriptions.edit"];
        PartnerAppRules.PartnerFinanceV1Scopes.Where(s => !required.Contains(s) && !withoutRoutesYet.Contains(s)).Should().BeEmpty("escopo de parceiro sem rota que o exija");
        required.Should().Contain(["parties.view", "parties.create", "parties.edit", "projects.view", "projects.register_external", "finance.view", "finance.create"]);
        routes.Should().NotContain(e => e.Metadata.GetMetadata<BemAqui.BuildingBlocks.Web.FirstPartyOnlyMetadata>() != null, "rota de parceiro não é só da primeira parte");
    }

    private async Task<OutboundDelivery> DeliveryAsync(Guid id)
    {
        await using var scope = await ScopeAsync();
        return await scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>().OutboundDeliveries.AsNoTracking().SingleAsync(d => d.Id == id);
    }

    private async Task RunDeliveryAsync(Guid id) =>
        await ActivatorUtilities.CreateInstance<OutboundWebhookDeliveryJob>(Factory.Services).ExecuteAsync(tenancy.TenantA.Id, new OutboundDeliveryJobArgs(id), CancellationToken.None);

    private async Task SweepAsync() =>
        await ActivatorUtilities.CreateInstance<OutboundWebhookSweepJob>(Factory.Services).ExecuteAsync(tenancy.TenantA.Id, new OutboundWebhookSweepArgs(), CancellationToken.None);

    /// <summary>
    /// CA 13 e revisão de segurança (M1, M3): só o aplicativo suspenso retém a entrega (<c>Held</c>), e a varredura a devolve à fila quando ele volta a
    /// Homologado; definição ausente (catálogo fora do ar) também retém, nunca pula de vez; sem liberação no tenant a entrega é pulada, como módulo desligado.
    /// </summary>
    [Fact]
    public async Task Entrega_do_parceiro_fica_retida_so_por_suspensao_ou_definicao_ausente_e_sem_liberacao_e_pulada()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), ("finance", true));
        var id = NewId("aviso");
        var appId = await AddPartnerAsync(id, release: true, scopes: ["finance.view"], events: ["billing_slip.issued"], webhookUrl: "https://" + id + ".test/avisos",
            secrets: new Secret(id + "-s"));
        var owner = await OwnerAsync();
        var partner = await ConnectAsync(owner, id, "finance.view");
        Guid deliveryId;
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            db.OutboundSubscriptions.Add(OutboundSubscription.Create(partner.ConnectionId, id, "https://" + id + ".test/avisos", ["billing_slip.issued"], "cifra", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
            var resource = Guid.NewGuid();
            await scope.ServiceProvider.GetRequiredService<IOutboundWebhookPublisher>().PublishAsync(new OutboundWebhookMessage("billing_slip.issued", resource, DateTimeOffset.UtcNow,
                new Dictionary<string, object?>()));
            await db.SaveChangesAsync();
            deliveryId = await (from d in db.OutboundDeliveries
                                join e in db.OutboundEvents on d.EventId equals e.Id
                                join s in db.OutboundSubscriptions on d.SubscriptionId equals s.Id
                                where e.ResourceId == resource && s.ClientId == id
                                select d.Id).SingleAsync();
        }

        // Suspenso: retida; de volta a Homologado, a varredura a devolve à fila.
        await SetStatusAsync(appId, PartnerAppStatus.Suspended);
        await RunDeliveryAsync(deliveryId);
        (await DeliveryAsync(deliveryId)).Status.Should().Be(OutboundDeliveryStatus.Held);
        await SweepAsync();
        (await DeliveryAsync(deliveryId)).Status.Should().Be(OutboundDeliveryStatus.Held, "suspenso, a varredura não solta");
        await SetStatusAsync(appId, PartnerAppStatus.Homologated);
        await SweepAsync();
        (await DeliveryAsync(deliveryId)).Status.Should().Be(OutboundDeliveryStatus.Pending);

        // Sem definição (catálogo fora do ar): retida, não pulada de vez; volta quando a definição volta.
        var state = tenancy.State<CatalogSwitch>();
        state.Down = true;
        try
        {
            await RefreshAsync();
            Apps.Find(id).Should().BeNull();
            await RunDeliveryAsync(deliveryId);
            (await DeliveryAsync(deliveryId)).Status.Should().Be(OutboundDeliveryStatus.Held, "client_id fora do Conecta e sem definição agora: retida");
        }
        finally
        {
            state.Down = false;
            await RefreshAsync();
        }

        await SweepAsync();
        (await DeliveryAsync(deliveryId)).Status.Should().Be(OutboundDeliveryStatus.Pending);

        // Sem liberação no tenant: pulada (como módulo desligado); liberar de novo não reenvia.
        await ReleaseAsync(appId, released: false);
        await RunDeliveryAsync(deliveryId);
        var skipped = await DeliveryAsync(deliveryId);
        skipped.Status.Should().Be(OutboundDeliveryStatus.Skipped, "sem liberação não fica retida");
        await ReleaseAsync(appId, released: true);
        await SweepAsync();
        (await DeliveryAsync(deliveryId)).Status.Should().Be(OutboundDeliveryStatus.Skipped);
    }

    private int ClientAuthFailures()
    {
        var cache = Factory.Services.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>();
        return cache.TryGetValue("oauth-client-fail:" + tenancy.TenantA.Id, out object? window) && window is not null
            ? (int)window.GetType().GetField("Count")!.GetValue(window)!
            : 0;
    }

    /// <summary>CA 28: nenhum aplicativo definido com o módulo liberado: 403 <c>module_not_released</c> antes de autenticar, sem contar falha nem criar linha.</summary>
    [Fact]
    public async Task Token_e_revogacao_sem_modulo_de_nenhum_aplicativo_respondem_403_antes_de_autenticar()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        var id = NewId("semmod");
        await AddPartnerAsync(id, release: true, secrets: new Secret(id + "-s"));
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, false), (ModuleCatalog.ConectaCode, false));
        try
        {
            var failures = ClientAuthFailures();
            foreach (var (clientId, secret) in new[] { (id, id + "-s"), (id, "errado"), (Apps.Conecta.ClientId, ConectaSecret), (NewId("ninguem"), "qualquer") })
            {
                var token = await BodyAsync(await RefreshAsync(Basic(clientId, secret)), HttpStatusCode.Forbidden);
                token.GetProperty("code").GetString().Should().Be("module_not_released");
                var revoke = await BodyAsync(await Basic(clientId, secret).PostAsync("/api/v1/oauth/revoke",
                    new FormUrlEncodedContent([new("token", AppClaims.RefreshPrefix + "inexistente")])), HttpStatusCode.Forbidden);
                revoke.GetProperty("code").GetString().Should().Be("module_not_released");
            }

            ClientAuthFailures().Should().Be(failures, "o portão vem antes da autenticação do cliente: não conta falha");
            (await RowsAsync(id)).Should().Be(0, "nem cria a linha do aplicativo");
        }
        finally
        {
            await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        }
    }

    /// <summary>
    /// CA 20: dois aplicativos com o mesmo <c>externalId</c> criam cada um o seu pedido de orçamento (a resposta nunca traz o id externo), e na leitura do
    /// pedido de venda por id o <c>externalId</c> de pedido de outro aplicativo sai nulo.
    /// </summary>
    [Fact]
    public async Task ExternalId_de_pedido_e_de_orcamento_de_outro_aplicativo_nunca_aparece()
    {
        await SetModulesAsync((ModuleCatalog.ConectaCode, true), ("parties", true), ("quotes", true), ("sales", true), ("catalog", true), ("inventory", true));
        var owner = await OwnerAsync();
        var customer = await BemAqui.Integration.Tests.Finance.BillingSlipFixture.CustomerAsync(owner.Client);
        var delta = await ConnectAsync(owner, "delta", "quotes.create", "parties.view", "sales.view");
        var epsilon = await ConnectAsync(owner, "epsilon", "quotes.create", "parties.view", "sales.view");
        var external = "ext-" + Guid.NewGuid().ToString("N")[..8];

        async Task<JsonElement> QuoteAsync(Connected app)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integration/quote-requests")
            {
                Content = JsonContent.Create(new { customerId = customer, externalId = external, request = "Duas portas de inox" }),
            };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            return await BodyAsync(await app.Client.SendAsync(request), HttpStatusCode.Created);
        }

        var fromDelta = await QuoteAsync(delta);
        var fromEpsilon = await QuoteAsync(epsilon);
        fromEpsilon.GetProperty("id").GetGuid().Should().NotBe(fromDelta.GetProperty("id").GetGuid(), "cada aplicativo cria o seu, nunca recebe o do outro");
        fromEpsilon.TryGetProperty("externalId", out _).Should().BeFalse();

        // Pedido de venda de epsilon com o externalId: delta lê o pedido sem o id externo; epsilon lê com ele.
        Guid orderId;
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            var epsilonApp = await db.ConnectedApps.Where(a => a.ClientId == "epsilon").Select(a => a.Id).SingleAsync();
            var location = await db.Locations.Select(l => (Guid?)l.Id).FirstOrDefaultAsync();
            if (location is null)
            {
                var created = new BemAqui.Inventory.Domain.Location { Code = "PAR-" + Guid.NewGuid().ToString("N")[..8], Name = "Loja parceiro", CreatedAt = DateTimeOffset.UtcNow };
                db.Locations.Add(created);
                location = created.Id;
            }

            var order = new BemAqui.Sales.Domain.SalesOrder
            {
                Number = "PV-PAR-" + Guid.NewGuid().ToString("N")[..8], Origin = BemAqui.Sales.Contracts.SalesOrderOrigin.Api, SourceAppId = epsilonApp,
                SourceConnectionId = epsilon.ConnectionId, SourceAppName = "epsilon", ExternalId = external, CustomerId = customer, StockLocationId = location.Value,
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            };
            db.SalesOrders.Add(order);
            await db.SaveChangesAsync();
            orderId = order.Id;
        }

        (await BodyAsync(await delta.Client.GetAsync($"/api/v1/integration/orders/{orderId}"), HttpStatusCode.OK)).GetProperty("externalId").ValueKind
            .Should().Be(JsonValueKind.Null, "pedido de outro aplicativo sai com o externalId nulo");
        (await BodyAsync(await epsilon.Client.GetAsync($"/api/v1/integration/orders/{orderId}"), HttpStatusCode.OK)).GetProperty("externalId").GetString()
            .Should().Be(external, "o dono vê o próprio id externo");
    }

    /// <summary>
    /// Revisão de segurança (B1): o limite do <c>/oauth/token</c> particiona pelo hash do <c>client_id</c> informado, exista ou não: um inexistente se
    /// comporta igual a um existente, e dois inexistentes não dividem partição. Host próprio com limite baixo (não afeta as outras suítes).
    /// </summary>
    [Fact]
    public async Task Limite_do_token_particiona_pelo_client_id_informado_exista_ou_nao()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        var limited = tenancy.Shared("parceiros-limite", b =>
        {
            b.UseSetting("Integrations:AppRateLimit:TokenPerMinute", "2");
            b.UseSetting("Integrations:AppRateLimit:TokenPerIpPerMinute", "1000");
        });
        limited.Services.GetRequiredService<ITenantResolver>().Invalidate();

        async Task<List<HttpStatusCode>> SequenceAsync(string clientId)
        {
            var statuses = new List<HttpStatusCode>();
            for (var i = 0; i < 3; i++)
            {
                using var client = limited.CreateClient();
                client.DefaultRequestHeaders.Host = HostA;
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(clientId + ":errado")));
                statuses.Add((await RefreshAsync(client)).StatusCode);
            }

            return statuses;
        }

        var known = await SequenceAsync(Apps.Conecta.ClientId);
        known.Should().Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests]);
        (await SequenceAsync(NewId("ninguem"))).Should().Equal(known, "client_id inexistente tem a sua partição, como o existente");
        (await SequenceAsync(NewId("ninguem"))).Should().Equal(known, "dois inexistentes não dividem a partição");
    }

    /// <summary>Revisão de segurança (B5): a carga da foto, a cada 30 s, não lê o logo.</summary>
    [Fact]
    public async Task Carga_da_foto_nao_le_o_logo()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var sql = CatalogPartnerAppStore.AppsQuery(scope.ServiceProvider.GetRequiredService<IPartnerAppsDb>()).ToQueryString();
        // INT-06b CA 5: a foto passa a saber se há logo (IS NOT NULL), e só isso: os bytes e o tipo continuam fora da consulta.
        var withoutPresence = System.Text.RegularExpressions.Regex.Replace(sql, @"[\w"".]*logo""? IS NOT NULL", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        sql.Should().ContainEquivalentOf("IS NOT NULL");
        withoutPresence.Should().NotContainEquivalentOf("logo").And.NotContainEquivalentOf("technical_contact");
    }

    /// <summary>Inscrição do parceiro no endereço informado e um aviso publicado para ela: devolve o id da entrega.</summary>
    private async Task<Guid> PartnerDeliveryAsync(Connected partner, string clientId, string url, string type)
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
        if (!await db.OutboundSubscriptions.AnyAsync(s => s.ConnectionId == partner.ConnectionId))
        {
            db.OutboundSubscriptions.Add(OutboundSubscription.Create(partner.ConnectionId, clientId, url, [type], "cifra", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }

        var resource = Guid.NewGuid();
        await scope.ServiceProvider.GetRequiredService<IOutboundWebhookPublisher>().PublishAsync(new OutboundWebhookMessage(type, resource, DateTimeOffset.UtcNow,
            new Dictionary<string, object?>()));
        await db.SaveChangesAsync();
        return await (from d in db.OutboundDeliveries
                      join e in db.OutboundEvents on d.EventId equals e.Id
                      join s in db.OutboundSubscriptions on d.SubscriptionId equals s.Id
                      where e.ResourceId == resource && s.ClientId == clientId
                      select d.Id).SingleAsync();
    }

    /// <summary>
    /// INT-11 CA 7 (decisão P13, revisão B3): a entrega confere o host da inscrição contra o endereço de avisos <b>atual</b> do parceiro. Mudou: retida com
    /// "Endereço de avisos mudou: autorize de novo", nada vai ao endereço antigo e a varredura não solta; voltou: solta. Escopo retirado do aplicativo: pulada.
    /// </summary>
    [Fact]
    public async Task Entrega_do_parceiro_confere_o_endereco_e_o_escopo_atuais()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), ("finance", true));
        var id = NewId("host");
        var url = "https://" + id + ".test/avisos";
        var appId = await AddPartnerAsync(id, release: true, scopes: ["finance.view"], events: ["billing_slip.issued"], webhookUrl: url, secrets: new Secret(id + "-s"));
        var partner = await ConnectAsync(await OwnerAsync(), id, "finance.view");
        var deliveryId = await PartnerDeliveryAsync(partner, id, url, "billing_slip.issued");

        await CatalogAsync(async db => (await db.PartnerApps.SingleAsync(a => a.Id == appId)).WebhookUrl = "https://novo-" + id + ".test/avisos");
        await RefreshAsync();
        await RunDeliveryAsync(deliveryId);
        var held = await DeliveryAsync(deliveryId);
        held.Status.Should().Be(OutboundDeliveryStatus.Held, "nada é enviado ao endereço antigo");
        held.LastError.Should().Be(OutboundWebhookDeliveryJob.WebhookHostChangedReason);
        await SweepAsync();
        (await DeliveryAsync(deliveryId)).Status.Should().Be(OutboundDeliveryStatus.Held, "a varredura não solta a entrega de endereço que mudou");

        await CatalogAsync(async db => (await db.PartnerApps.SingleAsync(a => a.Id == appId)).WebhookUrl = url);
        await RefreshAsync();
        await SweepAsync();
        (await DeliveryAsync(deliveryId)).Status.Should().Be(OutboundDeliveryStatus.Pending, "o endereço voltou: a entrega volta à fila");

        // Escopo do aviso retirado do aplicativo: pulada (a concessão da conexão ainda tem o escopo).
        await CatalogAsync(async db => (await db.PartnerApps.SingleAsync(a => a.Id == appId)).AllowedScopes = ["parties.view"]);
        await RefreshAsync();
        await RunDeliveryAsync(deliveryId);
        (await DeliveryAsync(deliveryId)).Status.Should().Be(OutboundDeliveryStatus.Skipped);
    }

    /// <summary>
    /// INT-11 B5 e B4 (entrega): o endereço mudou no catálogo e a foto deste processo ainda não sabe (o aviso do catálogo não chegou): a entrega recarrega a foto
    /// antes e retém, sem ir ao endereço antigo (sem esperar o aviso do catálogo nem a recarga de 30 s). Endereço que virou domínio de uma empresa depois do
    /// cadastro: pulada.
    /// </summary>
    [Fact]
    public async Task Entrega_do_parceiro_recarrega_a_foto_velha_e_confere_a_lista_proibida()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), ("finance", true));
        var id = NewId("foto");
        var url = "https://" + id + ".test/avisos";
        var appId = await AddPartnerAsync(id, release: true, scopes: ["finance.view"], events: ["billing_slip.issued"], webhookUrl: url, secrets: new Secret(id + "-s"));
        var partner = await ConnectAsync(await OwnerAsync(), id, "finance.view");
        var deliveryId = await PartnerDeliveryAsync(partner, id, url, "billing_slip.issued");

        await CatalogAsync(async db => (await db.PartnerApps.SingleAsync(a => a.Id == appId)).WebhookUrl = "https://novo-" + id + ".test/avisos");
        await RunDeliveryAsync(deliveryId);
        var held = await DeliveryAsync(deliveryId);
        held.Status.Should().Be(OutboundDeliveryStatus.Held, "a entrega recarregou a foto e não foi ao endereço antigo");
        held.LastError.Should().Be(OutboundWebhookDeliveryJob.WebhookHostChangedReason);

        // B4: o host de avisos do parceiro passa a ser domínio de uma empresa depois do cadastro.
        var other = NewId("dom");
        var domain = "empresa-" + other + ".test";
        await AddPartnerAsync(other, release: true, scopes: ["finance.view"], events: ["billing_slip.issued"], webhookUrl: "https://" + domain + "/avisos",
            secrets: new Secret(other + "-s"));
        await CatalogAsync(db =>
        {
            db.TenantDomains.Add(new TenantDomain { TenantId = tenancy.TenantB.Id, Host = domain });
            return Task.CompletedTask;
        });
        await RefreshAsync();
        var otherPartner = await ConnectAsync(await OwnerAsync(), other, "finance.view");
        var otherDelivery = await PartnerDeliveryAsync(otherPartner, other, "https://" + domain + "/avisos", "billing_slip.issued");
        await RunDeliveryAsync(otherDelivery);
        var skipped = await DeliveryAsync(otherDelivery);
        skipped.Status.Should().Be(OutboundDeliveryStatus.Skipped);
        skipped.LastError.Should().Be(OutboundWebhookDeliveryJob.ForbiddenHostReason);
    }

    /// <summary>
    /// INT-11 CA 28: sem o módulo <c>partner_apps</c>, o <c>/oauth/connect</c> e o consentimento respondem o mesmo 403 <c>module_not_released</c> para
    /// qualquer <c>client_id</c> que não é o do Conecta (conhecido, desconhecido, em Rascunho ou fora do formato): o catálogo não serve de sonda.
    /// </summary>
    [Fact]
    public async Task Sem_o_modulo_o_gate_do_oauth_responde_igual_para_qualquer_client_id_que_nao_e_o_do_conecta()
    {
        var known = NewId("gate");
        var draft = NewId("rasc");
        await AddPartnerAsync(known, release: true, secrets: new Secret(known + "-s"));
        await AddPartnerAsync(draft, release: false, status: PartnerAppStatus.Draft);
        var owner = await OwnerAsync();
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, false), (ModuleCatalog.ConectaCode, true));
        try
        {
            var bodies = new HashSet<string>(StringComparer.Ordinal);
            foreach (var clientId in new[] { known, draft, "nao-existe-" + Guid.NewGuid().ToString("N")[..6], "Fora Do Formato!" })
            {
                var request = new
                {
                    responseType = "code", clientId, redirectUri = "https://" + clientId + ".test/cb", scope = "parties.view", state = "s", codeChallenge = new string('a', 43),
                    codeChallengeMethod = "S256",
                };
                foreach (var response in new[]
                {
                    await owner.Client.PostAsJsonAsync("/api/v1/oauth/connect", new { clientId }),
                    await owner.Client.PostAsJsonAsync("/api/v1/oauth/authorize/inspect", request),
                    await owner.Client.PostAsJsonAsync("/api/v1/oauth/authorize/consent", new { request, code = (string?)null }),
                    await owner.Client.PostAsJsonAsync("/api/v1/oauth/authorize/deny", request),
                })
                {
                    var body = await BodyAsync(response, HttpStatusCode.Forbidden);
                    body.GetProperty("code").GetString().Should().Be("module_not_released", clientId);
                    bodies.Add(body.GetProperty("code").GetString() + "|" + body.GetProperty("module").GetString() + "|" + body.GetProperty("detail").GetString());
                }
            }

            bodies.Should().ContainSingle().Which.Should().StartWith("module_not_released|" + ModuleCatalog.PartnerAppsCode);
            (await owner.Client.PostAsJsonAsync("/api/v1/oauth/connect", new { pairingCode = "ABCD-2345" })).StatusCode.Should().Be(HttpStatusCode.OK, "o Conecta não muda");
        }
        finally
        {
            await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        }

        (await BodyAsync(await owner.Client.PostAsJsonAsync("/api/v1/oauth/connect", new { clientId = "nao-existe-gate" }), HttpStatusCode.Forbidden))
            .GetProperty("code").GetString().Should().Be(OAuthAuthorizeService.AppNotReleasedCode, "com o módulo, nada muda");
    }
}
