using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Authorization;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00b1: "Conectar conta" com o conector de teste. 2FA no ato, <c>state</c> assinado de uso único, PKCE <c>S256</c>, cookie de início, troca do código,
/// leitura do vendedor, índice do catálogo, tokens cifrados, evento, auditoria e e-mail aos Proprietários; e o canário de token, código, state, verificador e
/// segredo do aplicativo em resposta, banco, outbox, auditoria, e-mail e log.
/// </summary>
public class ChannelAuthorizationTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string StartUrl = "/api/v1/marketplaces/oauth/start";
    private const string CompleteUrl = "/api/v1/marketplaces/oauth/complete";

    private readonly MarketplacesHarness _h = new(tenancy, nameof(ChannelAuthorizationTests), releaseModules: true);

    private sealed record Started(Uri Url, string State, string Cookie, string CookieHeader, string? Challenge);

    private static string NewSeller() => "S" + Guid.NewGuid().ToString("N")[..12];

    private async Task ReadyAsync()
    {
        await _h.ReadyAsync();
        await _h.AppAsync(MarketplacesHarness.TestChannel, MarketplaceAppStatus.Active);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private static async Task<Started> StartAsync(HttpClient client, string channel = MarketplacesHarness.TestChannel)
    {
        var response = await client.PostAsJsonAsync(StartUrl, new { channel });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var header = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(ChannelAuthorizationService.BrowserCookie + "=", StringComparison.Ordinal));
        var url = new Uri((await JsonAsync(response)).GetProperty("authorizationUrl").GetString()!);
        var query = QueryHelpers.ParseQuery(url.Query);
        return new Started(url, query["state"].ToString(), header.Split(';')[0][(ChannelAuthorizationService.BrowserCookie.Length + 1)..], header,
            query.TryGetValue("code_challenge", out var challenge) ? challenge.ToString() : null);
    }

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient client, string code, string state, string? cookie, string channel = MarketplacesHarness.TestChannel)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, CompleteUrl) { Content = JsonContent.Create(new { channel, code, state }) };
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", ChannelAuthorizationService.BrowserCookie + "=" + cookie);
        }

        return client.SendAsync(request);
    }

    private Task<int> AccountsAsync(Tenant tenant, string seller) => _h.WithDbAsync(tenant, db => db.ChannelAccounts.CountAsync(a => a.SellerId == seller));

    private async Task<MarketplaceSellerIndexEntry?> IndexAsync(string seller)
    {
        await using var scope = _h.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().MarketplaceSellerIndex.AsNoTracking()
            .FirstOrDefaultAsync(s => s.SellerId == seller && s.Status == MarketplaceSellerStatus.Active);
    }

    [Fact]
    public async Task Conectar_com_2FA_PKCE_e_cookie_grava_conta_e_tokens_cifrados_avisa_os_Proprietarios_e_nada_vaza()
    {
        await ReadyAsync();
        var (ownerId, withoutProof) = await _h.OwnerAsync(tenancy.TenantA);

        // CA 8: sem a prova recente do 2FA, a resposta padrão e nada gravado.
        var before = await _h.WithDbAsync(tenancy.TenantA, db => db.OAuthStates.CountAsync());
        var refused = await withoutProof.PostAsJsonAsync(StartUrl, new { channel = MarketplacesHarness.TestChannel });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(refused)).Should().Be("two_factor_required");
        (await _h.WithDbAsync(tenancy.TenantA, db => db.OAuthStates.CountAsync())).Should().Be(before);

        var (userId, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var started = await StartAsync(client);

        // CA 9 e 10: URL só no host do conector, retorno do cadastro, desafio S256; só os hashes do state e do cookie no banco, o verificador cifrado.
        started.Url.Host.Should().Be(TestConnector.AuthorizationHost);
        var query = QueryHelpers.ParseQuery(started.Url.Query);
        query["redirect_uri"].ToString().Should().Be("https://integracoes.bemaquiapp.com.br/oauth/test/callback");
        query["code_challenge_method"].ToString().Should().Be("S256");
        started.Challenge.Should().NotBeNullOrEmpty();
        var row = await _h.WithDbAsync(tenancy.TenantA, db => db.OAuthStates.AsNoTracking().SingleAsync(s => s.StateHash == OAuthStateCodec.Hash(started.State)));
        row.UserId.Should().Be(userId);
        (row.ExpiresAt - row.CreatedAt).Should().Be(TimeSpan.FromMinutes(10));
        row.BrowserBindingHash.Should().Be(OAuthStateCodec.Hash(started.Cookie));
        row.PkceVerifierCipher.Should().NotBeNullOrEmpty();

        // CA 11: o cookie de início é HttpOnly, Secure, SameSite=Lax, preso ao caminho da conclusão e vale 10 minutos.
        var cookie = started.CookieHeader.ToLowerInvariant();
        cookie.Should().Contain("httponly").And.Contain("secure").And.Contain("samesite=lax").And.Contain("path=/api/v1/marketplaces/oauth/complete").And.Contain("max-age=600");

        // CA 13: conclusão pela tela de retorno, com a sessão do mesmo usuário e o mesmo navegador.
        var seller = NewSeller();
        var code = "ok:" + seller;
        var completed = await CompleteAsync(client, code, started.State, started.Cookie);
        var completedText = await completed.Content.ReadAsStringAsync();
        completed.StatusCode.Should().Be(HttpStatusCode.OK, completedText);
        var body = JsonDocument.Parse(completedText).RootElement;
        body.GetProperty("name").GetString().Should().Be("Loja Teste");
        body.GetProperty("channelName").GetString().Should().Be("Canal de teste");
        var accountId = body.GetProperty("accountId").GetGuid();

        // CA 10: a troca levou o verificador cujo S256 é o desafio da URL, e a credencial do aplicativo foi aplicada pelo serviço de tokens.
        var seen = _h.Connector.Exchanges[code];
        Pkce.Challenge(seen.Verifier!).Should().Be(started.Challenge);
        seen.Body.Should().Contain("client_secret=" + MarketplacesHarness.AppSecretCanary).And.Contain("client_id=cliente-test");
        seen.SellerAuthorization.Should().Be("Bearer " + TestConnector.AccessCanary + seller, "o vendedor é lido com o token recém-obtido, por autenticador");

        // Conta Connected, com o ambiente de origem (S-6), as três chaves desligadas e os tokens cifrados com a conta como item.
        var account = await _h.WithDbAsync(tenancy.TenantA, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == accountId));
        account.Status.Should().Be(ChannelAccountStatus.Connected);
        account.SellerId.Should().Be(seller);
        account.ConnectedBy.Should().Be(userId);
        account.OriginEnvironment.Should().NotBeNullOrEmpty();
        (account.ImportOrdersEnabled || account.PublishStockEnabled || account.PublishPriceEnabled).Should().BeFalse();
        var token = await _h.WithDbAsync(tenancy.TenantA, db => db.ChannelAccountTokens.AsNoTracking().SingleAsync(t => t.Id == accountId));
        (token.AccessExpiresAt - account.ConnectedAt).Should().Be(TimeSpan.FromHours(6), "a validade é a da resposta do canal");
        var stored = await _h.WithDbAsync(tenancy.TenantA, db => db.OAuthStates.AsNoTracking().SingleAsync(s => s.Id == row.Id));
        stored.UsedAt.Should().NotBeNull();
        (await IndexAsync(seller))!.AccountId.Should().Be(accountId);

        // CA 6: o canário (tokens, código, state, verificador, segredo do aplicativo) não aparece em resposta, banco em claro, outbox, auditoria, e-mail nem log.
        string[] canaries = [TestConnector.AccessCanary + seller, TestConnector.RefreshCanary + seller, code, started.State, seen.Verifier!, MarketplacesHarness.AppSecretCanary];
        var texts = new List<string> { completedText, token.AccessCipher, token.RefreshCipher!, row.PkceVerifierCipher! };
        texts.AddRange(await _h.WithDbAsync(tenancy.TenantA, db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains("ChannelAccount")).Select(m => m.Payload).ToListAsync()));
        var audit = await _h.WithDbAsync(tenancy.TenantA, db => db.AuditEntries.AsNoTracking().Where(e => e.EntityId == accountId.ToString()).ToListAsync());
        audit.Should().Contain(e => e.UserId == userId, "conectar é de pessoa, com quem e quando");
        texts.AddRange(audit.Select(e => e.Changes ?? string.Empty));
        var mails = await _h.WithDbAsync(tenancy.TenantA, db => db.EmailLogs.AsNoTracking().Where(m => m.Template == ChannelAuthorizationService.ConnectedTemplate).ToListAsync());
        texts.AddRange(mails.Select(m => m.Model));
        texts.Add(_h.RenderedLogs());
        foreach (var text in texts)
        {
            foreach (var canary in canaries)
            {
                text.Should().NotContain(canary);
            }
        }

        // CA 18: e-mail aos Proprietários pela fila, sem id interno nem link de ação.
        var ownerEmail = await _h.WithDbAsync(tenancy.TenantA, db => db.Set<BemAqui.Identity.Domain.User>().Where(u => u.Id == ownerId).Select(u => u.Email).SingleAsync());
        var mine = mails.Where(m => m.To == ownerEmail).Should().ContainSingle().Subject;
        mine.Model.Should().Contain("Loja Teste").And.Contain("Canal de teste").And.NotContain(accountId.ToString()).And.NotContain("http");
        var outbox = await _h.WithDbAsync(tenancy.TenantA, db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains("ChannelAccountConnected")).Select(m => m.Payload).ToListAsync());
        outbox.Should().Contain(p => p.Contains(accountId.ToString(), StringComparison.Ordinal));

        // CA 14: o mesmo state de novo não tem efeito e não chama o canal.
        var again = await CompleteAsync(client, "ok:" + NewSeller(), started.State, started.Cookie);
        again.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Code(await JsonAsync(again)).Should().Be("invalid_state");

        // Mesma conta na mesma empresa (CA 15): "Esta conta já está conectada." com o caminho do detalhe.
        var second = await StartAsync(client);
        var duplicate = await CompleteAsync(client, code, second.State, second.Cookie);
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await JsonAsync(duplicate);
        Code(problem).Should().Be("account_already_connected");
        problem.GetProperty("accountId").GetGuid().Should().Be(accountId);
        (await AccountsAsync(tenancy.TenantA, seller)).Should().Be(1);
    }

    [Fact]
    public async Task Sem_o_cookie_de_inicio_ou_com_o_de_outro_inicio_nao_conclui_e_nada_e_gravado()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var first = await StartAsync(client);
        var other = await StartAsync(client);
        var seller = NewSeller();

        foreach (var cookie in new[] { null, other.Cookie, "x" })
        {
            var refused = await CompleteAsync(client, "ok:" + seller, first.State, cookie);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var problem = await JsonAsync(refused);
            Code(problem).Should().Be("invalid_state");
            problem.GetProperty("detail").GetString().Should().Be("Conclua a conexão no mesmo navegador em que começou.");
        }

        _h.Connector.Exchanges.Keys.Should().NotContain("ok:" + seller, "nenhuma chamada ao canal");
        (await AccountsAsync(tenancy.TenantA, seller)).Should().Be(0);

        // Nada foi consumido: no mesmo navegador, a conexão conclui.
        (await CompleteAsync(client, "ok:" + seller, first.State, first.Cookie)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task State_usado_vencido_adulterado_de_outro_usuario_tenant_ou_canal_da_a_mesma_resposta_e_a_corrida_tem_um_vencedor()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var (_, otherUser) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var (_, otherTenant) = await _h.OwnerAsync(tenancy.TenantB, recentTwoFactor: true);

        async Task RefusedAsync(HttpClient who, string state, string cookie, string channel = MarketplacesHarness.TestChannel)
        {
            var seller = NewSeller();
            var response = await CompleteAsync(who, "ok:" + seller, state, cookie, channel);
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
            Code(await JsonAsync(response)).Should().Be("invalid_state");
            _h.Connector.Exchanges.Keys.Should().NotContain("ok:" + seller);
            (await AccountsAsync(tenancy.TenantA, seller)).Should().Be(0);
            (await AccountsAsync(tenancy.TenantB, seller)).Should().Be(0);
        }

        // Usado.
        var used = await StartAsync(client);
        (await CompleteAsync(client, "ok:" + NewSeller(), used.State, used.Cookie)).StatusCode.Should().Be(HttpStatusCode.OK);
        await RefusedAsync(client, used.State, used.Cookie);

        // Vencido.
        var expired = await StartAsync(client);
        await _h.WithDbAsync(tenancy.TenantA, db => db.OAuthStates.Where(s => s.StateHash == OAuthStateCodec.Hash(expired.State))
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        await RefusedAsync(client, expired.State, expired.Cookie);

        // Adulterado.
        var tampered = await StartAsync(client);
        var flipped = (tampered.State[10] == 'A' ? 'B' : 'A').ToString();
        await RefusedAsync(client, tampered.State[..10] + flipped + tampered.State[11..], tampered.Cookie);

        // De outro usuário (com o cookie do dono do início), de outro tenant e de outro canal.
        var stolen = await StartAsync(client);
        await RefusedAsync(otherUser, stolen.State, stolen.Cookie);
        await RefusedAsync(otherTenant, stolen.State, stolen.Cookie);
        await RefusedAsync(client, stolen.State, stolen.Cookie, MarketplacesHarness.NoPkceChannel);

        // Corrida: duas conclusões simultâneas do mesmo state, um vencedor.
        var race = await StartAsync(client);
        var seller = NewSeller();
        var results = await Task.WhenAll(CompleteAsync(client, "ok:" + seller, race.State, race.Cookie), CompleteAsync(client, "ok:" + seller, race.State, race.Cookie));
        results.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.BadRequest]);
        (await AccountsAsync(tenancy.TenantA, seller)).Should().Be(1);
    }

    [Fact]
    public async Task Vendedor_ativo_em_outra_empresa_e_recusado_sem_dizer_qual_e_o_token_novo_e_descartado_sem_revogar()
    {
        await ReadyAsync();
        var (_, a) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var (_, b) = await _h.OwnerAsync(tenancy.TenantB, recentTwoFactor: true);
        var seller = NewSeller();
        var first = await StartAsync(a);
        (await CompleteAsync(a, "ok:" + seller, first.State, first.Cookie)).StatusCode.Should().Be(HttpStatusCode.OK);

        var started = await StartAsync(b);
        var refused = await CompleteAsync(b, "ok:" + seller, started.State, started.Cookie);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await JsonAsync(refused);
        Code(problem).Should().Be("seller_in_other_company");
        problem.GetProperty("detail").GetString().Should().Be(
            "Esta conta do Canal de teste já está conectada a outra empresa no BemAqui. Uma conta só pode ficar em uma empresa. Se a conta é sua, fale com o suporte.");
        problem.GetRawText().Should().NotContain("Empresa A").And.NotContain(tenancy.TenantA.Id.ToString());
        _h.Connector.Revoked.Should().NotContain(seller, "I-2: o conector não revoga por token; revogar derrubaria a conexão legítima da outra empresa");
        (await AccountsAsync(tenancy.TenantB, seller)).Should().Be(0);
        (await IndexAsync(seller))!.TenantId.Should().Be(tenancy.TenantA.Id);
    }

    [Fact]
    public async Task Conector_que_revoga_por_token_revoga_o_descartado_e_falha_de_rede_vira_canal_indisponivel()
    {
        await ReadyAsync();
        var (_, a) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var (_, b) = await _h.OwnerAsync(tenancy.TenantB, recentTwoFactor: true);
        _h.Connector.RevokesByToken = true;
        try
        {
            // Outra empresa: com a capability, o token novo é revogado.
            var seller = NewSeller();
            var first = await StartAsync(a);
            (await CompleteAsync(a, "ok:" + seller, first.State, first.Cookie)).StatusCode.Should().Be(HttpStatusCode.OK);
            var started = await StartAsync(b);
            Code(await JsonAsync(await CompleteAsync(b, "ok:" + seller, started.State, started.Cookie))).Should().Be("seller_in_other_company");
            _h.Connector.Revoked.Should().Contain(seller);

            // M-2: rede que cai na leitura do vendedor é 503 channel_unavailable e o token descartado é revogado (a capability está ligada).
            var net = await StartAsync(a);
            var sellerNet = await CompleteAsync(a, "sellernet", net.State, net.Cookie);
            sellerNet.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            Code(await JsonAsync(sellerNet)).Should().Be("channel_unavailable");
            _h.Connector.Revoked.Should().Contain("sellernet");
        }
        finally
        {
            _h.Connector.RevokesByToken = false;
        }

        // Sem a capability, a mesma falha de leitura só descarta o token.
        var again = await StartAsync(b);
        var plain = await CompleteAsync(b, "sellernet", again.State, again.Cookie);
        Code(await JsonAsync(plain)).Should().Be("channel_unavailable");
        _h.Connector.Revoked.Count(s => s == "sellernet").Should().Be(1, "sem a capability, o segundo descarte não revoga");

        // M-2: rede que cai na troca do código.
        var swap = await StartAsync(b);
        var swapResponse = await CompleteAsync(b, "netfail:" + NewSeller(), swap.State, swap.Cookie);
        swapResponse.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        Code(await JsonAsync(swapResponse)).Should().Be("channel_unavailable");
    }

    [Fact]
    public async Task Duas_conclusoes_do_mesmo_vendedor_na_mesma_empresa_terminam_com_uma_conta_e_o_indice_apontando_para_ela()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        await _h.WithDbAsync(tenancy.TenantA, async db =>
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE OR REPLACE FUNCTION marketplaces.test_slow() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN IF NEW.seller_id LIKE 'SLOW%' THEN PERFORM pg_sleep(1.5); END IF; RETURN NEW; END $$;
                DROP TRIGGER IF EXISTS test_slow ON marketplaces.channel_accounts;
                CREATE TRIGGER test_slow BEFORE INSERT ON marketplaces.channel_accounts FOR EACH ROW EXECUTE FUNCTION marketplaces.test_slow();
                """);
            return 0;
        });
        try
        {
            var seller = "SLOW" + NewSeller();
            var one = await StartAsync(client);
            var two = await StartAsync(client);

            // I-1: os dois passam da leitura da conta e da reserva; um grava primeiro e o outro cai no índice de vendedor do tenant.
            var results = await Task.WhenAll(CompleteAsync(client, "ok:" + seller, one.State, one.Cookie), CompleteAsync(client, "ok:" + seller, two.State, two.Cookie));
            var texts = await Task.WhenAll(results.Select(r => r.Content.ReadAsStringAsync()));
            results.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1, string.Join(" | ", texts));
            var winner = JsonDocument.Parse(texts[Array.FindIndex(results, r => r.StatusCode == HttpStatusCode.OK)]).RootElement.GetProperty("accountId").GetGuid();
            var loser = JsonDocument.Parse(texts[Array.FindIndex(results, r => r.StatusCode != HttpStatusCode.OK)]).RootElement;
            loser.GetProperty("code").GetString().Should().Be("account_already_connected");
            loser.GetProperty("accountId").GetGuid().Should().Be(winner);

            (await AccountsAsync(tenancy.TenantA, seller)).Should().Be(1);
            (await IndexAsync(seller))!.AccountId.Should().Be(winner, "a reserva não pode ser solta nem apontar para a conta que perdeu");
        }
        finally
        {
            await _h.WithDbAsync(tenancy.TenantA, db => db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS test_slow ON marketplaces.channel_accounts;"));
        }
    }

    [Fact]
    public async Task Aplicativo_recusado_levanta_um_alerta_por_canal_sem_segredo_e_so_entao_diz_que_fomos_avisados()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var started = await StartAsync(client);
        var response = await CompleteAsync(client, "app", started.State, started.Cookie);
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await JsonAsync(response);
        Code(problem).Should().Be("channel_app_refused");
        problem.GetProperty("detail").GetString().Should().EndWith("Já fomos avisados.");

        await using var scope = _h.Factory.Services.CreateAsyncScope();
        var alert = await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().PlatformAlerts.AsNoTracking()
            .SingleAsync(a => a.Key == BemAqui.BuildingBlocks.Observability.AlertKinds.MarketplaceApp + ":canal:" + MarketplacesHarness.TestChannel);
        alert.LastSummary.Should().Contain(MarketplacesHarness.TestChannel).And.NotContain(MarketplacesHarness.AppSecretCanary);
        _h.RenderedLogs().Should().NotContain(MarketplacesHarness.AppSecretCanary);
    }

    [Fact]
    public async Task Empresa_sem_host_no_dominio_da_plataforma_ou_no_host_errado_nao_inicia_a_conexao()
    {
        await ReadyAsync();

        // Empresa nova, sem host sob o domínio da plataforma (M-4): recusa com código próprio e a explicação.
        var bare = await tenancy.ProvisionAsync("mkt-sem-host-" + Guid.NewGuid().ToString("N")[..6], "Empresa Sem Host", Guid.NewGuid().ToString("N")[..8] + ".localhost");
        await _h.ReleaseModulesAsync(bare);
        var (_, bareClient) = await _h.OwnerAsync(bare, recentTwoFactor: true, platformHost: false);
        var refused = await bareClient.PostAsJsonAsync(StartUrl, new { channel = MarketplacesHarness.TestChannel });
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await JsonAsync(refused);
        Code(problem).Should().Be(ChannelAuthorizationService.PlatformHostMissingCode);
        problem.GetProperty("detail").GetString().Should().Contain("endereço da sua empresa no domínio do BemAqui");
        (await _h.WithDbAsync(bare, db => db.OAuthStates.CountAsync())).Should().Be(0);

        // Host que não é o da plataforma (o original da empresa): pede o endereço certo.
        var (_, wrongHost) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true, host: tenancy.TenantA.Domains.First().Host);
        var wrong = await wrongHost.PostAsJsonAsync(StartUrl, new { channel = MarketplacesHarness.TestChannel });
        wrong.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(wrong)).Should().Be("use_platform_host");
    }

    [Fact]
    public async Task Troca_que_falha_consome_o_state_e_a_gravacao_que_falha_solta_o_indice()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);

        // Canal fora do ar, credencial do aplicativo recusada (S-1: não é erro da conta) e quem autorizou não é o titular.
        foreach (var (code, status, expected) in new[]
        {
            ("transient", HttpStatusCode.ServiceUnavailable, "channel_unavailable"),
            ("app", HttpStatusCode.Conflict, "channel_app_refused"),
            ("owner", HttpStatusCode.Conflict, ChannelAuthorizationService.NotAccountOwnerCode),
            ("norefresh:" + NewSeller(), HttpStatusCode.Conflict, "authorization_failed"),
            ("badseller", HttpStatusCode.Conflict, "authorization_failed"),
        })
        {
            var started = await StartAsync(client);
            var response = await CompleteAsync(client, code, started.State, started.Cookie);
            response.StatusCode.Should().Be(status, code);
            var problem = await JsonAsync(response);
            Code(problem).Should().Be(expected, code);
            problem.GetRawText().Should().NotContain(TestConnector.AccessCanary).And.NotContain(code.Contains(':', StringComparison.Ordinal) ? code : "\"" + code + "\"");
            (await CompleteAsync(client, code, started.State, started.Cookie)).StatusCode.Should().Be(HttpStatusCode.BadRequest, "o state fica consumido");
        }

        // Outro usuário: o limite de início (5 por minuto por usuário) já foi gasto acima.
        (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);

        // CA 16: a transação do tenant cai depois da reserva no índice; a compensação solta a entrada e nada fica gravado.
        var seller = NewSeller();
        await _h.WithDbAsync(tenancy.TenantA, async db =>
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE OR REPLACE FUNCTION marketplaces.test_boom() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN IF NEW.seller_id LIKE 'BOOM%' THEN RAISE EXCEPTION 'falha de teste'; END IF; RETURN NEW; END $$;
                DROP TRIGGER IF EXISTS test_boom ON marketplaces.channel_accounts;
                CREATE TRIGGER test_boom BEFORE INSERT ON marketplaces.channel_accounts FOR EACH ROW EXECUTE FUNCTION marketplaces.test_boom();
                """);
            return 0;
        });
        try
        {
            var boom = "BOOM" + seller;
            var started = await StartAsync(client);
            var failed = await CompleteAsync(client, "ok:" + boom, started.State, started.Cookie);
            failed.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, await failed.Content.ReadAsStringAsync());
            Code(await JsonAsync(failed)).Should().Be("connection_failed");
            (await IndexAsync(boom)).Should().BeNull("a compensação soltou a reserva");
            (await AccountsAsync(tenancy.TenantA, boom)).Should().Be(0);
            (await _h.WithDbAsync(tenancy.TenantA, db => db.EmailLogs.AsNoTracking().Where(m => m.Template == ChannelAuthorizationService.ConnectedTemplate).Select(m => m.Model).ToListAsync())).Should().NotContain(m => m.Contains(boom, StringComparison.Ordinal));
        }
        finally
        {
            await _h.WithDbAsync(tenancy.TenantA, db => db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS test_boom ON marketplaces.channel_accounts;"));
        }
    }

    [Fact]
    public async Task Aplicativo_em_rascunho_suspenso_ou_sem_PKCE_sem_excecao_recusa_o_inicio()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        try
        {
            foreach (var status in new[] { MarketplaceAppStatus.Draft, MarketplaceAppStatus.Suspended })
            {
                await _h.AppAsync(MarketplacesHarness.TestChannel, status);
                var refused = await client.PostAsJsonAsync(StartUrl, new { channel = MarketplacesHarness.TestChannel });
                refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
                var problem = await JsonAsync(refused);
                Code(problem).Should().Be("channel_app_unavailable");
                problem.GetProperty("detail").GetString().Should().Be(
                    "O Canal de teste ainda não liberou o BemAqui para esta conta. Isso depende da aprovação do aplicativo e não é um erro seu.");
            }
        }
        finally
        {
            await _h.AppAsync(MarketplacesHarness.TestChannel, MarketplaceAppStatus.Active);
        }

        // CA 10: conector sem PKCE e sem a exceção registrada não conecta; com a exceção, a URL vai sem desafio.
        await _h.AppAsync(MarketplacesHarness.NoPkceChannel, MarketplaceAppStatus.Active);
        Code(await JsonAsync(await client.PostAsJsonAsync(StartUrl, new { channel = MarketplacesHarness.NoPkceChannel }))).Should().Be("channel_app_unavailable");
        await _h.AppAsync(MarketplacesHarness.NoPkceChannel, MarketplaceAppStatus.Active, "O canal não oferece PKCE; exceção para o teste.");
        var started = await StartAsync(client, MarketplacesHarness.NoPkceChannel);
        started.Challenge.Should().BeNull();

        // Os canais do passo 1: liberado, disponível; o de módulo desligado aparece com cadeado.
        var channels = await client.GetFromJsonAsync<JsonElement>("/api/v1/marketplaces/connect/channels");
        var byCode = channels.EnumerateArray().ToDictionary(c => c.GetProperty("channel").GetString()!);
        byCode[MarketplacesHarness.TestChannel].GetProperty("available").GetBoolean().Should().BeTrue();
        byCode[MarketplacesHarness.OffChannel].GetProperty("released").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Inicios_em_rajada_recebem_429_depois_do_limite()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < new MarketplacesOptions().ConnectStartsPerMinute + 1; i++)
        {
            statuses.Add((await client.PostAsJsonAsync(StartUrl, new { channel = MarketplacesHarness.TestChannel })).StatusCode);
        }

        statuses.Take(statuses.Count - 1).Should().OnlyContain(s => s == HttpStatusCode.OK);
        statuses[^1].Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Liberar_vendedor_desconecta_a_conta_antiga_apaga_o_token_e_avisa_os_Proprietarios()
    {
        await ReadyAsync();
        var (_, client) = await _h.OwnerAsync(tenancy.TenantA, recentTwoFactor: true);
        var seller = NewSeller();
        var started = await StartAsync(client);
        var accountId = (await JsonAsync(await CompleteAsync(client, "ok:" + seller, started.State, started.Cookie))).GetProperty("accountId").GetGuid();

        await using (var scope = await _h.ScopeAsync(tenancy.TenantA))
        {
            var ops = scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Integration.IMarketplaceTenantOps>();
            (await ops.ReleaseAccountAsync(accountId, MarketplacesHarness.TestChannel, seller, DateTimeOffset.UtcNow)).Should().BeTrue();
            (await ops.ReleaseAccountAsync(accountId, MarketplacesHarness.TestChannel, seller, DateTimeOffset.UtcNow)).Should().BeFalse("idempotente");
        }

        var account = await _h.WithDbAsync(tenancy.TenantA, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == accountId));
        account.Status.Should().Be(ChannelAccountStatus.Disconnected);
        (await _h.WithDbAsync(tenancy.TenantA, db => db.ChannelAccountTokens.AnyAsync(t => t.Id == accountId))).Should().BeFalse();
        var released = await _h.WithDbAsync(tenancy.TenantA, db => db.EmailLogs.AsNoTracking().Where(m => m.Template == ChannelAuthorizationService.ReleasedTemplate).Select(m => m.Model).ToListAsync());
        released.Should().NotBeEmpty().And.OnlyContain(m => !m.Contains(TestConnector.AccessCanary, StringComparison.Ordinal));
    }
}
