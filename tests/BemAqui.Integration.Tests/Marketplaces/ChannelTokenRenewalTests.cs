using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Authorization;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00b2: renovação de uso único (trava com dono, gravação condicionada à geração, corrida), falha passageira com espera, erro da conta relido, resposta
/// perdida depois de o canal girar (risco residual do CA 8), erro do aplicativo sem mudar conta (S-1), troca do segredo com o anterior, conta copiada de outro
/// ambiente (S-6), reautorizar (mesma conta e outra) e desconectar (revogação falhando não impede). Roda no CI (PostgreSQL real).
/// </summary>
public class ChannelTokenRenewalTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string StartUrl = "/api/v1/marketplaces/oauth/start";
    private const string CompleteUrl = "/api/v1/marketplaces/oauth/complete";
    private const string NewSecret = "SEGREDO-APP-NOVO-CANARIO-77c2";

    private readonly MarketplacesHarness _h = new(tenancy, nameof(ChannelTokenRenewalTests), releaseModules: true);

    private Tenant A => tenancy.TenantA;

    private static string NewSeller() => "R" + Guid.NewGuid().ToString("N")[..12];

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private async Task<HttpClient> ReadyAsync(Tenant tenant)
    {
        await _h.ReadyAsync();
        await _h.AppAsync(MarketplacesHarness.TestChannel, MarketplaceAppStatus.Active);
        await _h.WithCatalogAppAsync(app =>
        {
            app.PausedAt = null;
            app.PauseReason = null;
            app.PreviousCredentialsCipher = null;
            app.PreviousCredentialsExpiresAt = null;
        });
        _h.Connector.AcceptedSecrets.Clear();
        _h.Connector.RevokeFails = false;
        return (await _h.OwnerAsync(tenant, recentTwoFactor: true)).Client;
    }

    private static async Task<(string State, string Cookie)> StartedAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var header = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(ChannelAuthorizationService.BrowserCookie + "=", StringComparison.Ordinal));
        var url = new Uri((await JsonAsync(response)).GetProperty("authorizationUrl").GetString()!);
        return (QueryHelpers.ParseQuery(url.Query)["state"].ToString(), header.Split(';')[0][(ChannelAuthorizationService.BrowserCookie.Length + 1)..]);
    }

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient client, string seller, (string State, string Cookie) started)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, CompleteUrl) { Content = JsonContent.Create(new { channel = MarketplacesHarness.TestChannel, code = "ok:" + seller, state = started.State }) };
        request.Headers.Add("Cookie", ChannelAuthorizationService.BrowserCookie + "=" + started.Cookie);
        return client.SendAsync(request);
    }

    /// <summary>Conecta uma conta nova pelo fluxo real (tokens cifrados como em produção).</summary>
    private static async Task<(Guid Id, string Seller)> ConnectAsync(HttpClient client)
    {
        var seller = NewSeller();
        var started = await StartedAsync(await client.PostAsJsonAsync(StartUrl, new { channel = MarketplacesHarness.TestChannel }));
        var completed = await CompleteAsync(client, seller, started);
        completed.StatusCode.Should().Be(HttpStatusCode.OK, await completed.Content.ReadAsStringAsync());
        return ((await JsonAsync(completed)).GetProperty("accountId").GetGuid(), seller);
    }

    /// <summary>Deixa o acesso perto de vencer (dentro da margem), sem renovação recente nem espera.</summary>
    private Task<int> DueAsync(Guid accountId) => _h.WithDbAsync(A, db => db.ChannelAccountTokens.Where(t => t.Id == accountId).ExecuteUpdateAsync(u => u
        .SetProperty(t => t.AccessExpiresAt, DateTimeOffset.UtcNow.AddMinutes(5))
        .SetProperty(t => t.LastRefreshedAt, (DateTimeOffset?)null)
        .SetProperty(t => t.RefreshNotBefore, (DateTimeOffset?)null)));

    private Task<ChannelAccountToken> TokenAsync(Guid accountId) => _h.WithDbAsync(A, db => db.ChannelAccountTokens.AsNoTracking().SingleAsync(t => t.Id == accountId));

    private Task<ChannelAccount> AccountAsync(Guid accountId) => _h.WithDbAsync(A, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == accountId));

    private async Task<TokenRenewal> RenewAsync(Guid accountId)
    {
        await using var scope = await _h.ScopeAsync(A);
        return await scope.ServiceProvider.GetRequiredService<ChannelTokenRenewal>().RenewAsync(accountId);
    }

    private async Task<bool> UsableAsync(Guid accountId)
    {
        await using var scope = await _h.ScopeAsync(A);
        return await scope.ServiceProvider.GetRequiredService<ChannelTokenRenewal>().AuthenticatorAsync(accountId) is not null;
    }

    [Fact]
    public async Task Renovar_grava_o_par_novo_numa_so_gravacao_e_o_token_usado_nao_vale_mais_sem_vazar_nada()
    {
        var client = await ReadyAsync(A);
        var (id, seller) = await ConnectAsync(client);
        var before = await TokenAsync(id);
        await DueAsync(id);

        (await UsableAsync(id)).Should().BeTrue("o acesso perto de vencer é renovado antes do uso");
        var after = await TokenAsync(id);
        after.RefreshGeneration.Should().Be(before.RefreshGeneration + 1);
        after.RefreshCipher.Should().NotBe(before.RefreshCipher);
        after.AccessExpiresAt.Should().BeAfter(DateTimeOffset.UtcNow.AddHours(5));
        (after.RefreshingUntil, after.RefreshOwner, after.RefreshNotBefore).Should().Be(((DateTimeOffset?)null, (Guid?)null, (DateTimeOffset?)null));
        _h.Connector.RefreshCalls[seller].Should().Be(1);
        _h.Connector.RefreshBodies.Should().Contain(b => b.Contains("client_secret=" + MarketplacesHarness.AppSecretCanary, StringComparison.Ordinal));

        // Canário: token novo e antigo, e o segredo do aplicativo, fora de banco em claro, outbox e log.
        var texts = new List<string> { after.AccessCipher, after.RefreshCipher!, _h.RenderedLogs() };
        texts.AddRange(await _h.WithDbAsync(A, db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains("ChannelAccount")).Select(m => m.Payload).ToListAsync()));
        foreach (var text in texts)
        {
            text.Should().NotContain(TestConnector.RefreshCanary + seller).And.NotContain(TestConnector.AccessCanary + seller).And.NotContain(MarketplacesHarness.AppSecretCanary);
        }
    }

    [Fact]
    public async Task Varias_execucoes_ao_mesmo_tempo_renovam_uma_vez_so_e_todas_saem_com_o_acesso_novo()
    {
        var client = await ReadyAsync(A);
        var (id, seller) = await ConnectAsync(client);
        await DueAsync(id);
        _h.Connector.RefreshMode[seller] = "slow:400";

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => UsableAsync(id))));

        results.Should().AllSatisfy(r => r.Should().BeTrue());
        _h.Connector.RefreshCalls[seller].Should().Be(1, "o token de renovação é de uso único: só o dono da trava chama o canal");
        (await AccountAsync(id)).Status.Should().Be(ChannelAccountStatus.Connected);
    }

    [Fact]
    public async Task Trava_de_outra_execucao_a_fila_adia_sem_esperar_e_o_recorrente_espera_no_maximo_uma_trava()
    {
        var client = await ReadyAsync(A);
        var (id, seller) = await ConnectAsync(client);
        await DueAsync(id);
        Task<int> LockAsync(int seconds) => _h.WithDbAsync(A, db => db.ChannelAccountTokens.Where(t => t.Id == id).ExecuteUpdateAsync(u => u
            .SetProperty(t => t.RefreshingUntil, DateTimeOffset.UtcNow.AddSeconds(seconds))
            .SetProperty(t => t.RefreshOwner, Guid.NewGuid())));

        // Caminho da fila: com a trava de outra execução, não espera (a reserva do pedido nunca é excedida) e não chama o canal.
        await LockAsync(60);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        (await RenewAsync(id)).Should().Be(TokenRenewal.Deferred);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        (await UsableAsync(id)).Should().BeTrue("o acesso atual ainda vale e segue em uso");
        _h.Connector.RefreshCalls.ContainsKey(seller).Should().BeFalse();

        // Recorrente: espera a trava (que vence em 1 s sem a geração avançar), toma a trava e renova uma vez.
        await LockAsync(1);
        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<ChannelTokenRenewal>().RenewDueAsync();
        }

        _h.Connector.RefreshCalls[seller].Should().Be(1);
    }

    [Fact]
    public async Task Disjuntor_de_contas_nao_abre_com_uma_empresa_so_conta_vendedores_e_abre_pausa_temporaria()
    {
        await ReadyAsync(A);
        var channel = MarketplacesHarness.TestChannel;
        var policy = new AccountFailurePolicy(MaxSellers: 2, MinTenants: 2, TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(15), TimeSpan.FromHours(24));
        await _h.WithCatalogAsync(c => c.MarketplaceAccountFailures.Where(f => f.Channel == channel).ExecuteDeleteAsync());
        await using var scope = _h.Factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IMarketplaceDirectory>();
        var now = DateTimeOffset.UtcNow;
        var window = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
        var one = Guid.NewGuid();

        // Uma empresa sozinha, com muitos vendedores (e o mesmo vendedor repetido): nunca abre.
        AccountFailureOutcome last = null!;
        foreach (var seller in new[] { "V1", "V2", "V3", "V4", "V4", "V4" })
        {
            last = await directory.RecordAccountFailureAsync(channel, one, seller, 0, window, now, policy);
        }

        last.Tripped.Should().BeFalse();
        last.DistinctSellers.Should().Be(4);
        last.DistinctTenants.Should().Be(1);

        // Outra empresa corrobora: abre com a pausa temporária escalonada, nunca a pausa indeterminada da plataforma.
        last = await directory.RecordAccountFailureAsync(channel, Guid.NewGuid(), "V9", 0, window, now, policy);
        last.Tripped.Should().BeTrue();
        last.PausedUntil.Should().BeCloseTo(now.AddMinutes(15), TimeSpan.FromSeconds(5));
        (await directory.AppAsync(channel))!.Paused.Should().BeFalse("o disjuntor não põe o aplicativo em pausa até a plataforma retomar");
        (await directory.AppPausedUntilAsync(channel, now)).Should().NotBeNull();

        // Limpa a pausa temporária para os outros testes da classe.
        await _h.WithCatalogAsync(c => c.MarketplaceAppQuotas.Where(q => q.Channel == channel).ExecuteDeleteAsync());
    }

    [Fact]
    public async Task Falha_passageira_mantem_a_conta_e_espera_antes_de_tentar_de_novo()
    {
        var client = await ReadyAsync(A);
        var (id, seller) = await ConnectAsync(client);
        await DueAsync(id);
        _h.Connector.RefreshMode[seller] = "transient";

        (await RenewAsync(id)).Should().Be(TokenRenewal.Failed);
        var token = await TokenAsync(id);
        token.FailedRefreshes.Should().Be(1);
        token.RefreshNotBefore.Should().BeAfter(DateTimeOffset.UtcNow);
        token.RefreshOwner.Should().BeNull();
        (await AccountAsync(id)).Status.Should().Be(ChannelAccountStatus.Connected);

        // Na espera, nenhuma chamada nova ao canal.
        (await RenewAsync(id)).Should().Be(TokenRenewal.Failed);
        _h.Connector.RefreshCalls[seller].Should().Be(1);
    }

    [Fact]
    public async Task Erro_da_conta_leva_a_Acesso_vencido_com_motivo_e_sem_vazar_o_token()
    {
        var client = await ReadyAsync(A);
        var (id, seller) = await ConnectAsync(client);
        await DueAsync(id);
        _h.Connector.RefreshMode[seller] = "account";

        (await RenewAsync(id)).Should().Be(TokenRenewal.AccessExpired);
        var account = await AccountAsync(id);
        account.Status.Should().Be(ChannelAccountStatus.AccessExpired);
        account.StatusReason.Should().Be(ChannelTokenRenewal.AccountErrorReason);
        _h.RenderedLogs().Should().NotContain(TestConnector.RefreshCanary + seller);
    }

    [Fact]
    public async Task Resposta_perdida_depois_de_o_canal_girar_vira_espera_e_na_proxima_tentativa_Acesso_vencido()
    {
        var client = await ReadyAsync(A);
        var (id, seller) = await ConnectAsync(client);
        await DueAsync(id);
        _h.Connector.RefreshMode[seller] = "crash";

        (await RenewAsync(id)).Should().Be(TokenRenewal.Failed, "sem resposta, é falha passageira: a conta não muda na hora");
        (await AccountAsync(id)).Status.Should().Be(ChannelAccountStatus.Connected);

        // Risco residual (CA 8): o canal já girou; o token guardado não vale mais e a conta pede reautorização.
        _h.Connector.RefreshMode.TryRemove(seller, out _);
        await DueAsync(id);
        (await RenewAsync(id)).Should().Be(TokenRenewal.AccessExpired);
        (await AccountAsync(id)).Status.Should().Be(ChannelAccountStatus.AccessExpired);
    }

    [Fact]
    public async Task Erro_do_aplicativo_nunca_muda_a_conta()
    {
        var client = await ReadyAsync(A);
        var (id, seller) = await ConnectAsync(client);
        await DueAsync(id);
        var generation = (await TokenAsync(id)).RefreshGeneration;
        _h.Connector.RefreshMode[seller] = "app";

        (await RenewAsync(id)).Should().Be(TokenRenewal.Failed);
        (await AccountAsync(id)).Status.Should().Be(ChannelAccountStatus.Connected);
        (await TokenAsync(id)).RefreshGeneration.Should().Be(generation);
        _h.Connector.RefreshMode.TryRemove(seller, out _);
        await _h.WithCatalogAsync(c => c.MarketplaceAppRefusals.ExecuteDeleteAsync());
    }

    [Fact]
    public async Task Conta_que_recusa_varias_vezes_seguidas_deixa_de_contar_para_a_pausa_do_aplicativo()
    {
        var client = await ReadyAsync(A);
        var (id, seller) = await ConnectAsync(client);
        _h.Connector.RefreshMode[seller] = "app";
        var limit = new ChannelTokenOptions().AppRefusalsPerAccount;
        await _h.WithCatalogAsync(c => c.MarketplaceAppRefusals.ExecuteDeleteAsync());
        for (var i = 0; i < limit; i++)
        {
            await DueAsync(id);
            (await RenewAsync(id)).Should().Be(TokenRenewal.Failed);
            (await _h.WithCatalogAsync(c => c.MarketplaceAppRefusals.CountAsync(r => r.TenantId == A.Id))).Should().Be(1, "as primeiras recusas da conta contam");
            await _h.WithCatalogAsync(c => c.MarketplaceAppRefusals.ExecuteDeleteAsync());
        }

        await DueAsync(id);
        (await RenewAsync(id)).Should().Be(TokenRenewal.Failed);
        (await _h.WithCatalogAsync(c => c.MarketplaceAppRefusals.CountAsync(r => r.TenantId == A.Id))).Should().Be(0, "a conta repetida não alimenta a escalada");
        (await AccountAsync(id)).Status.Should().Be(ChannelAccountStatus.Connected);
        _h.Connector.RefreshMode.TryRemove(seller, out _);
    }

    [Fact]
    public async Task Na_troca_do_segredo_o_canal_que_so_aceita_o_anterior_renova_com_ele()
    {
        var client = await ReadyAsync(A);
        var (id, seller) = await ConnectAsync(client);
        await DueAsync(id);

        // Segredo atual já é o novo; o anterior (canário) segue valendo até concluir a troca. O canal só aceita o anterior.
        await _h.WithCatalogAppAsync(app =>
        {
            app.PreviousCredentialsCipher = app.CredentialsCipher;
            app.PreviousCredentialsExpiresAt = DateTimeOffset.UtcNow.AddDays(7);
        }, newSecret: NewSecret);
        _h.Connector.AcceptedSecrets.Add(MarketplacesHarness.AppSecretCanary);

        (await RenewAsync(id)).Should().Be(TokenRenewal.Renewed);
        _h.Connector.RefreshCalls[seller].Should().Be(2, "uma com o atual (recusado) e uma com o anterior");
        (await AccountAsync(id)).Status.Should().Be(ChannelAccountStatus.Connected);
        _h.RenderedLogs().Should().NotContain(NewSecret).And.NotContain(MarketplacesHarness.AppSecretCanary);
    }

    [Fact]
    public async Task Conta_copiada_de_outro_ambiente_e_pausada_antes_de_qualquer_chamada()
    {
        var client = await ReadyAsync(A);
        var (id, seller) = await ConnectAsync(client);
        await DueAsync(id);
        await _h.WithDbAsync(A, db => db.ChannelAccounts.Where(a => a.Id == id).ExecuteUpdateAsync(u => u.SetProperty(a => a.OriginEnvironment, "outro-ambiente")));

        (await UsableAsync(id)).Should().BeFalse();
        var account = await AccountAsync(id);
        account.Status.Should().Be(ChannelAccountStatus.Paused);
        account.IsPausedByEnvironment.Should().BeTrue();
        _h.Connector.RefreshCalls.ContainsKey(seller).Should().BeFalse("nenhuma chamada ao canal com o token copiado");

        // "Retomar" não serve: só reautorizar.
        var resumed = await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{id}/resume", new { version = account.Version });
        resumed.StatusCode.Should().NotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Reautorizar_com_a_mesma_conta_volta_a_Conectada_e_com_outra_conta_recusa_sem_mudar_nada()
    {
        var client = await ReadyAsync(A);
        var (id, seller) = await ConnectAsync(client);
        await _h.WithDbAsync(A, async db =>
        {
            var account = await db.ChannelAccounts.SingleAsync(a => a.Id == id);
            account.MarkAccessExpired(ChannelTokenRenewal.AccountErrorReason);
            await db.SaveChangesAsync();
            return 0;
        });
        var before = await TokenAsync(id);

        // Outra conta do canal: recusada, o par guardado não muda.
        var other = await CompleteAsync(client, NewSeller(), await StartedAsync(await client.PostAsync($"/api/v1/marketplaces/accounts/{id}/reauthorize", null)));
        other.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await JsonAsync(other)).GetProperty("code").GetString().Should().Be(ChannelAuthorizationService.OtherSellerCode);
        (await TokenAsync(id)).AccessCipher.Should().Be(before.AccessCipher);
        (await AccountAsync(id)).Status.Should().Be(ChannelAccountStatus.AccessExpired);

        var same = await CompleteAsync(client, seller, await StartedAsync(await client.PostAsync($"/api/v1/marketplaces/accounts/{id}/reauthorize", null)));
        same.StatusCode.Should().Be(HttpStatusCode.OK, await same.Content.ReadAsStringAsync());
        var body = await JsonAsync(same);
        body.GetProperty("accountId").GetGuid().Should().Be(id);
        body.GetProperty("reauthorized").GetBoolean().Should().BeTrue();
        (await AccountAsync(id)).Status.Should().Be(ChannelAccountStatus.Connected);
        (await TokenAsync(id)).AccessCipher.Should().NotBe(before.AccessCipher);
        (await _h.WithDbAsync(A, db => db.ChannelAccounts.CountAsync(a => a.SellerId == seller))).Should().Be(1, "reautorizar nunca cria conta nova");
    }

    [Fact]
    public async Task Reautorizar_e_desconectar_conta_de_outra_empresa_responde_404()
    {
        var client = await ReadyAsync(A);
        var clientB = (await _h.OwnerAsync(tenancy.TenantB, recentTwoFactor: true)).Client;
        var (id, _) = await ConnectAsync(clientB);

        (await client.PostAsync($"/api/v1/marketplaces/accounts/{id}/reauthorize", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{id}/disconnect", new { name = "Loja Teste" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Desconectar_conta_de_outro_ambiente_nao_chama_o_canal_e_apaga_so_aqui()
    {
        var client = await ReadyAsync(A);
        var (id, seller) = await ConnectAsync(client);
        await _h.WithDbAsync(A, db => db.ChannelAccounts.Where(a => a.Id == id).ExecuteUpdateAsync(u => u.SetProperty(a => a.OriginEnvironment, "outro-ambiente")));

        var done = await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{id}/disconnect", new { name = "Loja Teste" });
        done.StatusCode.Should().Be(HttpStatusCode.NoContent, await done.Content.ReadAsStringAsync());
        _h.Connector.Revoked.Should().NotContain(seller, "o token é do ambiente de origem: revogar daqui derrubaria a conexão de lá");
        (await AccountAsync(id)).Status.Should().Be(ChannelAccountStatus.Disconnected);
        (await _h.WithDbAsync(A, db => db.ChannelAccountTokens.CountAsync(t => t.Id == id))).Should().Be(0);
    }

    [Fact]
    public async Task Desconectar_pede_o_nome_e_segue_mesmo_com_a_revogacao_falhando()
    {
        var client = await ReadyAsync(A);
        var (id, seller) = await ConnectAsync(client);

        var wrong = await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{id}/disconnect", new { name = "outra" });
        wrong.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await AccountAsync(id)).Status.Should().Be(ChannelAccountStatus.Connected);

        _h.Connector.RevokeFails = true;
        var done = await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{id}/disconnect", new { name = "loja teste" });
        done.StatusCode.Should().Be(HttpStatusCode.NoContent, await done.Content.ReadAsStringAsync());
        (await AccountAsync(id)).Status.Should().Be(ChannelAccountStatus.Disconnected);
        (await _h.WithDbAsync(A, db => db.ChannelAccountTokens.CountAsync(t => t.Id == id))).Should().Be(0);
        await using var scope = _h.Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().MarketplaceSellerIndex.AsNoTracking()
            .AnyAsync(s => s.SellerId == seller && s.Status == MarketplaceSellerStatus.Active)).Should().BeFalse("o vendedor fica livre para outra empresa");
        (await _h.WithDbAsync(A, db => db.EmailLogs.CountAsync(m => m.Template == ChannelAccountDisconnection.DisconnectedTemplate))).Should().BeGreaterThan(0);
    }
}
