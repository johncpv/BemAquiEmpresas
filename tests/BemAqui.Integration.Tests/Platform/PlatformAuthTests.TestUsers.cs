using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Integration.Tests.Marketplaces;
using BemAqui.Marketplaces.Application.Authorization;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Platform;

/// <summary>Os conectores e o log do host da MKT-000b1: um canal que cria usuário de teste e outro que não cria.</summary>
public sealed class TestUserHostState
{
    public const string Channel = "testuser";
    public const string PlainChannel = "testusernone";

    internal TestConnector Connector { get; } = new(Channel, "partner_apps", "Canal com usuário de teste") { CreatesTestUsers = true };

    internal TestConnector Plain { get; } = new(PlainChannel, "partner_apps", "Canal sem usuário de teste");

    public BemAqui.Integration.Tests.Observability.MemorySink Logs { get; } = new();
}

/// <summary>
/// MKT-000b1: Plataforma → Canais de venda → "Criar usuário de teste", com o conector de teste. Só o operador da plataforma; aplicativo em Rascunho e conector
/// sem a capacidade recusam com 409; "Autorizar no canal" devolve a URL do canal (state da plataforma, PKCE) e o cookie de início; a criação na volta pede o
/// 2FA, o mesmo início e o mesmo operador, troca o código pelo acesso do dono só em memória, devolve a senha uma única vez e grava só id, apelido e tipo, com a
/// auditoria sem a senha. O limite do canal é contado pela lista local ("faltam N") e "Tirar da lista" libera a vaga.
/// </summary>
public partial class PlatformAuthTests
{
    private const string TestUsersApi = "/api/v1/platform/marketplaces/apps/";

    private TestUserHostState TestUserHost => tenancy.State<TestUserHostState>();

    private WebApplicationFactory<Program> TestUsersFactory => tenancy.Shared("mkt000b1-usuario-de-teste", b => b.ConfigureTestServices(s =>
    {
        var host = tenancy.State<TestUserHostState>();
        s.AddSingleton<IMarketplaceConnector>(host.Connector);
        s.AddSingleton<IMarketplaceConnector>(host.Plain);
        s.AddSingleton<Serilog.Core.ILogEventSink>(host.Logs);
    }));

    /// <summary>Os dois canais desta classe começam sem aplicativo e sem usuário de teste (o catálogo é da classe inteira).</summary>
    private async Task ResetTestUserChannelsAsync()
    {
        await using var scope = TestUsersFactory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        string[] channels = [TestUserHostState.Channel, TestUserHostState.PlainChannel];
        await db.MarketplaceTestUsers.Where(u => channels.Contains(u.Channel)).ExecuteDeleteAsync();
        await db.MarketplaceApps.Where(a => channels.Contains(a.Channel)).ExecuteDeleteAsync();
    }

    /// <summary>
    /// Salva o aplicativo com um código de 2FA novo. O código vale cerca de 60 s; no CI, a primeira requisição ao host
    /// compartilhado pode passar disso (subida e migrations), então um código vencido é gerado de novo uma vez.
    /// </summary>
    private async Task<uint> SaveTestUserAppAsync(HttpClient client, Admin admin, string channel, string status, uint version)
    {
        var response = await client.PutAsJsonAsync(MarketplaceApps + "/apps/" + channel, AppInput(channel, status, version, totp: await FreshCodeAsync(admin)));
        if (response.StatusCode == HttpStatusCode.UnprocessableEntity && (await response.Content.ReadAsStringAsync()).Contains("auth.2fa_invalid_code", StringComparison.Ordinal))
        {
            await ResetStepUpFailuresAsync(admin.Email);
            response = await client.PutAsJsonAsync(MarketplaceApps + "/apps/" + channel, AppInput(channel, status, version, totp: await FreshCodeAsync(admin)));
        }

        return (await OkAsync(response)).GetProperty("version").GetUInt32();
    }

    /// <summary>"Autorizar no canal": a URL e o cookie de início (o valor, para mandar de volta na criação).</summary>
    private static async Task<(Uri Url, string State, string Cookie)> AuthorizeTestUserAsync(HttpClient client, string channel)
    {
        var response = await client.PostAsync(TestUsersApi + channel + "/test-users/authorize", null);
        var body = await OkAsync(response);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var header = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Secure-bq_pa_tu=", StringComparison.Ordinal));
        header.ToLowerInvariant().Should().Contain("httponly").And.Contain("secure").And.Contain("samesite=strict").And.Contain("path=/api/v1/platform/marketplaces/apps");
        var url = new Uri(body.GetProperty("authorizationUrl").GetString()!);
        var state = QueryHelpers.ParseQuery(url.Query)["state"].ToString();
        return (url, state, header.Split(';')[0]["__Secure-bq_pa_tu=".Length..]);
    }

    private static async Task<HttpResponseMessage> CreateTestUserAsync(HttpClient client, Admin admin, string channel, string code, string state, string? cookie, string kind, string? totp)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TestUsersApi + channel + "/test-users")
        {
            Content = JsonContent.Create(new { code, state, kind, totpCode = totp }),
        };
        if (cookie is not null)
        {
            // O cabeçalho da requisição substitui o padrão do cliente: leva a sessão e o cookie de início juntos.
            request.Headers.Add("Cookie", "__Host-bq_pa=" + admin.Cookie + "; __Secure-bq_pa_tu=" + cookie);
        }

        return await client.SendAsync(request);
    }

    private async Task<JsonElement> CreatedTestUserAsync(HttpClient client, Admin admin, string code, string kind = "seller")
    {
        var (_, state, cookie) = await AuthorizeTestUserAsync(client, TestUserHostState.Channel);
        return await OkAsync(await CreateTestUserAsync(client, admin, TestUserHostState.Channel, code, state, cookie, kind, await FreshCodeAsync(admin)));
    }

    [Fact]
    public async Task Usuario_de_teste_so_para_o_operador_e_recusa_rascunho_e_conector_sem_a_capacidade()
    {
        var url = TestUsersApi + TestUserHostState.Channel + "/test-users";
        (await Client(factory: TestUsersFactory).GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Client(factory: TestUsersFactory).PostAsync(url + "/authorize", null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var tenantToken = await tenancy.TokenAsync(tenancy.TenantA, "a.localhost");
        var asTenant = Client(factory: TestUsersFactory);
        asTenant.DefaultRequestHeaders.Authorization = new("Bearer", tenantToken);
        (await asTenant.PostAsJsonAsync(url, new { code = "ok:1", state = "x", kind = "seller", totpCode = "123456" })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var admin = await AdminWithSessionAsync();
        var client = WithCookie(Client(factory: TestUsersFactory), admin.Cookie);
        await ResetTestUserChannelsAsync();

        // Conector sem a capacidade: 409 com a mensagem clara, na tela e no início.
        await SaveTestUserAppAsync(client, admin, TestUserHostState.PlainChannel, "Active", 0);
        var plain = await OkAsync(await client.GetAsync(TestUsersApi + TestUserHostState.PlainChannel + "/test-users"));
        plain.GetProperty("supported").GetBoolean().Should().BeFalse();
        var refused = await client.PostAsync(TestUsersApi + TestUserHostState.PlainChannel + "/test-users/authorize", null);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ProblemCodeAsync(refused)).Should().Be("test_users_not_supported");

        // Aplicativo em Rascunho: a tela diz o motivo e o início é recusado; nada vai ao canal.
        var version = await SaveTestUserAppAsync(client, admin, TestUserHostState.Channel, "Draft", 0);
        var draft = await OkAsync(await client.GetAsync(url));
        draft.GetProperty("canCreate").GetBoolean().Should().BeFalse();
        draft.GetProperty("blockedReason").GetString().Should().Contain("Rascunho");
        var draftStart = await client.PostAsync(url + "/authorize", null);
        draftStart.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ProblemCodeAsync(draftStart)).Should().Be("marketplace_app_draft");

        // Em teste: aceita.
        await SaveTestUserAppAsync(client, admin, TestUserHostState.Channel, "Testing", version);
        var testing = await OkAsync(await client.GetAsync(url));
        testing.GetProperty("canCreate").GetBoolean().Should().BeTrue();
        testing.GetProperty("limit").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task Criar_usuario_de_teste_pede_2FA_o_mesmo_inicio_devolve_a_senha_uma_vez_e_audita_sem_ela()
    {
        var admin = await AdminWithSessionAsync();
        var client = WithCookie(Client(factory: TestUsersFactory), admin.Cookie);
        var host = TestUserHost;
        await ResetTestUserChannelsAsync();
        await SaveTestUserAppAsync(client, admin, TestUserHostState.Channel, "Active", 0);
        var before = await OkAsync(await client.GetAsync(TestUsersApi + TestUserHostState.Channel + "/test-users"));
        before.GetProperty("remaining").GetInt32().Should().Be(3);

        // "Autorizar no canal": a página do canal, com o state da plataforma e o desafio do PKCE; o verificador fica só no cookie.
        var (authorizeUrl, state, cookie) = await AuthorizeTestUserAsync(client, TestUserHostState.Channel);
        authorizeUrl.Host.Should().Be(TestConnector.AuthorizationHost);
        var challenge = host.Connector.Challenges[state];
        challenge.Should().NotBeNullOrEmpty();
        authorizeUrl.Query.Should().NotContain(cookie);

        // Sem o cookie de início, com o state adulterado ou de outro canal: a mesma recusa, nada vai ao canal.
        var calls = host.Connector.TestUserAuthorizations.Count;
        foreach (var attempt in new[]
                 {
                     await CreateTestUserAsync(client, admin, TestUserHostState.Channel, "ok:dono", state, null, "seller", await FreshCodeAsync(admin)),
                     await CreateTestUserAsync(client, admin, TestUserHostState.Channel, "ok:dono", state[..^4] + "AAAA", cookie, "seller", await FreshCodeAsync(admin)),
                     await CreateTestUserAsync(client, admin, TestUserHostState.PlainChannel, "ok:dono", state, cookie, "seller", await FreshCodeAsync(admin)),
                 })
        {
            attempt.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await ProblemCodeAsync(attempt)).Should().Be("invalid_state");
        }

        // Tipo fora da lista e 2FA errado: nada vai ao canal.
        (await CreateTestUserAsync(client, admin, TestUserHostState.Channel, "ok:dono", state, cookie, "admin", await FreshCodeAsync(admin))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await CreateTestUserAsync(client, admin, TestUserHostState.Channel, "ok:dono", state, cookie, "seller", "000000")).IsSuccessStatusCode.Should().BeFalse();
        await ResetStepUpFailuresAsync(admin.Email);
        host.Connector.TestUserAuthorizations.Count.Should().Be(calls, "sem início válido e sem 2FA, o canal não é chamado");

        // Com tudo: o canal cria com o acesso do dono recém-obtido; a senha volta uma vez, sem cache.
        var response = await CreateTestUserAsync(client, admin, TestUserHostState.Channel, "ok:dono", state, cookie, "seller", await FreshCodeAsync(admin));
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        response.Headers.GetValues("Set-Cookie").Should().Contain(c => c.StartsWith("__Secure-bq_pa_tu=;", StringComparison.Ordinal), "o cookie de início sai com a criação");
        var created = await OkAsync(response);
        var password = created.GetProperty("password").GetString()!;
        password.Should().StartWith(TestConnector.PasswordCanary);
        created.GetProperty("kind").GetString().Should().Be("seller");
        created.GetProperty("remaining").GetInt32().Should().Be(2);
        created.GetProperty("ownerId").GetString().Should().Be("dono", "a primeira criação registra a conta que autorizou como dona do aplicativo");
        created.GetProperty("warning").ValueKind.Should().Be(JsonValueKind.Null);
        var externalId = created.GetProperty("externalUserId").GetString()!;
        host.Connector.TestUserAuthorizations.Last().Should().Be("Bearer " + TestConnector.AccessCanary + "dono");
        var verifier = host.Connector.Exchanges["ok:dono"].Verifier;
        Pkce.Challenge(verifier!).Should().Be(challenge, "a troca leva o verificador do mesmo início");
        host.Connector.Exchanges["ok:dono"].Body.Should().Contain("client_secret=" + Uri.EscapeDataString(MarketplaceSecret));

        // O mesmo início não cria outro usuário (uso único), nem com o código de novo.
        var replay = await CreateTestUserAsync(client, admin, TestUserHostState.Channel, "ok:dono", state, cookie, "buyer", await FreshCodeAsync(admin));
        (await ProblemCodeAsync(replay)).Should().Be("invalid_state");

        // A lista mostra id, apelido, tipo e data; nunca a senha. A auditoria leva quem, o canal e o id; nunca a senha. O log também não.
        var list = await client.GetStringAsync(TestUsersApi + TestUserHostState.Channel + "/test-users");
        list.Should().Contain(externalId).And.NotContain(password);
        await using (var scope = TestUsersFactory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            var row = await db.MarketplaceTestUsers.AsNoTracking().SingleAsync(u => u.Channel == TestUserHostState.Channel && u.ExternalUserId == externalId);
            row.Kind.Should().Be(MarketplaceTestUser.Seller);
            row.Nickname.Should().Be("TESTE" + externalId);
            var audit = await db.AuditEntries.AsNoTracking().Where(e => e.Entity == "MarketplaceTestUser" && e.EntityId == TestUserHostState.Channel + ":" + externalId).ToListAsync();
            audit.Should().ContainSingle(e => e.Action == "MarketplaceTestUserCreated" && e.Origin == "Plataforma" && e.UserId != Guid.Empty);
            audit.Should().OnlyContain(e => !e.Changes.Contains(TestConnector.PasswordCanary, StringComparison.Ordinal));
            JsonDocument.Parse(audit[0].Changes!).RootElement.GetProperty("testUserId").GetString().Should().Be(externalId);
        }

        string logs;
        lock (host.Logs.Events)
        {
            logs = string.Join('\n', host.Logs.Events.Select(e => e.RenderMessage(System.Globalization.CultureInfo.InvariantCulture) + " "
                + string.Join(';', e.Properties.Select(p => p.Key + "=" + p.Value)) + " " + e.Exception));
        }

        logs.Should().NotContain(TestConnector.PasswordCanary).And.NotContain(TestConnector.AccessCanary).And.NotContain(MarketplaceSecret).And.NotContain(verifier!);

        // Recusa do canal: 409 com a mensagem segura do conector; nada entra na lista.
        host.Connector.TestUserMode = "refused";
        var (_, state2, cookie2) = await AuthorizeTestUserAsync(client, TestUserHostState.Channel);
        var refusedByChannel = await CreateTestUserAsync(client, admin, TestUserHostState.Channel, "ok:dono", state2, cookie2, "buyer", await FreshCodeAsync(admin));
        refusedByChannel.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ProblemCodeAsync(refusedByChannel)).Should().Be("test_user_refused");
        host.Connector.TestUserMode = "ok";

        // Até o limite local (3): "faltam 0" e o início recusa. "Tirar da lista" (2FA) libera a vaga.
        await CreatedTestUserAsync(client, admin, "ok:dono", "buyer");
        await CreatedTestUserAsync(client, admin, "ok:dono", "buyer");
        var full = await OkAsync(await client.GetAsync(TestUsersApi + TestUserHostState.Channel + "/test-users"));
        full.GetProperty("remaining").GetInt32().Should().Be(0);
        full.GetProperty("canCreate").GetBoolean().Should().BeFalse();
        var limited = await client.PostAsync(TestUsersApi + TestUserHostState.Channel + "/test-users/authorize", null);
        limited.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ProblemCodeAsync(limited)).Should().Be("test_user_limit");

        var first = full.GetProperty("users").EnumerateArray().Single(u => u.GetProperty("externalUserId").GetString() == externalId).GetProperty("id").GetGuid();
        (await client.PostAsJsonAsync(TestUsersApi + TestUserHostState.Channel + "/test-users/" + first + "/remove", new { totpCode = "000000" })).IsSuccessStatusCode.Should().BeFalse();
        await ResetStepUpFailuresAsync(admin.Email);
        var afterRemove = await OkAsync(await client.PostAsJsonAsync(TestUsersApi + TestUserHostState.Channel + "/test-users/" + first + "/remove",
            new { totpCode = await FreshCodeAsync(admin) }));
        afterRemove.GetProperty("remaining").GetInt32().Should().Be(1);
        afterRemove.GetProperty("users").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Usuario_de_teste_so_com_a_conta_dona_do_aplicativo_e_o_inicio_do_mesmo_operador()
    {
        var admin = await AdminWithSessionAsync();
        var other = await AdminWithSessionAsync();
        var client = WithCookie(Client(factory: TestUsersFactory), admin.Cookie);
        var otherClient = WithCookie(Client(factory: TestUsersFactory), other.Cookie);
        var host = TestUserHost;
        await ResetTestUserChannelsAsync();
        await SaveTestUserAppAsync(client, admin, TestUserHostState.Channel, "Active", 0);

        // A primeira criação registra a dona ("dono"); o código e o state são canários que nunca vão a log nem a auditoria.
        const string codeCanary = "codigocanario7x";
        var (_, firstState, firstCookie) = await AuthorizeTestUserAsync(client, TestUserHostState.Channel);
        (await OkAsync(await CreateTestUserAsync(client, admin, TestUserHostState.Channel, codeCanary + ":dono", firstState, firstCookie, "seller",
            await FreshCodeAsync(admin)))).GetProperty("ownerId").GetString().Should().Be("dono");
        var view = await OkAsync(await client.GetAsync(TestUsersApi + TestUserHostState.Channel + "/test-users"));
        view.GetProperty("ownerId").GetString().Should().Be("dono");

        // Outra conta (a de um cliente, por exemplo) autoriza: 409 not_app_owner antes da criação no canal, e nada fica gravado.
        var calls = host.Connector.TestUserAuthorizations.Count;
        var rows = await TestUserRowsAsync();
        var (_, state, cookie) = await AuthorizeTestUserAsync(client, TestUserHostState.Channel);
        var notOwner = await CreateTestUserAsync(client, admin, TestUserHostState.Channel, "ok:cliente", state, cookie, "seller", await FreshCodeAsync(admin));
        notOwner.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ProblemCodeAsync(notOwner)).Should().Be("not_app_owner");
        (await notOwner.Content.ReadAsStringAsync()).Should().Contain("A conta cliente autorizou");
        host.Connector.TestUserAuthorizations.Count.Should().Be(calls, "a conta que não é a dona não chega à criação no canal");
        (await TestUserRowsAsync()).Should().Be(rows, "nada é guardado");

        // Troca de operador: o state e o cookie de A com a sessão de B não valem, e o canal não é chamado.
        var (_, stateA, cookieA) = await AuthorizeTestUserAsync(client, TestUserHostState.Channel);
        var swapped = await CreateTestUserAsync(otherClient, other, TestUserHostState.Channel, "ok:dono", stateA, cookieA, "seller", await FreshCodeAsync(other));
        (await ProblemCodeAsync(swapped)).Should().Be("invalid_state");

        // O state do fluxo do tenant (conectar conta) não vale aqui, e o da plataforma não vale no fluxo do tenant.
        var tenantCodec = TestUsersFactory.Services.GetRequiredService<OAuthStateCodec>();
        var tenantState = tenantCodec.Create(tenancy.TenantA.Id, Guid.CreateVersion7(), TestUserHostState.Channel, DateTimeOffset.UtcNow.AddMinutes(10));
        var crossed = await CreateTestUserAsync(client, admin, TestUserHostState.Channel, "ok:dono", tenantState, cookieA, "seller", await FreshCodeAsync(admin));
        (await ProblemCodeAsync(crossed)).Should().Be("invalid_state");
        tenantCodec.Read(stateA).Should().BeNull("o state da plataforma tem outro propósito");
        host.Connector.TestUserAuthorizations.Count.Should().Be(calls);

        // "Trocar conta dona" (2FA): a próxima autorização registra a nova dona.
        var reset = await OkAsync(await client.PostAsJsonAsync(TestUsersApi + TestUserHostState.Channel + "/test-users/owner/reset", new { totpCode = await FreshCodeAsync(admin) }));
        reset.GetProperty("ownerId").ValueKind.Should().Be(JsonValueKind.Null);
        (await OkAsync(await CreateTestUserAsync(client, admin, TestUserHostState.Channel, "ok:cliente", stateA, cookieA, "buyer", await FreshCodeAsync(admin))))
            .GetProperty("ownerId").GetString().Should().Be("cliente");

        string logs;
        lock (host.Logs.Events)
        {
            logs = string.Join('\n', host.Logs.Events.Select(e => e.RenderMessage(System.Globalization.CultureInfo.InvariantCulture) + " "
                + string.Join(';', e.Properties.Select(p => p.Key + "=" + p.Value)) + " " + e.Exception));
        }

        logs.Should().NotContain(codeCanary).And.NotContain(firstState).And.NotContain(state).And.NotContain(cookie);
        await using var scope = TestUsersFactory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var audit = await db.AuditEntries.AsNoTracking().Where(e => e.EntityId.StartsWith(TestUserHostState.Channel + ":")).Select(e => e.Changes).ToListAsync();
        audit.Should().OnlyContain(c => c == null || (!c.Contains(codeCanary) && !c.Contains(firstState) && !c.Contains(TestConnector.PasswordCanary)));
        audit.Should().Contain(c => c != null && c.Contains("previousOwnerId") && c.Contains("\"dono\""));
    }

    private async Task<int> TestUserRowsAsync()
    {
        await using var scope = TestUsersFactory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().MarketplaceTestUsers.CountAsync(u => u.Channel == TestUserHostState.Channel);
    }
}
