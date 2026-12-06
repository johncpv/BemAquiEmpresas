using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Authorization;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Canal falso do Mercado Livre da classe (um por fixture).</summary>
public sealed class MercadoLivreHostState
{
    internal FakeMercadoLivre Channel { get; } = new();
}

/// <summary>
/// MKT-01a CA 9 a 11, com o conector real do Mercado Livre e o servidor HTTP falso servindo as respostas saneadas da MKT-000: o caminho inteiro da base
/// (2FA no ato, PKCE, cookie de início, troca, leitura do vendedor, tokens cifrados, e-mail aos Proprietários), sem 2FA, sem cookie, com o verificador
/// errado, reautorizar com outro vendedor, erro do aplicativo sem derrubar conta, operador, conta de outro país e desconectar com a revogação falhando.
/// </summary>
public class MercadoLivreConnectTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string StartUrl = "/api/v1/marketplaces/oauth/start";
    private const string CompleteUrl = "/api/v1/marketplaces/oauth/complete";
    private const string Channel = MercadoLivreConnector.ChannelCode;

    private readonly MarketplacesHarness _h = new(tenancy, nameof(MercadoLivreConnectTests), releaseModules: true,
        b => b.ConfigureTestServices(s => s.AddHttpClient(ChannelConnectors.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => tenancy.State<MercadoLivreHostState>().Channel.Handler())));

    private FakeMercadoLivre Fake => tenancy.State<MercadoLivreHostState>().Channel;

    private sealed record Started(string State, string Cookie, string Challenge);

    private async Task ReadyAsync()
    {
        await _h.ReadyAsync();
        await _h.AppAsync(Channel, MarketplaceAppStatus.Active);
        await using var scope = _h.Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TenantModuleService>()
            .SaveAsync(tenancy.TenantA.Id, [new ModuleReleaseChange(ModuleCatalog.MercadoLivreCode, true)], null, null)).IsSuccess.Should().BeTrue();
        _h.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<Started> StartedAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var header = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(ChannelAuthorizationService.BrowserCookie + "=", StringComparison.Ordinal));
        var url = new Uri((await JsonAsync(response)).GetProperty("authorizationUrl").GetString()!);
        url.Host.Should().Be(MercadoLivreConnector.AuthorizationHost);
        var query = QueryHelpers.ParseQuery(url.Query);
        query["code_challenge_method"].ToString().Should().Be("S256");
        return new Started(query["state"].ToString(), header.Split(';')[0][(ChannelAuthorizationService.BrowserCookie.Length + 1)..], query["code_challenge"].ToString());
    }

    private static async Task<Started> StartAsync(HttpClient client) => await StartedAsync(await client.PostAsJsonAsync(StartUrl, new { channel = Channel }));

    /// <summary>A volta: o canal falso espera o verificador do desafio deste início (o que a URL de autorização levou).</summary>
    private Task<HttpResponseMessage> CompleteAsync(HttpClient client, string code, Started started, string? cookie = "")
    {
        Fake.Challenges[code] = started.Challenge;
        var request = new HttpRequestMessage(HttpMethod.Post, CompleteUrl) { Content = JsonContent.Create(new { channel = Channel, code, state = started.State }) };
        var value = cookie == string.Empty ? started.Cookie : cookie;
        if (value is not null)
        {
            request.Headers.Add("Cookie", ChannelAuthorizationService.BrowserCookie + "=" + value);
        }

        return client.SendAsync(request);
    }

    private Task<int> AccountsAsync(string seller) => _h.WithDbAsync(tenancy.TenantA, db => db.ChannelAccounts.CountAsync(a => a.Channel == Channel && a.SellerId == seller));

    private async Task<Guid> ConnectAsync(HttpClient client, string seller)
    {
        var response = await CompleteAsync(client, "ok-" + seller, await StartAsync(client));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await JsonAsync(response)).GetProperty("accountId").GetGuid();
    }

    [Fact]
    public async Task Conectar_ponta_a_ponta_com_o_conector_real_grava_a_conta_e_nada_vaza()
    {
        await ReadyAsync();
        var (_, withoutProof) = await _h.OwnerAsync(tenancy.TenantA);
        var refused = await withoutProof.PostAsJsonAsync(StartUrl, new { channel = Channel });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await JsonAsync(refused)).GetProperty("code").GetString().Should().Be("two_factor_required");

        var (userId, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var seller = FakeMercadoLivre.NewSeller();
        var started = await StartAsync(client);
        var code = "ok-" + seller;
        var completed = await CompleteAsync(client, code, started);
        var text = await completed.Content.ReadAsStringAsync();
        completed.StatusCode.Should().Be(HttpStatusCode.OK, text);
        var body = JsonDocument.Parse(text).RootElement;
        body.GetProperty("channelName").GetString().Should().Be("Mercado Livre");
        body.GetProperty("name").GetString().Should().Be("LOJAEXEMPLO", "o apelido do vendedor vira o apelido sugerido no ERP");
        var accountId = body.GetProperty("accountId").GetGuid();

        // A troca levou o verificador do desafio da URL e a credencial do aplicativo; o vendedor foi lido com o token recém-obtido.
        var exchange = Fake.Calls.Single(c => c.Uri.AbsolutePath == "/oauth/token" && c.Body.Contains("code=" + code, StringComparison.Ordinal));
        var form = QueryHelpers.ParseQuery(exchange.Body);
        Pkce.Challenge(form["code_verifier"].ToString()).Should().Be(started.Challenge);
        form["client_secret"].ToString().Should().Be(MarketplacesHarness.AppSecretCanary);
        form["redirect_uri"].ToString().Should().Be("https://integracoes.bemaquiapp.com.br/oauth/mercadolivre/callback");
        var me = Fake.Calls.Last(c => c.Uri.AbsolutePath == "/users/me");
        me.Authorization.Should().StartWith("Bearer " + FakeMercadoLivre.AccessPrefix + seller);

        var account = await _h.WithDbAsync(tenancy.TenantA, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == accountId));
        account.Status.Should().Be(ChannelAccountStatus.Connected);
        account.SellerId.Should().Be(seller);
        account.ConnectedBy.Should().Be(userId);
        var token = await _h.WithDbAsync(tenancy.TenantA, db => db.ChannelAccountTokens.AsNoTracking().SingleAsync(t => t.Id == accountId));
        (token.AccessExpiresAt - account.ConnectedAt).Should().Be(TimeSpan.FromSeconds(21600), "a validade é a da resposta saneada");
        var mails = await _h.WithDbAsync(tenancy.TenantA, db => db.EmailLogs.AsNoTracking().Where(m => m.Template == ChannelAuthorizationService.ConnectedTemplate).Select(m => m.Model).ToListAsync());
        mails.Should().Contain(m => m.Contains("Mercado Livre", StringComparison.Ordinal) && m.Contains("LOJAEXEMPLO", StringComparison.Ordinal));

        // Canário: token, renovação, code, verificador e segredo do aplicativo fora da resposta, do banco em claro, do e-mail e do log.
        var tokenAnswer = Fake.Calls.Count(c => c.Uri.AbsolutePath == "/oauth/token");
        string[] canaries = [me.Authorization![7..], code, form["code_verifier"].ToString(), MarketplacesHarness.AppSecretCanary, FakeMercadoLivre.RefreshPrefix + seller];
        var texts = new List<string> { text, token.AccessCipher, token.RefreshCipher!, _h.RenderedLogs() };
        texts.AddRange(mails);
        foreach (var t in texts)
        {
            foreach (var canary in canaries)
            {
                t.Should().NotContain(canary);
            }
        }

        tokenAnswer.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Sem_o_cookie_ou_com_o_verificador_errado_nao_conecta_e_nada_e_gravado()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var seller = FakeMercadoLivre.NewSeller();
        var first = await StartAsync(client);

        var noCookie = await CompleteAsync(client, "ok-" + seller, first, cookie: null);
        noCookie.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await JsonAsync(noCookie)).GetProperty("code").GetString().Should().Be("invalid_state");
        Fake.Calls.Should().NotContain(c => c.Body.Contains("code=ok-" + seller, StringComparison.Ordinal), "nenhuma chamada ao canal sem o cookie de início");

        // Verificador errado: o código foi emitido para o desafio de outro início; o canal recusa (invalid_grant) e nada é gravado.
        var other = await StartAsync(client);
        Fake.Challenges["ok-" + seller] = other.Challenge;
        var request = new HttpRequestMessage(HttpMethod.Post, CompleteUrl) { Content = JsonContent.Create(new { channel = Channel, code = "ok-" + seller, state = first.State }) };
        request.Headers.Add("Cookie", ChannelAuthorizationService.BrowserCookie + "=" + first.Cookie);
        var wrong = await client.SendAsync(request);
        wrong.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await JsonAsync(wrong)).GetProperty("code").GetString().Should().Be("authorization_failed");
        (await AccountsAsync(seller)).Should().Be(0);
    }

    [Fact]
    public async Task Reautorizar_com_outra_conta_do_canal_nao_muda_nada_e_diz_com_qual_conta()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var seller = FakeMercadoLivre.NewSeller();
        var accountId = await ConnectAsync(client, seller);

        var other = FakeMercadoLivre.NewSeller();
        var reauth = await StartedAsync(await client.PostAsync($"/api/v1/marketplaces/accounts/{accountId}/reauthorize", null));
        var response = await CompleteAsync(client, "ok-" + other, reauth);
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await JsonAsync(response);
        problem.GetProperty("code").GetString().Should().Be(ChannelAuthorizationService.OtherSellerCode);
        problem.GetProperty("detail").GetString().Should().Be("Esta é outra conta do canal. Reautorize com a conta LOJAEXEMPLO.");
        (await AccountsAsync(other)).Should().Be(0);
        Fake.Calls.Should().NotContain(c => c.Method == HttpMethod.Delete && c.Uri.AbsolutePath.Contains("/users/" + other + "/", StringComparison.Ordinal),
            "sem RevokesByToken: o token descartado não é revogado (achado I-2)");
    }

    [Fact]
    public async Task Erro_do_aplicativo_e_do_canal_tem_a_mensagem_da_tela_e_nao_derruba_a_conta_existente()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var seller = FakeMercadoLivre.NewSeller();
        var accountId = await ConnectAsync(client, seller);

        var app = await CompleteAsync(client, "app-" + FakeMercadoLivre.NewSeller(), await StartAsync(client));
        app.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await JsonAsync(app)).GetProperty("code").GetString().Should().Be("channel_app_refused");

        var owner = await CompleteAsync(client, "dono-" + FakeMercadoLivre.NewSeller(), await StartAsync(client));
        var ownerProblem = await JsonAsync(owner);
        ownerProblem.GetProperty("code").GetString().Should().Be(ChannelAuthorizationService.NotAccountOwnerCode);
        ownerProblem.GetProperty("detail").GetString().Should().Be("Entre no Mercado Livre com o usuário principal da conta de vendedor e tente de novo.");

        var foreignSeller = FakeMercadoLivre.NewSeller();
        var foreign = await CompleteAsync(client, "outro-" + foreignSeller, await StartAsync(client));
        foreign.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var foreignProblem = await JsonAsync(foreign);
        foreignProblem.GetProperty("code").GetString().Should().Be(ChannelAuthorizationService.SellerNotSupportedCode);
        foreignProblem.GetProperty("detail").GetString().Should().Be("Por enquanto o BemAqui conecta só contas do Mercado Livre Brasil.");
        (await AccountsAsync(foreignSeller)).Should().Be(0);

        var account = await _h.WithDbAsync(tenancy.TenantA, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == accountId));
        account.Status.Should().Be(ChannelAccountStatus.Connected, "erro do aplicativo não é erro da conta (S-1)");
    }

    [Fact]
    public async Task Desconectar_tenta_revogar_no_canal_e_a_falha_nao_bloqueia()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var seller = FakeMercadoLivre.NewSeller();
        var accountId = await ConnectAsync(client, seller);
        Fake.RevokeFails[seller] = true;

        var done = await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{accountId}/disconnect", new { name = "LOJAEXEMPLO" });
        done.StatusCode.Should().Be(HttpStatusCode.NoContent, await done.Content.ReadAsStringAsync());
        Fake.Calls.Should().Contain(c => c.Method == HttpMethod.Delete && c.Uri.AbsolutePath == "/users/" + seller + "/applications/cliente-mercadolivre");
        var account = await _h.WithDbAsync(tenancy.TenantA, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == accountId));
        account.Status.Should().Be(ChannelAccountStatus.Disconnected);
        (await _h.WithDbAsync(tenancy.TenantA, db => db.ChannelAccountTokens.AnyAsync(t => t.Id == accountId))).Should().BeFalse();
    }
}
