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
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Identity;

/// <summary>
/// INT-06b: lista de aplicativos, página do parceiro, logo, desconectar, avisos enviados e a regra B2 do catálogo, com PostgreSQL real e as tabelas reais do
/// catálogo. Prova o que é regra desta story (filtro da lista no servidor, 404 de corpo igual por <c>clientId</c>, quem conecta, desconectar, logo, isolamento
/// dos avisos, gatilhos); as três camadas por rota já são varridas por <c>EndpointAuthorizationTests</c>.
/// </summary>
public class PartnerAppScreenTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string HostA = "a.localhost";
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
    private static byte[] PngOfSize(int size) => [.. Png, .. new byte[size - Png.Length]];
    private static readonly byte[] Svg = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string NewId(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..8];

    private WebApplicationFactory<Program> Factory => tenancy.Shared("parceiros-tela", b =>
    {
        b.UseSetting("Integrations:Conecta:StartUrl", "https://conecta.test/conectar");
        b.UseSetting("Integrations:Conecta:RedirectUris:0", "https://conecta.test/oauth/callback");
        b.UseSetting("Integrations:Conecta:ClientSecretHash", Sha("segredo-do-conecta"));
        b.UseSetting("Integrations:AppRateLimit:TokenPerMinute", "100000");
        b.UseSetting("Integrations:AppRateLimit:ConsentPerMinute", "100000");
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

    private async Task<Guid> AddPartnerAsync(string clientId, bool release = true, PartnerAppStatus status = PartnerAppStatus.Homologated, string[]? scopes = null,
        string description = "", byte[]? logo = null, string? logoType = null, string? webhookUrl = null)
    {
        var app = new PartnerApp
        {
            ClientId = clientId, Name = "Parceiro " + clientId, Description = description, Logo = logo, LogoContentType = logoType, StartUrl = "https://" + clientId + ".test/iniciar",
            RedirectUris = ["https://" + clientId + ".test/cb"], WebhookUrl = webhookUrl ?? string.Empty, AllowedScopes = scopes ?? ["parties.view", "finance.view"],
            EventTypes = ["billing_slip.issued"], Status = status, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
        };
        await CatalogAsync(db =>
        {
            db.PartnerApps.Add(app);
            db.PartnerAppSecrets.Add(new PartnerAppSecret
            {
                PartnerAppId = app.Id, Environment = PartnerAppEnvironment.Production, SecretHash = Sha(clientId + "-s"), CreatedAt = DateTimeOffset.UtcNow,
            });
            if (release)
            {
                db.TenantPartnerApps.Add(new TenantPartnerApp { TenantId = tenancy.TenantA.Id, PartnerAppId = app.Id, ReleasedAt = DateTimeOffset.UtcNow });
            }

            return Task.CompletedTask;
        });
        await RefreshAsync();
        return app.Id;
    }

    private async Task SetStatusAsync(Guid partnerAppId, PartnerAppStatus status)
    {
        await CatalogAsync(async db => (await db.PartnerApps.SingleAsync(a => a.Id == partnerAppId)).Status = status);
        await RefreshAsync();
    }

    private sealed record User(Guid Id, HttpClient Client);

    /// <summary>Proprietário (<c>owner</c>) ou um grupo só com as ações dadas (<c>modulo.acao,modulo.acao</c>), com os módulos delas habilitados no grupo.</summary>
    private async Task<User> UserAsync(string grants)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "tela" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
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
                var group = new Group { Name = "INT-06b " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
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

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenancy.TenantA.Id, HostA, userId: id, stamp: stamp));
        return new User(id, client);
    }

    private sealed record Connected(Guid ConnectionId, string Token, Guid AppRowId);

    /// <summary>Conexão e token gravados direto (a linha do aplicativo nasce como no "Conectar").</summary>
    private async Task<Connected> ConnectAsync(User owner, string clientId, params string[] scopes)
    {
        var token = AppClaims.AccessPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var definition = scope.ServiceProvider.GetRequiredService<IAppDefinitions>().Find(clientId)!;
        var app = await scope.ServiceProvider.GetRequiredService<OAuthAuthorizeService>().EnsureAppAsync(definition, CancellationToken.None);
        var connection = AppConnection.Create(app.Id, owner.Id, scopes, "Loja de teste", now);
        db.AppConnections.Add(connection);
        db.AppTokens.Add(new AppToken
        {
            TokenHash = OpaqueToken.Hash(token), Kind = AppTokenKind.Access, ConnectionId = connection.Id, FamilyId = Guid.NewGuid(), CreatedAt = now, ExpiresAt = now + AppToken.AccessLifetime,
        });
        await db.SaveChangesAsync();
        return new Connected(connection.Id, token, app.Id);
    }

    private async Task<T> QueryAsync<T>(Func<TenantDbContext, Task<T>> query)
    {
        await using var scope = await ScopeAsync();
        return await query(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    private Task<int> RowsAsync(string clientId) => QueryAsync(db => db.ConnectedApps.CountAsync(a => a.ClientId == clientId));

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpClient client, HttpMethod method, string url, object? json = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (json is not null)
        {
            request.Content = JsonContent.Create(json);
        }

        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Corpo do problema sem o que varia por pedido (identificador de rastreio): o que o 404 precisa ter igual em todo caso (CA 7).</summary>
    private static string Problem(string body)
    {
        var root = JsonDocument.Parse(body).RootElement;
        return string.Join("|", new[] { "type", "title", "status", "detail", "code" }.Select(p => root.TryGetProperty(p, out var v) ? v.ToString() : "-"));
    }

    private static async Task<List<JsonElement>> ListAsync(HttpClient client)
    {
        var (status, body) = await SendAsync(client, HttpMethod.Get, "/api/v1/connected-apps");
        status.Should().Be(HttpStatusCode.OK, body);
        return [.. JsonDocument.Parse(body).RootElement.EnumerateArray().Select(e => e.Clone())];
    }

    private static string[] Ids(IEnumerable<JsonElement> items) => [.. items.Select(i => i.GetProperty("clientId").GetString()!)];

    [Fact]
    public async Task Lista_e_filtrada_no_servidor_por_permissao_modulo_liberacao_e_situacao_e_nao_cria_linha()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        var shown = NewId("vis");
        var draft = NewId("rasc");
        var notReleased = NewId("livre");
        var suspendedNoConnection = NewId("susp");
        var suspendedConnected = NewId("conn");
        var testing = NewId("test");
        await AddPartnerAsync(shown, description: "Emite cobranças para a empresa.", logo: Png, logoType: "image/png");
        await AddPartnerAsync(draft, status: PartnerAppStatus.Draft);
        await AddPartnerAsync(notReleased, release: false);
        await AddPartnerAsync(suspendedNoConnection, status: PartnerAppStatus.Suspended);
        await AddPartnerAsync(testing, status: PartnerAppStatus.Testing);
        var suspendedId = await AddPartnerAsync(suspendedConnected);
        var owner = await UserAsync("owner");
        await ConnectAsync(owner, suspendedConnected, "finance.view");
        await SetStatusAsync(suspendedId, PartnerAppStatus.Suspended);

        var items = await ListAsync(owner.Client);
        var ids = Ids(items);
        ids[0].Should().Be(Apps.Conecta.ClientId, "o Conecta vem primeiro");
        ids.Where(i => i == shown || i == suspendedConnected).Should().Equal([suspendedConnected, shown], "parceiros em ordem de nome");
        ids.Should().NotContain([draft, notReleased, suspendedNoConnection, testing], "CA 3: o filtro é do servidor");
        var card = items.Single(i => i.GetProperty("clientId").GetString() == shown);
        card.GetProperty("kind").GetString().Should().Be("partner");
        card.GetProperty("appStatus").GetString().Should().Be("Homologated");
        card.GetProperty("hasLogo").GetBoolean().Should().BeTrue();
        card.GetProperty("description").GetString().Should().Be("Emite cobranças para a empresa.");
        card.GetProperty("path").GetString().Should().Be("/app/configuracoes/integracoes/aplicativos/" + shown);
        card.GetProperty("connection").ValueKind.Should().Be(JsonValueKind.Null, "sem conexão: o cartão existe e a conexão é nula");
        var suspended = items.Single(i => i.GetProperty("clientId").GetString() == suspendedConnected);
        suspended.GetProperty("appStatus").GetString().Should().Be("Suspended");
        suspended.GetProperty("connection").GetProperty("status").GetString().Should().Be("Active");
        items.Single(i => i.GetProperty("clientId").GetString() == Apps.Conecta.ClientId).GetProperty("kind").GetString().Should().Be("first_party");
        (await RowsAsync(shown)).Should().Be(0, "INT-06a-2 CA 8: listar não cria a linha do aplicativo");

        // Por permissão: o Conecta com conecta.view ou settings.view; parceiro só com partner_apps.view (D2).
        var conectaOnly = await UserAsync("conecta.view");
        Ids(await ListAsync(conectaOnly.Client)).Should().Equal([Apps.Conecta.ClientId]);
        var settingsOnly = await UserAsync("settings.view");
        Ids(await ListAsync(settingsOnly.Client)).Should().Equal([Apps.Conecta.ClientId], "quem só tem settings.view não vê parceiro");
        var partnersOnly = await UserAsync("partner_apps.view");
        var partnerIds = Ids(await ListAsync(partnersOnly.Client));
        partnerIds.Should().NotContain(Apps.Conecta.ClientId).And.Contain([shown, suspendedConnected]);
        (await SendAsync((await UserAsync("parties.view")).Client, HttpMethod.Get, "/api/v1/connected-apps")).Status.Should().Be(HttpStatusCode.Forbidden);

        // Módulo partner_apps desligado no tenant: nenhum parceiro na lista, o Conecta segue.
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, false));
        Ids(await ListAsync(owner.Client)).Should().Equal([Apps.Conecta.ClientId]);
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true));
    }

    [Fact]
    public async Task Pagina_traz_o_que_pode_e_o_que_nao_sera_concedido_sem_criar_linha_nem_expor_segredo()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        var id = NewId("pag");
        await AddPartnerAsync(id, description: "Emite cobranças.", webhookUrl: "https://" + id + ".test/avisos/chave-interna-123");
        var owner = await UserAsync("owner");
        var (status, body) = await SendAsync(owner.Client, HttpMethod.Get, "/api/v1/connected-apps/partners/" + id);
        status.Should().Be(HttpStatusCode.OK, body);
        var page = JsonDocument.Parse(body).RootElement;
        page.GetProperty("name").GetString().Should().Be("Parceiro " + id);
        page.GetProperty("configured").GetBoolean().Should().BeTrue();
        page.GetProperty("requiresPairing").GetBoolean().Should().BeFalse();
        page.GetProperty("allowedScopes").EnumerateArray().Select(s => s.GetProperty("scope").GetString()).Should().BeEquivalentTo(["parties.view", "finance.view"]);
        page.GetProperty("notHeld").GetArrayLength().Should().Be(0);
        page.GetProperty("connection").ValueKind.Should().Be(JsonValueKind.Null);
        (await RowsAsync(id)).Should().Be(0, "abrir a página não cria a linha do aplicativo");

        // Quem vê só tem finance.view: o que ele não tem aparece como "não será concedido", calculado no servidor.
        var viewer = await UserAsync("partner_apps.view,finance.view");
        var limited = JsonDocument.Parse((await SendAsync(viewer.Client, HttpMethod.Get, "/api/v1/connected-apps/partners/" + id)).Body).RootElement;
        limited.GetProperty("allowedScopes").EnumerateArray().Select(s => s.GetProperty("scope").GetString()).Should().Equal(["finance.view"]);
        limited.GetProperty("notHeld").EnumerateArray().Select(s => s.GetProperty("scope").GetString()).Should().Equal(["parties.view"]);

        // Nunca na resposta: retorno, início, endereço de avisos (nem o caminho), segredo, hash, contato técnico, motivo interno.
        var everything = body + (await SendAsync(owner.Client, HttpMethod.Get, "/api/v1/connected-apps")).Body;
        foreach (var forbidden in new[] { ".test", "chave-interna", Sha(id + "-s"), "redirectUris", "startUrl", "webhookUrl", "secret", "hash", "technical", "statusReason" })
        {
            everything.Should().NotContainEquivalentOf(forbidden);
        }
    }

    [Fact]
    public async Task Aplicativo_nao_visivel_responde_404_de_corpo_igual_na_pagina_no_logo_no_desconectar_e_nos_avisos()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        var visible = NewId("ok");
        var draft = NewId("rasc");
        var notReleased = NewId("livre");
        var suspendedNoConnection = NewId("susp");
        await AddPartnerAsync(visible, logo: Png, logoType: "image/png");
        await AddPartnerAsync(draft, status: PartnerAppStatus.Draft, logo: Png, logoType: "image/png");
        await AddPartnerAsync(notReleased, release: false, logo: Png, logoType: "image/png");
        await AddPartnerAsync(suspendedNoConnection, status: PartnerAppStatus.Suspended, logo: Png, logoType: "image/png");
        var testing = NewId("teste");
        var certifying = NewId("homol");
        var otherTenant = NewId("outra");
        await AddPartnerAsync(testing, status: PartnerAppStatus.Testing, logo: Png, logoType: "image/png");
        await AddPartnerAsync(certifying, status: PartnerAppStatus.Certifying, logo: Png, logoType: "image/png");
        var otherId = await AddPartnerAsync(otherTenant, release: false, logo: Png, logoType: "image/png");
        await CatalogAsync(db =>
        {
            db.TenantPartnerApps.Add(new TenantPartnerApp { TenantId = tenancy.TenantB.Id, PartnerAppId = otherId, ReleasedAt = DateTimeOffset.UtcNow });
            return Task.CompletedTask;
        });
        var owner = await UserAsync("owner");
        var hidden = new[] { NewId("ninguem"), Apps.Conecta.ClientId, draft, notReleased, suspendedNoConnection, testing, certifying, otherTenant, "A_B!", new string('x', 80) };

        var bodies = new HashSet<string>();
        foreach (var id in hidden)
        {
            foreach (var (method, suffix) in new[]
            {
                (HttpMethod.Get, string.Empty), (HttpMethod.Get, "/logo"), (HttpMethod.Post, "/disconnect"), (HttpMethod.Get, "/webhooks/summary"), (HttpMethod.Get, "/webhooks/deliveries"),
                (HttpMethod.Get, "/webhooks/deliveries/" + Guid.NewGuid()), (HttpMethod.Post, "/webhooks/deliveries/" + Guid.NewGuid() + "/resend"),
            })
            {
                var (status, body) = await SendAsync(owner.Client, method, "/api/v1/connected-apps/partners/" + Uri.EscapeDataString(id) + suffix);
                status.Should().Be(HttpStatusCode.NotFound, method + " " + suffix + " de " + id + ": " + body);
                bodies.Add(Problem(body));
            }
        }

        bodies.Should().ContainSingle("o corpo do 404 é o mesmo em todos os casos e rotas: " + string.Join(" || ", bodies));
        bodies.Single().Should().Contain("Aplicativo não encontrado.");
        (await SendAsync(owner.Client, HttpMethod.Get, "/api/v1/connected-apps/partners/" + visible)).Status.Should().Be(HttpStatusCode.OK);

        // Módulo partner_apps desligado: a rota do parceiro responde a tela padrão, não 404.
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, false));
        var (closed, closedBody) = await SendAsync(owner.Client, HttpMethod.Get, "/api/v1/connected-apps/partners/" + visible);
        closed.Should().Be(HttpStatusCode.Forbidden);
        JsonDocument.Parse(closedBody).RootElement.GetProperty("code").GetString().Should().Be("module_not_released");
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true));
    }

    [Fact]
    public async Task Conectar_e_desconectar_parceiro_exigem_settings_edit_e_partner_apps_edit_e_o_conecta_segue_so_com_settings_edit()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        var id = NewId("quem");
        await AddPartnerAsync(id);
        var owner = await UserAsync("owner");
        var onlySettings = await UserAsync("settings.view,settings.edit,partner_apps.view,conecta.view");
        var request = new { clientId = id };

        var denied = await SendAsync(onlySettings.Client, HttpMethod.Post, "/api/v1/oauth/connect", request);
        denied.Status.Should().Be(HttpStatusCode.Forbidden, denied.Body);
        JsonDocument.Parse(denied.Body).RootElement.GetProperty("code").GetString().Should().Be("forbidden");
        (await RowsAsync(id)).Should().Be(0, "recusado antes de qualquer gravação");
        (await SendAsync(onlySettings.Client, HttpMethod.Post, "/api/v1/oauth/authorize/inspect", new { clientId = id, responseType = "code" })).Status.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(onlySettings.Client, HttpMethod.Post, "/api/v1/oauth/authorize/deny", new { clientId = id, responseType = "code" })).Status.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(onlySettings.Client, HttpMethod.Post, "/api/v1/oauth/authorize/consent", new { request = new { clientId = id, responseType = "code" }, code = "000000" }))
            .Status.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(onlySettings.Client, HttpMethod.Post, "/api/v1/connected-apps/partners/" + id + "/disconnect")).Status.Should().Be(HttpStatusCode.Forbidden);

        // O Conecta continua só com settings.edit (a conferência nova não vale para ele).
        var conecta = await SendAsync(onlySettings.Client, HttpMethod.Post, "/api/v1/oauth/connect", new { pairingCode = "ABCD-2345" });
        conecta.Status.Should().Be(HttpStatusCode.OK, conecta.Body);

        var allowed = await SendAsync(owner.Client, HttpMethod.Post, "/api/v1/oauth/connect", request);
        allowed.Status.Should().Be(HttpStatusCode.OK, allowed.Body);
        JsonDocument.Parse(allowed.Body).RootElement.GetProperty("redirectUrl").GetString().Should().StartWith("https://" + id + ".test/iniciar?");
        (await RowsAsync(id)).Should().Be(1, "a linha do parceiro nasce no Conectar");
    }

    [Fact]
    public async Task Sem_partner_apps_edit_aplicativo_desconhecido_nao_liberado_e_em_rascunho_respondem_igual_no_oauth()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        var draft = NewId("rasc");
        var notReleased = NewId("livre");
        await AddPartnerAsync(draft, status: PartnerAppStatus.Draft);
        await AddPartnerAsync(notReleased, release: false);
        var onlySettings = await UserAsync("settings.view,settings.edit,partner_apps.view,conecta.view");
        var ids = new[] { NewId("ninguem"), draft, notReleased };

        // Permissão só é conferida depois da disponibilidade: quem não pode editar parceiro não distingue "existe mas não está liberado" de "não existe".
        var routes = new (string Name, string Url, Func<string, object> Body)[]
        {
            ("connect", "/api/v1/oauth/connect", id => new { clientId = id }),
            ("inspect", "/api/v1/oauth/authorize/inspect", id => new { clientId = id, responseType = "code" }),
            ("deny", "/api/v1/oauth/authorize/deny", id => new { clientId = id, responseType = "code" }),
            ("consent", "/api/v1/oauth/authorize/consent", id => new { request = new { clientId = id, responseType = "code" }, code = "000000" }),
        };
        foreach (var (name, url, body) in routes)
        {
            var answers = new HashSet<string>();
            foreach (var id in ids)
            {
                var (status, text) = await SendAsync(onlySettings.Client, HttpMethod.Post, url, body(id));
                answers.Add((int)status + " " + System.Text.RegularExpressions.Regex.Replace(text, @"""(traceId|requestId)""\s*:\s*""[^""]*""", string.Empty));
            }

            answers.Should().ContainSingle(name + ": desconhecido, em rascunho e não liberado respondem igual: " + string.Join(" || ", answers));
            answers.Single().Should().Contain(OAuthAuthorizeService.AppNotReleasedCode);
        }
    }

    [Fact]
    public async Task Desconectar_revoga_com_os_tokens_audita_notifica_vale_suspenso_e_a_rota_por_id_e_so_do_conecta()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        var id = NewId("desc");
        await AddPartnerAsync(id);
        var owner = await UserAsync("owner");
        var watcher = await UserAsync("owner");
        var connected = await ConnectAsync(owner, id, "finance.view");
        var url = "/api/v1/connected-apps/partners/" + id;

        // A rota antiga por id é só do Conecta: conexão de parceiro responde 404, e nada muda.
        (await SendAsync(owner.Client, HttpMethod.Post, $"/api/v1/connected-apps/{connected.ConnectionId}/revoke")).Status.Should().Be(HttpStatusCode.NotFound);
        (await QueryAsync(db => db.AppConnections.AsNoTracking().SingleAsync(c => c.Id == connected.ConnectionId))).Status.Should().Be(AppConnectionStatus.Active);

        var done = await SendAsync(owner.Client, HttpMethod.Post, url + "/disconnect");
        done.Status.Should().Be(HttpStatusCode.NoContent, done.Body);
        var connection = await QueryAsync(db => db.AppConnections.AsNoTracking().SingleAsync(c => c.Id == connected.ConnectionId));
        connection.Status.Should().Be(AppConnectionStatus.Revoked);
        connection.RevokedReason.Should().StartWith("Desconectada por ");
        (await QueryAsync(db => db.AppTokens.AsNoTracking().Where(t => t.ConnectionId == connected.ConnectionId).AllAsync(t => t.RevokedAt != null))).Should().BeTrue("tokens revogados na mesma gravação");
        var audit = await QueryAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.EntityId == connected.ConnectionId.ToString() && a.Action == "AppConnectionRevoked").ToListAsync());
        audit.Should().ContainSingle().Which.UserId.Should().Be(owner.Id);
        (await QueryAsync(db => db.Notifications.AnyAsync(n => n.UserId == watcher.Id && n.Title.StartsWith("Parceiro " + id + ": Desconectada por")))).Should().BeTrue("os Proprietários são notificados");
        var outbox = await QueryAsync(db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.EndsWith("AppConnectionRevoked")).ToListAsync());
        outbox.Should().Contain(m => m.Payload.Contains(connected.ConnectionId.ToString(), StringComparison.Ordinal), "o aviso app.disconnected sai pelo evento da conexão");

        var again = await SendAsync(owner.Client, HttpMethod.Post, url + "/disconnect");
        again.Status.Should().Be(HttpStatusCode.Conflict, again.Body);
        JsonDocument.Parse(again.Body).RootElement.GetProperty("code").GetString().Should().Be("app_connection_revoked");
        var page = JsonDocument.Parse((await SendAsync(owner.Client, HttpMethod.Get, url)).Body).RootElement;
        page.GetProperty("connection").GetProperty("status").GetString().Should().Be("Revoked", "a página mostra a última conexão, desconectada");

        // Aplicativo Suspenso com conexão viva: desconectar vale (reduz acesso); depois some (suspenso sem conexão viva).
        var suspendedId = NewId("susp");
        var suspendedApp = await AddPartnerAsync(suspendedId);
        await ConnectAsync(owner, suspendedId, "finance.view");
        await SetStatusAsync(suspendedApp, PartnerAppStatus.Suspended);
        (await SendAsync(owner.Client, HttpMethod.Get, "/api/v1/connected-apps/partners/" + suspendedId)).Status.Should().Be(HttpStatusCode.OK);
        (await SendAsync(owner.Client, HttpMethod.Post, "/api/v1/connected-apps/partners/" + suspendedId + "/disconnect")).Status.Should().Be(HttpStatusCode.NoContent);
        (await SendAsync(owner.Client, HttpMethod.Get, "/api/v1/connected-apps/partners/" + suspendedId)).Status.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Logo_so_sai_em_png_ou_jpeg_com_cabecalhos_e_svg_ou_sem_logo_respondem_o_mesmo_404()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true));
        var png = NewId("png");
        var svg = NewId("svg");
        var none = NewId("sem");
        var fake = NewId("falso");
        await AddPartnerAsync(png, logo: Png, logoType: "image/png");
        await AddPartnerAsync(svg, logo: Svg, logoType: "image/svg+xml");
        await AddPartnerAsync(none);
        await AddPartnerAsync(fake, logo: Svg, logoType: "image/png");
        var atCap = NewId("teto");
        var overCap = NewId("grande");
        await AddPartnerAsync(atCap, logo: PngOfSize(1024 * 1024), logoType: "image/png");
        await AddPartnerAsync(overCap, logo: PngOfSize(1024 * 1024 + 1), logoType: "image/png");
        var owner = await UserAsync("owner");

        using var ok = await owner.Client.GetAsync($"/api/v1/connected-apps/partners/{png}/logo");
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        ok.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        (await ok.Content.ReadAsByteArrayAsync()).Should().Equal(Png);
        ok.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        ok.Headers.GetValues("Content-Security-Policy").Should().Equal("default-src 'none'; sandbox");
        ok.Headers.CacheControl!.Private.Should().BeTrue();
        ok.Headers.CacheControl.MaxAge.Should().Be(TimeSpan.FromSeconds(300));
        ok.Headers.ETag.Should().NotBeNull();

        using var again = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/connected-apps/partners/{png}/logo");
        again.Headers.IfNoneMatch.Add(ok.Headers.ETag!);
        using var notModified = await owner.Client.SendAsync(again);
        notModified.StatusCode.Should().Be(HttpStatusCode.NotModified);

        var bodies = new HashSet<string>();
        foreach (var id in new[] { svg, none, fake, NewId("ninguem") })
        {
            var (status, body) = await SendAsync(owner.Client, HttpMethod.Get, $"/api/v1/connected-apps/partners/{id}/logo");
            status.Should().Be(HttpStatusCode.NotFound, id);
            bodies.Add(Problem(body));
        }

        (await SendAsync(owner.Client, HttpMethod.Get, $"/api/v1/connected-apps/partners/{atCap}/logo")).Status.Should().Be(HttpStatusCode.OK, "1 MiB exato ainda sai");
        var (overStatus, overBody) = await SendAsync(owner.Client, HttpMethod.Get, $"/api/v1/connected-apps/partners/{overCap}/logo");
        overStatus.Should().Be(HttpStatusCode.NotFound, "acima do teto de 1 MiB é tratado como sem logo");
        bodies.Add(Problem(overBody));
        bodies.Should().ContainSingle("SVG, tipo falso, sem logo e desconhecido respondem igual");
        (await SendAsync((await UserAsync("settings.view")).Client, HttpMethod.Get, $"/api/v1/connected-apps/partners/{png}/logo")).Status.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Avisos_enviados_do_parceiro_sao_so_dele_o_endereco_sai_so_com_o_host_e_reenviar_exige_partner_apps_edit()
    {
        await SetModulesAsync((ModuleCatalog.PartnerAppsCode, true), (ModuleCatalog.ConectaCode, true), ("finance", true));
        var a = NewId("ava");
        var b = NewId("avb");
        await AddPartnerAsync(a, scopes: ["finance.view"]);
        await AddPartnerAsync(b, scopes: ["finance.view"]);
        var owner = await UserAsync("owner");
        var connA = await ConnectAsync(owner, a, "finance.view");
        var connB = await ConnectAsync(owner, b, "finance.view");
        Guid subA;
        Guid subB;
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            db.OutboundSubscriptions.Add(OutboundSubscription.Create(connA.ConnectionId, a, "https://" + a + ".test/avisos/caminho-interno", ["billing_slip.issued"], "cifra", DateTimeOffset.UtcNow));
            db.OutboundSubscriptions.Add(OutboundSubscription.Create(connB.ConnectionId, b, "https://" + b + ".test/avisos", ["billing_slip.issued"], "cifra", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
            subA = await db.OutboundSubscriptions.Where(s => s.ConnectionId == connA.ConnectionId).Select(s => s.Id).SingleAsync();
            subB = await db.OutboundSubscriptions.Where(s => s.ConnectionId == connB.ConnectionId).Select(s => s.Id).SingleAsync();
        }

        Guid deliveryA;
        Guid deliveryB;
        await using (var scope = await ScopeAsync())
        {
            var service = scope.ServiceProvider.GetRequiredService<OutboundSubscriptionService>();
            deliveryA = (await service.TestAsync(subA, a)).Value;
            deliveryB = (await service.TestAsync(subB, b)).Value;
        }

        var summary = await SendAsync(owner.Client, HttpMethod.Get, $"/api/v1/connected-apps/partners/{a}/webhooks/summary");
        summary.Status.Should().Be(HttpStatusCode.OK, summary.Body);
        var root = JsonDocument.Parse(summary.Body).RootElement;
        root.GetProperty("connected").GetBoolean().Should().BeTrue();
        root.GetProperty("url").GetString().Should().Be(a + ".test", "só o host");
        summary.Body.Should().NotContain("caminho-interno");

        var list = JsonDocument.Parse((await SendAsync(owner.Client, HttpMethod.Get, $"/api/v1/connected-apps/partners/{a}/webhooks/deliveries")).Body).RootElement;
        list.GetProperty("page").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Should().Equal([deliveryA], "só as entregas do aplicativo da página");

        // Entrega de outro aplicativo (e do Conecta) pedida pela página de A: 404.
        foreach (var url in new[] { $"/webhooks/deliveries/{deliveryB}" })
        {
            (await SendAsync(owner.Client, HttpMethod.Get, $"/api/v1/connected-apps/partners/{a}{url}")).Status.Should().Be(HttpStatusCode.NotFound);
        }

        (await SendAsync(owner.Client, HttpMethod.Post, $"/api/v1/connected-apps/partners/{a}/webhooks/deliveries/{deliveryB}/resend")).Status.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(owner.Client, HttpMethod.Get, $"/api/v1/connected-apps/partners/{a}/webhooks/deliveries/{deliveryA}")).Status.Should().Be(HttpStatusCode.OK);
        (await SendAsync(owner.Client, HttpMethod.Get, $"/api/v1/outbound-webhooks/deliveries/{deliveryA}")).Status.Should().Be(HttpStatusCode.NotFound, "a rota do Conecta não vê aviso de parceiro");

        // Reenviar exige partner_apps.edit; só ver não basta.
        var viewer = await UserAsync("partner_apps.view");
        (await SendAsync(viewer.Client, HttpMethod.Get, $"/api/v1/connected-apps/partners/{a}/webhooks/summary")).Status.Should().Be(HttpStatusCode.OK);
        var resend = await SendAsync(viewer.Client, HttpMethod.Post, $"/api/v1/connected-apps/partners/{a}/webhooks/deliveries/{deliveryA}/resend");
        resend.Status.Should().Be(HttpStatusCode.Forbidden, resend.Body);
        var detail = JsonDocument.Parse((await SendAsync(viewer.Client, HttpMethod.Get, $"/api/v1/connected-apps/partners/{a}/webhooks/deliveries/{deliveryA}")).Body).RootElement;
        detail.GetProperty("delivery").GetProperty("canResend").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Catalogo_nao_troca_o_client_id_e_so_apaga_aplicativo_em_rascunho_que_nunca_saiu_dele()
    {
        var homologated = NewId("homol");
        var draft = NewId("rasc");
        var promoted = NewId("promo");
        await AddPartnerAsync(homologated, release: false);
        await AddPartnerAsync(draft, release: false, status: PartnerAppStatus.Draft);
        await AddPartnerAsync(promoted, release: false, status: PartnerAppStatus.Draft);

        // client_id imutável: UPDATE que o muda falha; as outras colunas continuam editáveis.
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            var outro = NewId("outro");
            await FluentActions.Awaiting(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE catalog.partner_apps SET client_id = {outro} WHERE client_id = {homologated}"))
                .Should().ThrowAsync<Exception>().Where(e => (e.InnerException ?? e).Message.Contains("client_id", StringComparison.Ordinal));
            (await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE catalog.partner_apps SET name = 'Novo nome' WHERE client_id = {homologated}")).Should().Be(1);
        }

        // Apagar o Homologado falha; um Rascunho que já teve a situação mudada também; o Rascunho nunca promovido passa.
        await FluentActions.Awaiting(() => CatalogAsync(async db => db.PartnerApps.Remove(await db.PartnerApps.SingleAsync(x => x.ClientId == homologated))))
            .Should().ThrowAsync<DbUpdateException>().Where(e => e.InnerException!.Message.Contains("Aplicativo parceiro não é apagado: mude a situação para Suspenso.", StringComparison.Ordinal));
        // O banco grava a data da mudança de situação (ninguém grava StatusChangedAt): Rascunho -> Homologado -> Rascunho continua sem poder ser apagado,
        // e a data não volta a nulo.
        Guid promotedId;
        await using (var idScope = Factory.Services.CreateAsyncScope())
        {
            promotedId = await idScope.ServiceProvider.GetRequiredService<CatalogDbContext>().PartnerApps.AsNoTracking().Where(x => x.ClientId == promoted).Select(x => x.Id).SingleAsync();
        }

        await SetStatusAsync(promotedId, PartnerAppStatus.Homologated);
        await SetStatusAsync(promotedId, PartnerAppStatus.Draft);
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            (await db.PartnerApps.AsNoTracking().Where(x => x.ClientId == promoted).Select(x => x.StatusChangedAt).SingleAsync()).Should().NotBeNull();
            await FluentActions.Awaiting(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE catalog.partner_apps SET status_changed_at = NULL WHERE client_id = {promoted}"))
                .Should().ThrowAsync<Exception>().Where(e => (e.InnerException ?? e).Message.Contains("não volta a ficar vazia", StringComparison.Ordinal));
            await FluentActions.Awaiting(() => db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM catalog.partner_apps WHERE client_id = {promoted}"))
                .Should().ThrowAsync<Exception>().Where(e => (e.InnerException ?? e).Message.Contains("não é apagado", StringComparison.Ordinal));
            await FluentActions.Awaiting(() => db.Database.ExecuteSqlRawAsync("TRUNCATE catalog.partner_apps CASCADE"))
                .Should().ThrowAsync<Exception>().Where(e => (e.InnerException ?? e).Message.Contains("não é apagado", StringComparison.Ordinal));
        }

        await CatalogAsync(async db =>
        {
            var row = await db.PartnerApps.SingleAsync(x => x.ClientId == draft);
            db.PartnerAppSecrets.RemoveRange(db.PartnerAppSecrets.Where(s => s.PartnerAppId == row.Id));
            await db.SaveChangesAsync();
            db.PartnerApps.Remove(row);
        });
        await using var check = Factory.Services.CreateAsyncScope();
        var catalog = check.ServiceProvider.GetRequiredService<CatalogDbContext>();
        (await catalog.PartnerApps.AnyAsync(x => x.ClientId == draft)).Should().BeFalse();
        (await catalog.PartnerApps.CountAsync(x => x.ClientId == homologated || x.ClientId == promoted)).Should().Be(2);
    }

    [Fact]
    public void Textos_da_conexao_usam_o_nome_do_aplicativo_e_o_do_conecta_sai_identico_ao_de_antes()
    {
        var now = DateTimeOffset.UtcNow;
        var connection = AppConnection.Create(Guid.NewGuid(), Guid.NewGuid(), ["finance.view"], null, now);
        connection.Revoke(AppConnectionReason.CredentialReuse, "x", null, now);

        AppConnectService.Texts(connection, "Paula").Should().Be(("Desconectada por segurança", "O Conecta usou uma credencial antiga. Conecte de novo."));
        AppConnectService.Texts(connection, "Paula", "Aplicativo Exemplo").Reason.Should().Be("O Aplicativo Exemplo usou uma credencial antiga. Conecte de novo.");
        OAuthAuthorizeService.IntentUsedMessageFor("Conecta").Should().Be(OAuthAuthorizeService.IntentUsedMessage);
        OAuthAuthorizeService.IntentUsedMessageFor("Aplicativo Exemplo").Should().Be("Este pedido de conexão já foi usado. Comece de novo em Integrações → Aplicativo Exemplo.");
    }
}
