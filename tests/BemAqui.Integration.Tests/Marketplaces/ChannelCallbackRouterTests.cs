using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Marketplaces;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Authorization;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Contadores do host da classe: escopos de tenant abertos durante uma requisição ao host de integrações e leituras do tenant pelo roteador.</summary>
public sealed class RouterCounters
{
    private int _scopes;
    private int _finds;

    public int Scopes => Volatile.Read(ref _scopes);

    public int Finds => Volatile.Read(ref _finds);

    public void Scope() => Interlocked.Increment(ref _scopes);

    public void Find() => Interlocked.Increment(ref _finds);
}

/// <summary>
/// MKT-00c1: o roteador central da volta da autorização, com o conector de teste e dois tenants. Os três tipos de host, a volta válida (302 para a rota de tela
/// do host do tenant sob o domínio da plataforma, sem abrir banco de tenant, sem consumir o <c>state</c> e sem gravar), as voltas inválidas (a mesma página de
/// erro, sem redirecionar), o tenant só com domínio próprio, os parâmetros de destino, o erro do canal, a repetição e a troca de navegador, o limite de taxa
/// e o canário de <c>code</c> e <c>state</c> no log.
/// </summary>
public class ChannelCallbackRouterTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string IntegrationsHost = "integracoes.bemaquiapp.com.br";
    private const string CompleteUrl = "/api/v1/marketplaces/oauth/complete";
    private const string StartUrl = "/api/v1/marketplaces/oauth/start";

    private readonly MarketplacesHarness _h = new(tenancy, nameof(ChannelCallbackRouterTests), releaseModules: true, b => Router(b, tenancy, perMinute: 1000));

    /// <summary>Host com o limite do roteador baixo e o sufixo da plataforma trocado (CA 6 e 11).</summary>
    private readonly MarketplacesHarness _limited = new(tenancy, nameof(ChannelCallbackRouterTests) + "-limite", releaseModules: true, b =>
    {
        Router(b, tenancy, perMinute: 2);
        b.UseSetting("Marketplaces:PlatformDomain", "outro-dominio.com.br");
    });

    private static void Router(IWebHostBuilder builder, TenancyFixture tenancy, int perMinute)
    {
        builder.UseSetting("Marketplaces:CallbackRouterEnabled", "true");
        builder.UseSetting("Marketplaces:CallbackRouterPerMinute", perMinute.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.ConfigureTestServices(s =>
        {
            var counters = tenancy.State<RouterCounters>();
            s.AddSingleton<ITenantScopeFactory>(sp => new CountingScopes(ActivatorUtilities.CreateInstance<TenantScopeFactory>(sp), sp.GetRequiredService<IHttpContextAccessor>(), counters));
            s.AddSingleton<ITenantDirectory>(sp => new CountingDirectory(sp.GetRequiredService<BemAqui.Platform.Infrastructure.Catalog.CatalogTenantResolver>(), sp.GetRequiredService<IHttpContextAccessor>(), counters));
        });
    }

    private RouterCounters Counters => tenancy.State<RouterCounters>();

    private async Task ReadyAsync()
    {
        await _h.ReadyAsync();
        await _h.AppAsync(MarketplacesHarness.TestChannel, MarketplaceAppStatus.Active);
        await _h.EnsurePlatformHostAsync(tenancy.TenantA);
    }

    private static HttpClient ClientFor(WebApplicationFactory<Program> factory, string host)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        client.DefaultRequestHeaders.Host = host;
        return client;
    }

    private HttpClient Router() => ClientFor(_h.Factory, IntegrationsHost);

    private OAuthStateCodec Codec => _h.Factory.Services.GetRequiredService<OAuthStateCodec>();

    private string StateFor(Guid tenantId, string channel = MarketplacesHarness.TestChannel, TimeSpan? lifetime = null) =>
        Codec.Create(tenantId, Guid.CreateVersion7(), channel, DateTimeOffset.UtcNow + (lifetime ?? TimeSpan.FromMinutes(10)));

    private static string Callback(string query, string channel = MarketplacesHarness.TestChannel) => "/oauth/" + channel + "/callback?" + query;

    private static string Q(string value) => Uri.EscapeDataString(value);

    private static async Task<string> ExpectErrorPageAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Headers.Location.Should().BeNull("a página de erro nunca redireciona");
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Be(ChannelCallbackErrorPage.Html, "a mesma página em todo caso recusado, sem dado da requisição");
        return body;
    }

    private static async Task<(string Url, string State, string Cookie)> StartAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync(StartUrl, new { channel = MarketplacesHarness.TestChannel });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var header = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(ChannelAuthorizationService.BrowserCookie + "=", StringComparison.Ordinal));
        var url = new Uri((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("authorizationUrl").GetString()!);
        return (url.AbsoluteUri, QueryHelpers.ParseQuery(url.Query)["state"].ToString(), header.Split(';')[0][(ChannelAuthorizationService.BrowserCookie.Length + 1)..]);
    }

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient client, Uri location, string? cookie)
    {
        var query = QueryHelpers.ParseQuery(location.Query);
        var request = new HttpRequestMessage(HttpMethod.Post, CompleteUrl)
        {
            Content = JsonContent.Create(new { channel = query["channel"].ToString(), code = query["code"].ToString(), state = query["state"].ToString() }),
        };
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", ChannelAuthorizationService.BrowserCookie + "=" + cookie);
        }

        return client.SendAsync(request);
    }

    [Fact]
    public async Task Host_de_integracoes_so_tem_a_volta_e_a_volta_nao_existe_nos_outros_hosts()
    {
        await ReadyAsync();
        var router = Router();
        foreach (var path in new[] { "/api/v1/me", "/api/v1/public/tenant-context", "/health/live", "/webhooks/inter/abc", "/api/v1/platform/tenants", "/oauth/test", "/oauth/test/callback/x" })
        {
            (await router.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.NotFound, path);
        }

        (await router.PostAsync(Callback("code=x&state=y"), null)).StatusCode.Should().Be(HttpStatusCode.NotFound, "só GET");
        await ExpectErrorPageAsync(await router.GetAsync(Callback("code=x&state=y")));

        // Nos hosts de tenant (o do domínio da plataforma e o próprio) e no da plataforma, a rota do roteador não existe.
        var state = StateFor(tenancy.TenantA.Id);
        foreach (var host in new[] { MarketplacesHarness.PlatformHostOf(tenancy.TenantA), tenancy.TenantA.Domains.First().Host, "plataforma.bemaquiapp.com.br" })
        {
            var response = await ClientFor(_h.Factory, host).GetAsync(Callback("code=ok%3AS1&state=" + Q(state)));
            response.StatusCode.Should().Be(HttpStatusCode.NotFound, host);
            response.Headers.Location.Should().BeNull();
        }
    }

    [Fact]
    public void A_rota_e_anonima_fora_do_OpenAPI_e_com_a_politica_propria()
    {
        var endpoint = _h.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == ChannelCallbackRouter.Pattern);
        endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>().Should().NotBeNull();
        endpoint.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>()!.ExcludeFromDescription.Should().BeTrue();
        endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()!.PolicyName.Should().Be(ChannelCallbackRouter.RateLimitPolicy);
    }

    [Fact]
    public async Task Volta_valida_redireciona_para_a_rota_de_tela_sem_abrir_banco_de_tenant_sem_consumir_e_sem_gravar()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var started = await StartAsync(client);
        var hash = OAuthStateCodec.Hash(started.State);
        var accounts = await _h.WithDbAsync(tenancy.TenantA, db => db.ChannelAccounts.CountAsync());
        var states = await _h.WithDbAsync(tenancy.TenantA, db => db.OAuthStates.CountAsync());
        var scopes = Counters.Scopes;

        var code = "ok:S" + Guid.NewGuid().ToString("N")[..12];
        var response = await Router().GetAsync(Callback("code=" + Q(code) + "&state=" + Q(started.State)));

        response.StatusCode.Should().Be(HttpStatusCode.Found);
        var location = response.Headers.Location!;
        location.Scheme.Should().Be("https");
        location.Host.Should().Be(MarketplacesHarness.PlatformHostOf(tenancy.TenantA));
        location.AbsolutePath.Should().Be(ChannelCallbackRouter.ReturnPath, "rota de tela, nunca da API");
        var query = QueryHelpers.ParseQuery(location.Query);
        query.Keys.Should().BeEquivalentTo("channel", "code", "state");
        query["channel"].ToString().Should().Be(MarketplacesHarness.TestChannel);
        query["code"].ToString().Should().Be(code);
        query["state"].ToString().Should().Be(started.State);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        response.Headers.GetValues("Referrer-Policy").Single().Should().Be("no-referrer");
        response.Headers.Contains("Set-Cookie").Should().BeFalse("o roteador não tem cookie");

        Counters.Scopes.Should().Be(scopes, "o roteador não abre banco de tenant");
        var row = await _h.WithDbAsync(tenancy.TenantA, db => db.OAuthStates.AsNoTracking().SingleAsync(s => s.StateHash == hash));
        row.UsedAt.Should().BeNull("o state é consumido só pela conclusão, no host do tenant");
        (await _h.WithDbAsync(tenancy.TenantA, db => db.OAuthStates.CountAsync())).Should().Be(states);
        (await _h.WithDbAsync(tenancy.TenantA, db => db.ChannelAccounts.CountAsync())).Should().Be(accounts);
        _h.Connector.Exchanges.ContainsKey(code).Should().BeFalse("o roteador não troca o código");
    }

    [Fact]
    public async Task Volta_da_autorizacao_do_dono_do_aplicativo_vai_para_a_tela_da_plataforma()
    {
        // MKT-000b1: o state da plataforma ("Criar usuário de teste") volta para Canais de venda no host da plataforma, da configuração; sem abrir banco de tenant.
        await ReadyAsync();
        var owner = _h.Factory.Services.GetRequiredService<BemAqui.Platform.Application.Marketplaces.MarketplaceOwnerStateCodec>();
        var expires = DateTimeOffset.UtcNow.AddMinutes(10);
        var state = owner.CreateState(Guid.CreateVersion7(), MarketplacesHarness.TestChannel, BemAqui.Platform.Application.Marketplaces.MarketplaceOwnerStateCodec.NewNonce(), expires);
        var scopes = Counters.Scopes;

        var response = await Router().GetAsync(Callback("code=" + Q("ok:dono") + "&state=" + Q(state)));
        response.StatusCode.Should().Be(HttpStatusCode.Found);
        var location = response.Headers.Location!;
        location.Scheme.Should().Be("https");
        location.Host.Should().Be("plataforma.bemaquiapp.com.br");
        location.AbsolutePath.Should().Be(ChannelCallbackRouter.OwnerReturnPath);
        var query = QueryHelpers.ParseQuery(location.Query);
        query["code"].ToString().Should().Be("ok:dono");
        query["state"].ToString().Should().Be(state);
        Counters.Scopes.Should().Be(scopes, "a volta do dono não abre banco de tenant");

        // Erro do canal: só o código neutro. State do dono de outro canal ou vencido: a página de erro.
        var denied = await Router().GetAsync(Callback("error=access_denied&error_description=" + Q("<b>x</b>") + "&state=" + Q(state)));
        denied.Headers.Location!.Query.Should().Contain("error=access_denied").And.NotContain("error_description");
        var other = owner.CreateState(Guid.CreateVersion7(), MarketplacesHarness.NoPkceChannel, BemAqui.Platform.Application.Marketplaces.MarketplaceOwnerStateCodec.NewNonce(), expires);
        await ExpectErrorPageAsync(await Router().GetAsync(Callback("code=ok%3AS1&state=" + Q(other))));
        var expired = owner.CreateState(Guid.CreateVersion7(), MarketplacesHarness.TestChannel, BemAqui.Platform.Application.Marketplaces.MarketplaceOwnerStateCodec.NewNonce(),
            DateTimeOffset.UtcNow.AddSeconds(-1));
        await ExpectErrorPageAsync(await Router().GetAsync(Callback("code=ok%3AS1&state=" + Q(expired))));
    }

    [Fact]
    public async Task Destino_so_do_catalogo_e_sob_o_dominio_da_plataforma()
    {
        await ReadyAsync();
        var router = Router();

        // Tenant B só tem o domínio próprio (b.localhost): página de erro, sem redirecionar.
        (await _h.WithCatalogAsync(db => db.TenantDomains.CountAsync(d => d.TenantId == tenancy.TenantB.Id && d.Host.EndsWith(".bemaquiapp.com.br")))).Should().Be(0);
        await ExpectErrorPageAsync(await router.GetAsync(Callback("code=ok%3AS1&state=" + Q(StateFor(tenancy.TenantB.Id)))));

        // Parâmetro de destino na requisição: nada da requisição decide o destino; a volta é recusada.
        var state = StateFor(tenancy.TenantA.Id);
        foreach (var extra in new[] { "redirect_uri=https%3A%2F%2Foutro.example%2F", "next=%2F%2Foutro.example", "return_to=https%3A%2F%2Foutro.example", "host=outro.example" })
        {
            await ExpectErrorPageAsync(await router.GetAsync(Callback("code=ok%3AS1&state=" + Q(state) + "&" + extra)));
        }

        // State com host embutido (assinado com o mesmo propósito, mas fora da forma): recusado.
        var protector = _h.Factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(OAuthStateCodec.Purpose).ToTimeLimitedDataProtector();
        var withHost = protector.Protect(string.Join('|', tenancy.TenantA.Id.ToString("N"), Guid.CreateVersion7().ToString("N"), "test", new string('a', 43), "outro.example"),
            DateTimeOffset.UtcNow.AddMinutes(10));
        await ExpectErrorPageAsync(await router.GetAsync(Callback("code=ok%3AS1&state=" + Q(withHost))));

        // Código repetido na consulta: recusado (nunca escolhe um dos dois).
        await ExpectErrorPageAsync(await router.GetAsync(Callback("code=a&code=b&state=" + Q(state))));
    }

    [Fact]
    public async Task State_invalido_vencido_de_outro_canal_ou_de_tenant_inexistente_ou_suspenso_da_a_mesma_pagina()
    {
        await ReadyAsync();
        var router = Router();
        var valid = StateFor(tenancy.TenantA.Id);
        var tampered = valid[..^4] + (valid[^4] == 'A' ? "B" : "A") + valid[^3..];
        string[] states =
        [
            tampered,
            StateFor(tenancy.TenantA.Id, lifetime: TimeSpan.FromMinutes(-1)),
            StateFor(tenancy.TenantA.Id, MarketplacesHarness.NoPkceChannel),
            StateFor(Guid.CreateVersion7()),
        ];

        var bodies = new List<string>();
        foreach (var state in states)
        {
            bodies.Add(await ExpectErrorPageAsync(await router.GetAsync(Callback("code=ok%3AS1&state=" + Q(state)))));
        }

        bodies.Distinct().Should().ContainSingle("a mesma resposta nos quatro casos");

        await tenancy.SetStatusAsync(tenancy.TenantA.Id, suspended: true);
        try
        {
            _h.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
            await ExpectErrorPageAsync(await router.GetAsync(Callback("code=ok%3AS1&state=" + Q(valid))));
        }
        finally
        {
            await tenancy.SetStatusAsync(tenancy.TenantA.Id, suspended: false);
            _h.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        }

        (await router.GetAsync(Callback("code=ok%3AS1&state=" + Q(valid)))).StatusCode.Should().Be(HttpStatusCode.Found, "com o tenant ativo de novo, a volta passa");
    }

    [Fact]
    public async Task Erro_do_canal_segue_com_codigo_neutro_sem_refletir_texto_do_canal()
    {
        await ReadyAsync();
        var router = Router();
        var state = StateFor(tenancy.TenantA.Id);
        const string Html = "<script>alert('canal')</script><b>Recusado</b>";

        var denied = await router.GetAsync(Callback("error=access_denied&error_description=" + Q(Html) + "&state=" + Q(state)));
        denied.StatusCode.Should().Be(HttpStatusCode.Found);
        denied.Headers.Location!.Query.Should().Be("?channel=test&error=access_denied");

        var other = await router.GetAsync(Callback("error=" + Q("<i>x</i>") + "&error_description=" + Q(Html) + "&state=" + Q(state)));
        other.StatusCode.Should().Be(HttpStatusCode.Found);
        other.Headers.Location!.Query.Should().Be("?channel=test&error=channel_error");
        foreach (var location in new[] { denied.Headers.Location!.OriginalString, other.Headers.Location!.OriginalString })
        {
            location.Should().NotContainAny("script", "Recusado", "<", "%3C");
        }

        // Erro com state inválido: a página de erro, sem redirecionar e sem o texto do canal.
        var page = await ExpectErrorPageAsync(await router.GetAsync(Callback("error=access_denied&error_description=" + Q(Html) + "&state=x")));
        page.Should().NotContain("Recusado");
    }

    [Fact]
    public async Task Respostas_sem_cache_sem_referer_e_code_e_state_fora_do_log()
    {
        await ReadyAsync();
        var router = Router();
        var state = StateFor(tenancy.TenantA.Id);
        var code = "ok:CANARIO" + Guid.NewGuid().ToString("N")[..10];

        var found = await router.GetAsync(Callback("code=" + Q(code) + "&state=" + Q(state)));
        found.StatusCode.Should().Be(HttpStatusCode.Found);
        var refused = await router.GetAsync(Callback("code=" + Q(code) + "&state=" + Q(state[..^2])));
        await ExpectErrorPageAsync(refused);
        foreach (var response in new[] { found, refused })
        {
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            response.Headers.GetValues("Referrer-Policy").Single().Should().Be("no-referrer");
        }

        refused.Headers.GetValues("Content-Security-Policy").Single().Should().Be(ChannelCallbackErrorPage.ContentSecurityPolicy);

        var logs = _h.RenderedLogs();
        logs.Should().NotContain(code).And.NotContain(Q(code)).And.NotContain(state).And.NotContain(state[..40]);
        logs.Should().Contain("/oauth/test/callback", "o log grava o caminho, sem a consulta");
    }

    [Fact]
    public async Task Repetir_a_volta_ou_abrir_em_outro_navegador_so_o_primeiro_complete_com_o_cookie_tem_efeito()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var router = Router();

        var first = await StartAsync(client);
        var code = "ok:S" + Guid.NewGuid().ToString("N")[..12];
        var location = (await router.GetAsync(Callback("code=" + Q(code) + "&state=" + Q(first.State)))).Headers.Location!;
        var done = await CompleteAsync(client, location, first.Cookie);
        done.StatusCode.Should().Be(HttpStatusCode.OK, await done.Content.ReadAsStringAsync());

        // A mesma volta de novo: o roteador redireciona de novo, mas a conclusão recusa (uso único no host do tenant).
        var again = await router.GetAsync(Callback("code=" + Q(code) + "&state=" + Q(first.State)));
        again.StatusCode.Should().Be(HttpStatusCode.Found);
        var repeated = await CompleteAsync(client, again.Headers.Location!, first.Cookie);
        repeated.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await repeated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(ChannelAuthorizationService.InvalidStateCode);

        // Outro navegador (sem o cookie de início, ou com o de outro início): o roteador redireciona, a conclusão recusa e nada é conectado.
        var second = await StartAsync(client);
        var other = await StartAsync(client);
        var code2 = "ok:S" + Guid.NewGuid().ToString("N")[..12];
        var location2 = (await router.GetAsync(Callback("code=" + Q(code2) + "&state=" + Q(second.State)))).Headers.Location!;
        foreach (var cookie in new[] { null, other.Cookie })
        {
            var refused = await CompleteAsync(client, location2, cookie);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>();
            problem.GetProperty("code").GetString().Should().Be(ChannelAuthorizationService.InvalidStateCode);
            problem.GetProperty("browser").GetBoolean().Should().BeTrue();
        }

        _h.Connector.Exchanges.ContainsKey(code2).Should().BeFalse();
    }

    [Fact]
    public async Task Sufixo_trocado_recusa_e_a_rajada_recebe_429_antes_de_ler_o_catalogo()
    {
        await ReadyAsync();
        await _limited.ReadyAsync();
        var router = ClientFor(_limited.Factory, IntegrationsHost);
        var state = _limited.Factory.Services.GetRequiredService<OAuthStateCodec>().Create(tenancy.TenantA.Id, Guid.CreateVersion7(), "test", DateTimeOffset.UtcNow.AddMinutes(10));
        var url = Callback("code=ok%3AS1&state=" + Q(state));

        // Com o domínio da plataforma trocado, o host do tenant fica fora do sufixo: página de erro, sem redirecionar (CA 6).
        await ExpectErrorPageAsync(await router.GetAsync(url));
        await ExpectErrorPageAsync(await router.GetAsync(url));
        var finds = Counters.Finds;

        var limited = await router.GetAsync(url);
        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        limited.Headers.Location.Should().BeNull();
        Counters.Finds.Should().Be(finds, "o 429 sai antes de qualquer leitura do catálogo");
    }

    /// <summary>Conta os escopos de tenant abertos durante uma requisição ao host de integrações.</summary>
    private sealed class CountingScopes(ITenantScopeFactory inner, IHttpContextAccessor http, RouterCounters counters) : ITenantScopeFactory
    {
        public Task<AsyncServiceScope> CreateScopeAsync(TenantInfo tenant, CancellationToken cancellationToken = default)
        {
            if (string.Equals(http.HttpContext?.Request.Host.Host, IntegrationsHost, StringComparison.OrdinalIgnoreCase))
            {
                counters.Scope();
            }

            return inner.CreateScopeAsync(tenant, cancellationToken);
        }
    }

    /// <summary>Conta as leituras do tenant feitas pelo roteador (no host de integrações).</summary>
    private sealed class CountingDirectory(ITenantDirectory inner, IHttpContextAccessor http, RouterCounters counters) : ITenantDirectory
    {
        public Task<IReadOnlyList<TenantInfo>> GetActiveAsync(CancellationToken cancellationToken = default) => inner.GetActiveAsync(cancellationToken);

        public Task<TenantInfo?> FindAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            if (string.Equals(http.HttpContext?.Request.Host.Host, IntegrationsHost, StringComparison.OrdinalIgnoreCase))
            {
                counters.Find();
            }

            return inner.FindAsync(tenantId, cancellationToken);
        }
    }
}
