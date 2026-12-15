using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.BuildingBlocks.WhatsApp;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.ConnectedApps;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Observability;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Hangfire;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Serilog.Core;

namespace BemAqui.Integration.Tests.Webhooks;

/// <summary>
/// ATD-06a, integração (Testcontainers, recebedor falso): o WhatsApp do ERP pelo Conecta. Enfileirar → aviso sem dado pessoal → leitura → <c>sent</c> →
/// <c>delivered</c>; leitura sem o escopo (403), de outro aplicativo (404), depois do SAIR (410); varredura só com ids; tetos com aviso; varredor e
/// <c>not_after</c>; 2FA para ligar; SAIR por categoria sem o escopo do WhatsApp; código de identidade pelo telefone; execução dupla; dois tenants;
/// canário do telefone no log. A conexão é gravada direto (o fluxo OAuth é da INT-01); os testes da classe rodam em sequência.
/// </summary>
public class WhatsAppConectaTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string HostA = "a.localhost";
    private const string HostB = "b.localhost";
    private const string Url = "https://conecta.test/avisos";
    private const string Api = "/api/v1/integration";
    private const string Scope = "conecta.send_whatsapp";

    private MemorySink Logs => tenancy.State<MemorySink>();

    private CapturingAlertSink Alerts => tenancy.State<CapturingAlertSink>();

    private WebApplicationFactory<Program> Factory => tenancy.Shared("whatsapp", b =>
    {
        b.UseSetting("Integrations:Conecta:WebhookUrl", Url);
        b.UseSetting("Integrations:Conecta:WebhookAllowedHosts:0", "conecta.test");
        b.ConfigureTestServices(s =>
        {
            s.AddHttpClient(OutboundWebhookDeliveryJob.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new FakeReceiver.Handler(tenancy.State<FakeReceiver>()));
            s.AddSingleton<ILogEventSink>(tenancy.State<MemorySink>());
            s.RemoveAll<IAlertSink>();
            s.AddSingleton<IAlertSink>(tenancy.State<CapturingAlertSink>());
            s.RemoveAll<IBackgroundJobClient>();
            s.AddSingleton<IBackgroundJobClient>(tenancy.State<CapturingJobClient>());
        });
    });

    private Tenant TenantOf(string host) => host == HostA ? tenancy.TenantA : tenancy.TenantB;

    private async Task<AsyncServiceScope> ScopeAsync(string host = HostA)
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(TenantOf(host).Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task<T> DbAsync<T>(Func<TenantDbContext, Task<T>> query, string host = HostA)
    {
        await using var scope = await ScopeAsync(host);
        return await query(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    private sealed record Owner(Guid Id, HttpClient Client, string Stamp);

    private async Task<Owner> OwnerAsync(string host = HostA)
    {
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(TenantOf(host).Id,
                [new ModuleReleaseChange("conecta", true), new ModuleReleaseChange("parties", true)], null, null)).IsSuccess.Should().BeTrue();
        }

        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        var tenant = TenantOf(host);
        var (id, stamp) = await tenancy.SeedUserAsync(tenant, "wa" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync(host))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            var groupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenant.Id, host, userId: id, stamp: stamp));
        return new Owner(id, client, stamp);
    }

    /// <summary>Conexão do Conecta ativa, inscrição de avisos na mesma transação e um token <c>bqa_</c>. <paramref name="clientId"/> outro: outro aplicativo.</summary>
    private async Task<HttpClient> ConnectAsync(Owner owner, string[] scopes, string host = HostA, string? clientId = null)
    {
        var token = AppClaims.AccessPrefix + OpaqueToken.New();
        await using (var scope = await ScopeAsync(host))
        {
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<TenantDbContext>();
            var identity = sp.GetRequiredService<IIdentityDb>();
            var now = DateTimeOffset.UtcNow;
            Guid appId;
            if (clientId is null)
            {
                foreach (var leftover in await db.OutboundSubscriptions.Where(s => s.Status != OutboundSubscriptionStatus.Ended).ToListAsync())
                {
                    leftover.End(now);
                }

                var conecta = await sp.GetRequiredService<OAuthAuthorizeService>().EnsureAppAsync(CancellationToken.None);
                foreach (var old in await identity.AppConnections.Where(c => c.AppId == conecta.Id && c.Status != AppConnectionStatus.Revoked).ToListAsync())
                {
                    old.Revoke(AppConnectionReason.Replaced, "teste", null, now);
                }

                appId = conecta.Id;
            }
            else
            {
                var other = new ConnectedApp { ClientId = clientId, Name = clientId, RequiredModule = "conecta", CreatedAt = now };
                identity.ConnectedApps.Add(other);
                appId = other.Id;
            }

            await db.SaveChangesAsync();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var connection = AppConnection.Create(appId, owner.Id, scopes, "Loja de teste", now);
            identity.AppConnections.Add(connection);
            identity.AppTokens.Add(new AppToken
            {
                TokenHash = OpaqueToken.Hash(token), Kind = AppTokenKind.Access, ConnectionId = connection.Id, FamilyId = Guid.NewGuid(), CreatedAt = now,
                ExpiresAt = now.AddMinutes(10),
            });
            await db.SaveChangesAsync();
            if (clientId is null)
            {
                await sp.GetRequiredService<IOutboundSubscriptions>().CreateForConnectionAsync(connection.Id, "conecta", null, scopes);
                await db.SaveChangesAsync();
            }

            await transaction.CommitAsync();
        }

        var app = Factory.CreateClient();
        app.DefaultRequestHeaders.Host = host;
        app.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return app;
    }

    private async Task EnableAsync(bool enabled = true, string host = HostA) => await DbAsync(async db =>
    {
        var row = await db.WhatsAppSettingsRows.FirstOrDefaultAsync();
        if (row is null)
        {
            db.WhatsAppSettingsRows.Add(new WhatsAppSettings { Enabled = enabled, UpdatedAt = DateTimeOffset.UtcNow });
        }
        else
        {
            row.Enabled = enabled;
        }

        return await db.SaveChangesAsync();
    }, host);

    private static string NewCpf()
    {
        var d = Enumerable.Range(0, 9).Select(_ => RandomNumberGenerator.GetInt32(10)).ToList();
        d[0] = d.Distinct().Count() == 1 ? (d[0] + 1) % 10 : d[0];
        int Dv(int length)
        {
            var sum = 0;
            for (var i = 0; i < length; i++)
            {
                sum += d[i] * (length + 1 - i);
            }

            return sum % 11 < 2 ? 0 : 11 - (sum % 11);
        }

        d.Add(Dv(9));
        d.Add(Dv(10));
        return string.Concat(d);
    }

    private static string NewPhone() =>"+55119" + string.Concat(Enumerable.Range(0, 8).Select(_ => RandomNumberGenerator.GetInt32(10)));

    private async Task<WhatsAppEnqueued> EnqueueAsync(string phone, string? dedup = null, string host = HostA)
    {
        await using var scope = await ScopeAsync(host);
        var sent = await scope.ServiceProvider.GetRequiredService<IWhatsAppSender>().EnqueueAsync(new WhatsAppRequest(phone, WhatsAppTemplates.IdentityCode,
            new Dictionary<string, string?> { ["first_name"] = "Maria", ["code"] = "123456" }, dedup ?? "teste:" + Guid.NewGuid().ToString("N"),
            NotAfter: DateTimeOffset.UtcNow.AddMinutes(30)));
        await scope.ServiceProvider.GetRequiredService<TenantDbContext>().SaveChangesAsync();
        return sent;
    }

    private Task<WhatsAppLog> LogAsync(Guid id, string host = HostA) => DbAsync(db => db.WhatsAppLogs.AsNoTracking().SingleAsync(l => l.Id == id), host);

    private Task SweepAsync(string host = HostA) =>
        ActivatorUtilities.CreateInstance<WhatsAppSweepJob>(Factory.Services).ExecuteAsync(TenantOf(host).Id, new WhatsAppSweepArgs(), CancellationToken.None);

    private static HttpRequestMessage Post(string url, object body, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return request;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, text);
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static string? Code(JsonElement problem) => problem.TryGetProperty("code", out var code) ? code.GetString() : null;

    [Fact]
    public async Task Enfileira_avisa_sem_dado_pessoal_o_Conecta_le_e_a_situacao_so_anda_para_a_frente()
    {
        var owner = await OwnerAsync();
        var app = await ConnectAsync(owner, [Scope]);
        await EnableAsync();
        var phone = NewPhone();
        var enqueued = await EnqueueAsync(phone, "dedup-fluxo-" + Guid.NewGuid().ToString("N"));
        enqueued.Status.Should().Be(WhatsAppStatus.Pending, enqueued.Error);

        // CA 2: o aviso vai na mesma transação, só com id, modelo e prazo.
        var evt = await DbAsync(db => db.OutboundEvents.AsNoTracking().SingleAsync(e => e.ResourceId == enqueued.Id));
        evt.Type.Should().Be(OutboundWebhookCatalog.WhatsAppMessageRequested);
        evt.Resource.Should().Be($"/api/v1/integration/whatsapp-messages/{enqueued.Id}");
        evt.Data.Should().NotContain(phone[3..]).And.NotContain("Maria").And.NotContain("123456");
        (await DbAsync(db => db.OutboundDeliveries.CountAsync(d => d.EventId == evt.Id))).Should().Be(1);

        // CA 3: leitura com o escopo, auditada com o telefone em hash.
        var message = await Json(await app.GetAsync($"{Api}/whatsapp-messages/{enqueued.Id}"), HttpStatusCode.OK);
        message.GetProperty("to").GetString().Should().Be(phone);
        message.GetProperty("template").GetString().Should().Be("identity_code");
        message.GetProperty("language").GetString().Should().Be("pt_BR");
        message.GetProperty("variables").GetProperty("code").GetString().Should().Be("123456");
        message.GetProperty("opt_in").ValueKind.Should().Be(JsonValueKind.Null, "o código de verificação é fora do opt-in");
        var audit = await DbAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.Entity == WhatsAppIntegrationService.AuditEntity && a.EntityId == enqueued.Id.ToString()).ToListAsync());
        audit.Should().ContainSingle(a => a.Action == AuditActions.SensitiveRead && a.Changes.Contains("phone:"));
        var local = phone[3..];
        audit.Should().OnlyContain(a => !a.Changes.Contains(local));

        // Mesma dedup_key devolve a mesma mensagem.
        (await EnqueueAsync(phone, (await LogAsync(enqueued.Id)).DedupKey)).Id.Should().Be(enqueued.Id);

        // CA 5: sent → delivered; repetido com a mesma chave (execução dupla) e atrasado não mudam.
        Code(await Json(await app.PostAsJsonAsync($"{Api}/whatsapp-messages/{enqueued.Id}/status", new { status = "sent" }), HttpStatusCode.BadRequest))
            .Should().Be("idempotency_key_required");
        var key = Guid.NewGuid().ToString();
        (await Json(await app.SendAsync(Post($"{Api}/whatsapp-messages/{enqueued.Id}/status", new { status = "sent", provider_message_id = "wamid.1" }, key)), HttpStatusCode.OK))
            .GetProperty("status").GetString().Should().Be("sent");
        (await Json(await app.SendAsync(Post($"{Api}/whatsapp-messages/{enqueued.Id}/status", new { status = "sent", provider_message_id = "wamid.1" }, key)), HttpStatusCode.OK))
            .GetProperty("status").GetString().Should().Be("sent");
        (await Json(await app.SendAsync(Post($"{Api}/whatsapp-messages/{enqueued.Id}/status", new { status = "delivered" })), HttpStatusCode.OK))
            .GetProperty("status").GetString().Should().Be("delivered");
        (await Json(await app.SendAsync(Post($"{Api}/whatsapp-messages/{enqueued.Id}/status", new { status = "sent" })), HttpStatusCode.OK))
            .GetProperty("status").GetString().Should().Be("delivered", "só para a frente");
        var log = await LogAsync(enqueued.Id);
        log.ProviderMessageId.Should().Be("wamid.1");
        log.Variables.Should().NotContain("123456", "o código sai do log depois do envio");

        // Depois de enviada, a leitura responde 410.
        Code(await Json(await app.GetAsync($"{Api}/whatsapp-messages/{enqueued.Id}"), HttpStatusCode.Gone)).Should().Be("message_not_sendable");

        // Canário: o telefone nunca vai para log.
        string text;
        lock (Logs.Events)
        {
            text = string.Join("\n", Logs.Events.Select(e => e.RenderMessage(System.Globalization.CultureInfo.InvariantCulture) + " " + string.Join(" ", e.Properties.Values)));
        }

        text.Should().NotContain(phone[3..]);
    }

    [Fact]
    public async Task Sem_escopo_403_outro_aplicativo_404_outro_tenant_404_e_SAIR_transacional_cancela_sem_o_escopo()
    {
        var owner = await OwnerAsync();
        var app = await ConnectAsync(owner, [Scope]);
        await EnableAsync();
        var phone = NewPhone();
        var enqueued = await EnqueueAsync(phone);
        enqueued.Status.Should().Be(WhatsAppStatus.Pending, enqueued.Error);

        var other = await ConnectAsync(owner, [Scope], clientId: "outro-" + Guid.NewGuid().ToString("N")[..6]);
        Code(await Json(await other.GetAsync($"{Api}/whatsapp-messages/{enqueued.Id}"), HttpStatusCode.NotFound)).Should().Be("not_found");
        (await Json(await other.GetAsync($"{Api}/whatsapp-messages?status=pending"), HttpStatusCode.OK)).GetProperty("items").GetArrayLength().Should().Be(0);

        var ownerB = await OwnerAsync(HostB);
        var appB = await ConnectAsync(ownerB, [Scope], HostB);
        Code(await Json(await appB.GetAsync($"{Api}/whatsapp-messages/{enqueued.Id}"), HttpStatusCode.NotFound)).Should().Be("not_found", "mensagem de outra empresa");

        // Conexão nova do Conecta sem o escopo do WhatsApp: ler é 403; o SAIR vale (rota da própria conexão).
        var noScope = await ConnectAsync(owner, ["parties.view"]);
        Code(await Json(await noScope.GetAsync($"{Api}/whatsapp-messages/{enqueued.Id}"), HttpStatusCode.Forbidden)).Should().Be("insufficient_scope");

        var marketing = await Json(await noScope.SendAsync(Post($"{Api}/whatsapp-opt-outs",
            new { to = phone, keyword = "SAIR PROMO", category = "marketing", action = "stop", occurred_at = DateTimeOffset.UtcNow })), HttpStatusCode.OK);
        marketing.GetProperty("applied").GetBoolean().Should().BeFalse();
        (await LogAsync(enqueued.Id)).Status.Should().Be(WhatsAppStatus.Pending, "marketing não derruba o opt-in do ERP");

        var stop = await Json(await noScope.SendAsync(Post($"{Api}/whatsapp-opt-outs",
            new { to = phone, keyword = "SAIR", category = "transactional", action = "stop", occurred_at = DateTimeOffset.UtcNow })), HttpStatusCode.OK);
        stop.GetProperty("applied").GetBoolean().Should().BeTrue();
        var cancelled = await LogAsync(enqueued.Id);
        cancelled.Status.Should().Be(WhatsAppStatus.Cancelled);
        cancelled.Error.Should().Be(WhatsAppRules.OptedOutReason);
        var row = await DbAsync(db => db.WhatsAppOptOuts.AsNoTracking().SingleAsync(o => o.Phone == phone));

        // VOLTAR limpa a marca sem mexer no SAIR (o opt-in não volta); o texto do cliente não é guardado.
        (await Json(await noScope.SendAsync(Post($"{Api}/whatsapp-opt-outs",
            new { to = phone, keyword = "VOLTAR", category = "all", action = "resume", occurred_at = DateTimeOffset.UtcNow })), HttpStatusCode.OK)).GetProperty("applied").GetBoolean().Should().BeTrue();
        var resumed = await DbAsync(db => db.WhatsAppOptOuts.AsNoTracking().SingleAsync(o => o.Phone == phone));
        resumed.ResumedAt.Should().NotBeNull();
        resumed.OptedOutAt.Should().Be(row.OptedOutAt);
        await using (var scope = await ScopeAsync())
        {
            (await scope.ServiceProvider.GetRequiredService<WhatsAppDispatcher>().OptedOutAtAsync(phone)).Should().Be(row.OptedOutAt, "VOLTAR não recria o opt-in");
        }

        var trail = await DbAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.Action == AuditActions.WhatsAppOptOut).Select(a => a.Changes).ToListAsync());
        trail.Should().Contain(c => c.Contains("Pediu para sair pelo WhatsApp")).And.Contain(c => c.Contains("Pediu para voltar pelo WhatsApp"));
        var digits = phone[3..];
        trail.Should().OnlyContain(c => !c.Contains(digits) && !c.Contains("SAIR PROMO") && !c.Contains("VOLTAR\""));

        Code(await Json(await noScope.SendAsync(Post($"{Api}/whatsapp-opt-outs", new { to = "abc", category = "all", action = "stop", occurred_at = DateTimeOffset.UtcNow })),
            HttpStatusCode.UnprocessableEntity)).Should().Be("validation");
    }

    [Fact]
    public async Task Varredura_so_ids_paginada_e_leitura_depois_do_SAIR_410()
    {
        var owner = await OwnerAsync();
        var app = await ConnectAsync(owner, [Scope]);
        await EnableAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            ids.Add((await EnqueueAsync(NewPhone())).Id);
        }

        var page = await Json(await app.GetAsync($"{Api}/whatsapp-messages?status=pending&page=1&pageSize=2"), HttpStatusCode.OK);
        page.GetProperty("items").GetArrayLength().Should().Be(2);
        page.GetProperty("total").GetInt32().Should().BeGreaterThanOrEqualTo(3);
        foreach (var item in page.GetProperty("items").EnumerateArray())
        {
            item.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("id", "not_after");
        }

        // O SAIR chegou entre o aviso e a leitura: 410 (repetido com a mesma chave, a mesma resposta).
        var log = await LogAsync(ids[0]);
        var key = Guid.NewGuid().ToString();
        var body = new { to = log.To, keyword = "SAIR", category = "all", action = "stop", occurred_at = DateTimeOffset.UtcNow };
        (await Json(await app.SendAsync(Post($"{Api}/whatsapp-opt-outs", body, key)), HttpStatusCode.OK)).GetProperty("applied").GetBoolean().Should().BeTrue();
        (await Json(await app.SendAsync(Post($"{Api}/whatsapp-opt-outs", body, key)), HttpStatusCode.OK)).GetProperty("applied").GetBoolean().Should().BeTrue();
        Code(await Json(await app.GetAsync($"{Api}/whatsapp-messages/{ids[0]}"), HttpStatusCode.Gone)).Should().Be("message_not_sendable");
        (await Json(await app.GetAsync($"{Api}/whatsapp-messages?status=sent"), HttpStatusCode.UnprocessableEntity)).ValueKind.Should().Be(JsonValueKind.Object);
    }

    [Fact]
    public async Task Sem_conexao_ou_desligado_falha_com_alerta_e_ligar_exige_2FA()
    {
        var owner = await OwnerAsync();
        await ConnectAsync(owner, ["parties.view"]);
        await EnableAsync();
        var failed = await EnqueueAsync(NewPhone());
        failed.Status.Should().Be(WhatsAppStatus.Failed);
        failed.Error.Should().Be(WhatsAppRules.NotConnectedReason);
        Alerts.Raised.Should().Contain(a => a.Kind == AlertKinds.WhatsApp && a.Tenant == tenancy.TenantA.Key);

        // CA 6: a tela mostra o que falta; ligar sem o Conecta pronto é recusado; ligar e desligar pedem 2FA de novo.
        var view = await Json(await owner.Client.GetAsync("/api/v1/whatsapp-settings"), HttpStatusCode.OK);
        view.GetProperty("connection").GetString().Should().Be("active");
        view.GetProperty("nextStep").GetString().Should().Be(WhatsAppSettingsService.ReauthorizeStep);
        Code(await Json(await owner.Client.PutAsJsonAsync("/api/v1/whatsapp-settings", new { enabled = true }), HttpStatusCode.Forbidden)).Should().Be("two_factor_required");

        var recent = Factory.CreateClient();
        recent.DefaultRequestHeaders.Host = HostA;
        recent.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            TestTokens.Create(tenancy.TenantA.Id, HostA, userId: owner.Id, stamp: owner.Stamp, otpAt: DateTimeOffset.UtcNow));
        Code(await Json(await recent.PutAsJsonAsync("/api/v1/whatsapp-settings", new { enabled = true }), HttpStatusCode.UnprocessableEntity)).Should().Be("whatsapp_not_ready");

        await ConnectAsync(owner, [Scope]);
        (await Json(await recent.PutAsJsonAsync("/api/v1/whatsapp-settings", new { enabled = false }), HttpStatusCode.OK)).GetProperty("enabled").GetBoolean().Should().BeFalse();
        var off = await EnqueueAsync(NewPhone());
        off.Status.Should().Be(WhatsAppStatus.Failed);
        off.Error.Should().Be(WhatsAppRules.DisabledReason);
        var on = await Json(await recent.PutAsJsonAsync("/api/v1/whatsapp-settings", new { enabled = true }), HttpStatusCode.OK);
        on.GetProperty("enabled").GetBoolean().Should().BeTrue();
        on.GetProperty("ready").GetBoolean().Should().BeTrue();
        on.GetProperty("recent").EnumerateArray().Should().OnlyContain(m => m.GetProperty("to").GetString()!.StartsWith("(**)", StringComparison.Ordinal));
        (await DbAsync(db => db.AuditEntries.AnyAsync(a => a.Entity == nameof(WhatsAppSettings)))).Should().BeTrue();
    }

    [Fact]
    public async Task Teto_por_destinatario_segura_para_amanha_e_avisa_os_Proprietarios()
    {
        var owner = await OwnerAsync();
        await ConnectAsync(owner, [Scope]);
        await EnableAsync();
        var phone = NewPhone();
        for (var i = 0; i < 3; i++)
        {
            (await EnqueueAsync(phone)).Status.Should().Be(WhatsAppStatus.Pending);
        }

        var held = await EnqueueAsync(phone);
        held.Status.Should().Be(WhatsAppStatus.Held);
        held.Error.Should().Be(WhatsAppRules.DailyCapReason);
        (await LogAsync(held.Id)).ScheduledFor.Should().BeAfter(DateTimeOffset.UtcNow);

        await SweepAsync();
        (await DbAsync(db => db.Notifications.AnyAsync(n => n.UserId == owner.Id && n.Type == WhatsAppIntegrationService.CapNotification))).Should().BeTrue();
        Alerts.Raised.Should().Contain(a => a.Kind == AlertKinds.WhatsApp && a.Summary.Contains("limite"));
    }

    [Fact]
    public async Task Varredor_reenvia_uma_vez_vence_no_prazo_e_tres_falhas_param_com_alerta()
    {
        var owner = await OwnerAsync();
        var app = await ConnectAsync(owner, [Scope]);
        await EnableAsync();
        var message = await EnqueueAsync(NewPhone());
        var old = DateTimeOffset.UtcNow.AddMinutes(-20);
        await DbAsync(db => db.WhatsAppLogs.Where(l => l.Id == message.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.LastNoticeAt, old)));
        await SweepAsync();
        await DbAsync(db => db.WhatsAppLogs.Where(l => l.Id == message.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.LastNoticeAt, old)));
        await SweepAsync();
        (await LogAsync(message.Id)).Notices.Should().Be(2, "o aviso é reenviado uma vez só");
        (await DbAsync(db => db.OutboundEvents.CountAsync(e => e.ResourceId == message.Id))).Should().Be(2);

        await DbAsync(db => db.WhatsAppLogs.Where(l => l.Id == message.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.NotAfter, DateTimeOffset.UtcNow.AddMinutes(-1))));
        await SweepAsync();
        var expired = await LogAsync(message.Id);
        expired.Status.Should().Be(WhatsAppStatus.Failed);
        expired.Error.Should().Be(WhatsAppRules.NotConfirmedReason);

        // CA 5: falha volta para a fila com espera; na 3ª, Failed, alerta e aviso aos Proprietários.
        var retried = await EnqueueAsync(NewPhone());
        (await Json(await app.SendAsync(Post($"{Api}/whatsapp-messages/{retried.Id}/status", new { status = "failed", reason = "número 11987654321 sem WhatsApp" })), HttpStatusCode.OK))
            .GetProperty("status").GetString().Should().Be("queued");
        var queued = await LogAsync(retried.Id);
        queued.Attempts.Should().Be(1);
        queued.ScheduledFor.Should().BeAfter(DateTimeOffset.UtcNow);
        queued.Error.Should().NotContain("987654321");
        await DbAsync(db => db.WhatsAppLogs.Where(l => l.Id == retried.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.ScheduledFor, DateTimeOffset.UtcNow.AddMinutes(-1))));
        await SweepAsync();
        (await LogAsync(retried.Id)).Status.Should().Be(WhatsAppStatus.Pending, "liberada de novo na hora");
        await DbAsync(db => db.WhatsAppLogs.Where(l => l.Id == retried.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.Attempts, 2)));
        (await Json(await app.SendAsync(Post($"{Api}/whatsapp-messages/{retried.Id}/status", new { status = "failed", reason = "erro" })), HttpStatusCode.OK))
            .GetProperty("status").GetString().Should().Be("failed");
        Alerts.Raised.Should().Contain(a => a.Kind == AlertKinds.WhatsApp && a.Summary.Contains("tentativas"));
        (await DbAsync(db => db.Notifications.AnyAsync(n => n.UserId == owner.Id && n.Type == WhatsAppIntegrationService.FailedNotification))).Should().BeTrue();
    }

    [Fact]
    public async Task Codigo_de_identidade_pelo_telefone_sai_pelo_Conecta()
    {
        var owner = await OwnerAsync();
        var app = await ConnectAsync(owner, [Scope, "parties.view"]);
        await EnableAsync();
        var phone = NewPhone();
        var party = await owner.Client.PostAsJsonAsync("/api/v1/parties", new
        {
            kind = "PF", document = NewCpf(), legalName = "Maria Cliente", tradeName = (string?)null, roles = new[] { "Customer" }, email = (string?)null,
            phone = phone[3..],
        });
        var partyId = (await Json(party, HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var started = await Json(await app.SendAsync(Post($"{Api}/customers/{partyId}/identity-challenges", new { channel = "phone" })), HttpStatusCode.Created);
        started.GetProperty("channel").GetString().Should().Be("phone");
        started.GetProperty("maskedDestination").GetString().Should().StartWith("(**)").And.NotContain(phone[3..9]);
        var log = await DbAsync(db => db.WhatsAppLogs.AsNoTracking().SingleAsync(l => l.RelatedId == partyId));
        log.Template.Should().Be(WhatsAppTemplates.IdentityCode);
        log.Status.Should().Be(WhatsAppStatus.Pending);
        log.To.Should().Be(phone);
        log.NotAfter.Should().BeBefore(DateTimeOffset.UtcNow.AddMinutes(11));
    }

    private Task<List<OutboundEvent>> OptOutEventsAsync(Guid rowId, string host = HostA) =>
        DbAsync(db => db.OutboundEvents.AsNoTracking().Where(e => e.Type == OutboundWebhookCatalog.WhatsAppOptOutChanged && e.ResourceId == rowId)
            .OrderBy(e => e.CreatedAt).ToListAsync(), host);

    private Task<WhatsAppOptOut> OptOutRowAsync(string phone, string host = HostA) =>
        DbAsync(db => db.WhatsAppOptOuts.AsNoTracking().SingleAsync(o => o.Phone == phone), host);

    /// <summary>Cliente do mesmo dono com a prova recente do 2FA (claim <c>otp_at</c>): o "Pediu para voltar" exige (revisão E2).</summary>
    private HttpClient StepUp(Owner owner, string host = HostA)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            TestTokens.Create(TenantOf(host).Id, host, userId: owner.Id, stamp: owner.Stamp, otpAt: DateTimeOffset.UtcNow));
        return client;
    }

    private static Task<HttpResponseMessage> MarkAsync(HttpClient client, string phone, string action, string? reason = null) =>
        client.PostAsJsonAsync("/api/v1/whatsapp-opt-outs", new { phone, action, reason });

    private async Task<string> PhoneHashAsync(string phone, string host = HostA)
    {
        await using var scope = await ScopeAsync(host);
        return scope.ServiceProvider.GetRequiredService<PhoneAuditHash>().Of(TenantOf(host).Id, phone);
    }

    private Task<List<string>> OptOutAuditAsync(string host = HostA) =>
        DbAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.Entity == WhatsAppIntegrationService.OptOutEntity).Select(a => a.Changes).ToListAsync(), host);

    /// <summary>
    /// ATD-06a CA 11: "Pediu para sair" marcado no ERP cancela o que não saiu e grava o aviso <c>whatsapp_opt_out.changed</c> sem telefone, entregue só à
    /// inscrição do Conecta da empresa (filtro por dono, PR #416); o Conecta lê o telefone na rota da própria conexão e reconcilia os vigentes. Repetido não
    /// avisa de novo e responde igual (E6); o VOLTAR avisa <c>resume</c>; o SAIR que veio do Conecta nunca gera o aviso nem é lido de volta (sem laço).
    /// Auditoria com HMAC do telefone (E4), sem o número.
    /// </summary>
    [Fact]
    public async Task Pediu_para_sair_no_ERP_avisa_so_o_Conecta_sem_telefone_e_o_Conecta_le_e_reconcilia()
    {
        var owner = await OwnerAsync();
        await ConnectAsync(owner, [Scope]);
        await EnableAsync();
        var phone = NewPhone();
        var pending = await EnqueueAsync(phone);
        pending.Status.Should().Be(WhatsAppStatus.Pending, pending.Error);

        // Outro aplicativo com inscrição que assina o mesmo tipo (entrou por fora): não recebe, porque o aviso tem dono.
        var otherSubscription = await DbAsync(async db =>
        {
            var conecta = await db.OutboundSubscriptions.AsNoTracking().FirstAsync(s => s.ClientId == "conecta" && s.Status == OutboundSubscriptionStatus.Active);
            conecta.Events.Should().Contain(OutboundWebhookCatalog.WhatsAppOptOutChanged, "a conexão nova do Conecta assina o aviso novo");
            var other = OutboundSubscription.Create(Guid.NewGuid(), "outro-" + Guid.NewGuid().ToString("N")[..6], Url, [OutboundWebhookCatalog.WhatsAppOptOutChanged],
                "cifra", DateTimeOffset.UtcNow);
            db.OutboundSubscriptions.Add(other);
            await db.SaveChangesAsync();
            return other.Id;
        });

        var first = await MarkAsync(owner.Client, phone, "stop");
        var firstText = await first.Content.ReadAsStringAsync();
        var marked = await Json(first, HttpStatusCode.OK);
        marked.GetProperty("optedOut").GetBoolean().Should().BeTrue();
        marked.GetProperty("conecta").GetString().Should().Be(WhatsAppOptOutConecta.Linked);
        marked.GetProperty("phone").GetString().Should().NotContain(phone[5..]);
        marked.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["phone", "optedOut", "conecta"], "a resposta não diz se já estava marcado nem desde quando (E6)");
        (await LogAsync(pending.Id)).Status.Should().Be(WhatsAppStatus.Cancelled);

        var row = await OptOutRowAsync(phone);
        row.Source.Should().Be(WhatsAppOptOutSources.Erp);
        var evt = (await OptOutEventsAsync(row.Id)).Should().ContainSingle().Subject;
        evt.Resource.Should().Be($"/api/v1/integration/whatsapp-opt-outs/{row.Id}");
        evt.Data.Should().NotContain(phone[3..]).And.Contain("\"stop\"");
        var deliveries = await DbAsync(db => db.OutboundDeliveries.AsNoTracking().Where(d => d.EventId == evt.Id).Select(d => d.SubscriptionId).ToListAsync());
        deliveries.Should().ContainSingle().And.NotContain(otherSubscription);

        // O Conecta lê o telefone (rota da própria conexão, sem o escopo do WhatsApp) e reconcilia já com o telefone (C2).
        var noScope = await ConnectAsync(owner, ["parties.view"]);
        var change = await Json(await noScope.GetAsync($"{Api}/whatsapp-opt-outs/{row.Id}"), HttpStatusCode.OK);
        change.GetProperty("to").GetString().Should().Be(phone);
        change.GetProperty("action").GetString().Should().Be("stop");
        var page = await Json(await noScope.GetAsync($"{Api}/whatsapp-opt-outs?limit=100"), HttpStatusCode.OK);
        var item = page.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == row.Id);
        item.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("id", "to", "occurred_at");
        item.GetProperty("to").GetString().Should().Be(phone);

        // Repetido: não muda nem avisa de novo, e a resposta é a mesma (E6).
        var again = await MarkAsync(owner.Client, phone, "stop");
        (await again.Content.ReadAsStringAsync()).Should().Be(firstText);
        (await OptOutEventsAsync(row.Id)).Should().HaveCount(1);

        // VOLTAR marcado no ERP (2FA e motivo): avisa resume, sai da reconciliação e o opt-in não volta.
        var app = await ConnectAsync(owner, [Scope]);
        (await Json(await MarkAsync(StepUp(owner), phone, "resume", "Pediu por e-mail"), HttpStatusCode.OK)).GetProperty("optedOut").GetBoolean().Should().BeFalse();
        (await OptOutEventsAsync(row.Id)).Select(e => e.Data!.Contains("\"resume\"", StringComparison.Ordinal)).Should().Equal(false, true);
        (await Json(await app.GetAsync($"{Api}/whatsapp-opt-outs/{row.Id}"), HttpStatusCode.OK)).GetProperty("action").GetString().Should().Be("resume");
        (await Json(await app.GetAsync($"{Api}/whatsapp-opt-outs"), HttpStatusCode.OK)).GetProperty("items").EnumerateArray()
            .Should().NotContain(i => i.GetProperty("id").GetGuid() == row.Id);
        await using (var scope = await ScopeAsync())
        {
            (await scope.ServiceProvider.GetRequiredService<WhatsAppDispatcher>().OptedOutAtAsync(phone)).Should().Be(row.OptedOutAt, "VOLTAR não recria o opt-in");
        }

        // SAIR que veio do Conecta: muda a marca, mas não avisa o Conecta nem é lido de volta (sem laço); marcar por cima no ERP não muda nada.
        var fromConecta = NewPhone();
        (await Json(await app.SendAsync(Post($"{Api}/whatsapp-opt-outs",
            new { to = fromConecta, keyword = "SAIR", category = "transactional", action = "stop", occurred_at = DateTimeOffset.UtcNow })), HttpStatusCode.OK))
            .GetProperty("applied").GetBoolean().Should().BeTrue();
        var conectaRow = await OptOutRowAsync(fromConecta);
        Code(await Json(await app.GetAsync($"{Api}/whatsapp-opt-outs/{conectaRow.Id}"), HttpStatusCode.NotFound)).Should().Be("not_found");
        (await Json(await MarkAsync(owner.Client, fromConecta, "stop"), HttpStatusCode.OK)).GetProperty("optedOut").GetBoolean().Should().BeTrue();
        (await OptOutEventsAsync(conectaRow.Id)).Should().BeEmpty();

        // Auditoria: o HMAC com pepper do servidor (E4), nunca o número nem o SHA-256 sem chave.
        var digits = phone[3..];
        var audits = await OptOutAuditAsync();
        var hmac = await PhoneHashAsync(phone);
        hmac.Should().StartWith(PhoneAuditHash.Prefix);
        audits.Should().Contain(c => c.Contains(WhatsAppOptOutService.MarkedOutText) && c.Contains(hmac)).And.OnlyContain(c => !c.Contains(digits));
        audits.Should().NotContain(c => c.Contains(IntegrationData.TermHash(tenancy.TenantA.Id, "phone", phone)));
        audits.Should().Contain(c => c.Contains("Pediu por e-mail"), "o motivo da volta fica na auditoria");
        string text;
        lock (Logs.Events)
        {
            text = string.Join("\n", Logs.Events.Select(e => e.RenderMessage(System.Globalization.CultureInfo.InvariantCulture) + " " + string.Join(" ", e.Properties.Values)));
        }

        text.Should().NotContain(digits);
        Code(await Json(await MarkAsync(owner.Client, "abc", "stop"), HttpStatusCode.UnprocessableEntity)).Should().Be("validation");
    }

    /// <summary>
    /// Revisão E2: o "Pediu para voltar" exige o 2FA recente e o motivo, e é recusado (422) quando quem pediu para sair foi o próprio titular pelo WhatsApp.
    /// O "Pediu para sair" não pede 2FA (protege o titular).
    /// </summary>
    [Fact]
    public async Task Pediu_para_voltar_exige_2FA_e_motivo_e_nao_desfaz_o_SAIR_do_titular()
    {
        var owner = await OwnerAsync();
        var app = await ConnectAsync(owner, [Scope]);
        await EnableAsync();
        var phone = NewPhone();
        await Json(await MarkAsync(owner.Client, phone, "stop"), HttpStatusCode.OK);

        Code(await Json(await MarkAsync(owner.Client, phone, "resume", "Pediu por e-mail"), HttpStatusCode.Forbidden)).Should().Be("two_factor_required");
        (await OptOutRowAsync(phone)).Active.Should().BeTrue("sem 2FA nada muda");
        var stepUp = StepUp(owner);
        var noReason = await Json(await MarkAsync(stepUp, phone, "resume"), HttpStatusCode.UnprocessableEntity);
        noReason.GetProperty("errors").TryGetProperty("reason", out _).Should().BeTrue();
        (await Json(await MarkAsync(stepUp, phone, "resume", "  ab "), HttpStatusCode.UnprocessableEntity)).GetProperty("errors").TryGetProperty("reason", out _)
            .Should().BeTrue();
        (await OptOutRowAsync(phone)).Active.Should().BeTrue();

        // SAIR do próprio titular pelo WhatsApp (CA 9): o ERP não desfaz.
        var holder = NewPhone();
        (await Json(await app.SendAsync(Post($"{Api}/whatsapp-opt-outs",
            new { to = holder, keyword = "SAIR", category = "transactional", action = "stop", occurred_at = DateTimeOffset.UtcNow })), HttpStatusCode.OK))
            .GetProperty("applied").GetBoolean().Should().BeTrue();
        var refused = await Json(await MarkAsync(stepUp, holder, "resume", "Ligou pedindo para voltar"), HttpStatusCode.UnprocessableEntity);
        Code(refused).Should().Be(WhatsAppOptOutService.ByHolderCode);
        refused.GetProperty("detail").GetString().Should().Be("Quem pediu para sair pelo WhatsApp volta mandando VOLTAR no WhatsApp.");
        (await OptOutRowAsync(holder)).Active.Should().BeTrue();

        (await Json(await MarkAsync(stepUp, phone, "resume", "Ligou pedindo para voltar"), HttpStatusCode.OK)).GetProperty("optedOut").GetBoolean().Should().BeFalse();
        (await OptOutRowAsync(phone)).Active.Should().BeFalse();
    }

    /// <summary>
    /// Revisão E1: conexão do Conecta que não assina o aviso (de antes dele) não recebe e a resposta pede para autorizar de novo, sem dizer "não conectado";
    /// inscrição retida (conexão suspensa) recebe o aviso retido, que o publicador solta quando a conexão volta.
    /// </summary>
    [Fact]
    public async Task Conexao_que_nao_assina_pede_nova_autorizacao_e_inscricao_retida_recebe_o_aviso_retido()
    {
        var owner = await OwnerAsync();
        await ConnectAsync(owner, [Scope]);
        await DbAsync(async db =>
        {
            var subscription = await db.OutboundSubscriptions.FirstAsync(s => s.ClientId == "conecta" && s.Status == OutboundSubscriptionStatus.Active);
            subscription.Events = subscription.Events.Where(e => e != OutboundWebhookCatalog.WhatsAppOptOutChanged).ToArray();
            return await db.SaveChangesAsync();
        });

        var phone = NewPhone();
        (await Json(await MarkAsync(owner.Client, phone, "stop"), HttpStatusCode.OK)).GetProperty("conecta").GetString().Should().Be(WhatsAppOptOutConecta.Reauthorize);
        (await OptOutEventsAsync((await OptOutRowAsync(phone)).Id)).Should().BeEmpty();

        await DbAsync(async db =>
        {
            var subscription = await db.OutboundSubscriptions.FirstAsync(s => s.ClientId == "conecta" && s.Status == OutboundSubscriptionStatus.Active);
            subscription.Events = [.. subscription.Events, OutboundWebhookCatalog.WhatsAppOptOutChanged];
            subscription.Hold();
            return await db.SaveChangesAsync();
        });

        var held = NewPhone();
        (await Json(await MarkAsync(owner.Client, held, "stop"), HttpStatusCode.OK)).GetProperty("conecta").GetString().Should().Be(WhatsAppOptOutConecta.Linked);
        var evt = (await OptOutEventsAsync((await OptOutRowAsync(held)).Id)).Should().ContainSingle().Subject;
        (await DbAsync(db => db.OutboundDeliveries.AsNoTracking().Where(d => d.EventId == evt.Id).Select(d => d.Status).ToListAsync()))
            .Should().Equal(OutboundDeliveryStatus.Held);
    }

    /// <summary>
    /// Revisão E3: a reconciliação anda por cursor (desde quando, id); um VOLTAR no meio da leitura não faz pular o item seguinte (o Skip/Take pulava).
    /// Cursor inválido é 422. Cada página é auditada com o HMAC dos telefones lidos.
    /// </summary>
    [Fact]
    public async Task Reconciliacao_por_cursor_nao_pula_item_quando_a_lista_muda_no_meio()
    {
        var owner = await OwnerAsync();
        var app = await ConnectAsync(owner, [Scope]);
        var phones = new[] { NewPhone(), NewPhone(), NewPhone() };
        var rows = new List<WhatsAppOptOut>();
        foreach (var phone in phones)
        {
            await Json(await MarkAsync(owner.Client, phone, "stop"), HttpStatusCode.OK);
            rows.Add(await OptOutRowAsync(phone));
        }

        var before = new OutboundEventFeed.EventCursor(rows[0].OptedOutAt.AddTicks(-10), Guid.Empty).Encode();
        var first = await Json(await app.GetAsync($"{Api}/whatsapp-opt-outs?after={before}&limit=2"), HttpStatusCode.OK);
        first.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Should().Equal(rows[0].Id, rows[1].Id);
        first.GetProperty("hasMore").GetBoolean().Should().BeTrue();

        // O primeiro volta no meio da leitura: com Skip/Take a página 2 começaria no terceiro da lista nova e pularia o rows[2].
        await Json(await MarkAsync(StepUp(owner), phones[0], "resume", "Pediu por e-mail"), HttpStatusCode.OK);
        var next = first.GetProperty("nextCursor").GetString();
        var second = await Json(await app.GetAsync($"{Api}/whatsapp-opt-outs?after={next}&limit=2"), HttpStatusCode.OK);
        second.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Should().StartWith(rows[2].Id);

        Code(await Json(await app.GetAsync($"{Api}/whatsapp-opt-outs?after=lixo"), HttpStatusCode.UnprocessableEntity)).Should().Be("validation");
        Code(await Json(await app.GetAsync($"{Api}/whatsapp-opt-outs?limit=101"), HttpStatusCode.UnprocessableEntity)).Should().Be("validation");
        var hash = await PhoneHashAsync(phones[2]);
        (await OptOutAuditAsync()).Should().Contain(c => c.Contains("\"phones\"", StringComparison.Ordinal) && c.Contains(hash, StringComparison.Ordinal));
    }

    /// <summary>
    /// ATD-06a CA 11: sem conexão do Conecta, a marca vale no ERP e nada fica em fila (nenhum aviso). IDOR: a marca de uma empresa não é lida nem
    /// listada pela conexão de outra, e aplicativo que não é o Conecta recebe 404 na leitura e na reconciliação (falha fechada, E5).
    /// </summary>
    [Fact]
    public async Task Sem_conexao_nao_avisa_e_outra_empresa_ou_outro_aplicativo_nao_le()
    {
        var ownerB = await OwnerAsync(HostB);
        await using (var scope = await ScopeAsync(HostB))
        {
            var identity = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            foreach (var connection in await identity.AppConnections.Where(c => c.Status != AppConnectionStatus.Revoked).ToListAsync())
            {
                connection.Revoke(AppConnectionReason.Replaced, "teste", null, DateTimeOffset.UtcNow);
            }

            await scope.ServiceProvider.GetRequiredService<TenantDbContext>().SaveChangesAsync();
        }

        var phoneB = NewPhone();
        var marked = await Json(await MarkAsync(ownerB.Client, phoneB, "stop"), HttpStatusCode.OK);
        marked.GetProperty("conecta").GetString().Should().Be(WhatsAppOptOutConecta.NotConnected);
        var rowB = await OptOutRowAsync(phoneB, HostB);
        (await OptOutEventsAsync(rowB.Id, HostB)).Should().BeEmpty("sem conexão não há inscrição: nada fica em fila");

        // A conexão da empresa A não enxerga a marca da B: 404 e fora da reconciliação.
        var ownerA = await OwnerAsync();
        var appA = await ConnectAsync(ownerA, [Scope]);
        Code(await Json(await appA.GetAsync($"{Api}/whatsapp-opt-outs/{rowB.Id}"), HttpStatusCode.NotFound)).Should().Be("not_found");
        var phoneA = NewPhone();
        await Json(await MarkAsync(ownerA.Client, phoneA, "stop"), HttpStatusCode.OK);
        var rowA = await OptOutRowAsync(phoneA);
        var ids = new List<Guid>();
        string? after = null;
        for (var i = 0; i < 100; i++)
        {
            var page = await Json(await appA.GetAsync($"{Api}/whatsapp-opt-outs" + (after is null ? string.Empty : "?after=" + after)), HttpStatusCode.OK);
            ids.AddRange(page.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()));
            after = page.GetProperty("nextCursor").GetString();
            if (!page.GetProperty("hasMore").GetBoolean())
            {
                break;
            }
        }

        ids.Should().Contain(rowA.Id).And.NotContain(rowB.Id);

        // A conexão nova da B não lê a marca da A.
        var appB = await ConnectAsync(ownerB, [Scope], HostB);
        Code(await Json(await appB.GetAsync($"{Api}/whatsapp-opt-outs/{rowA.Id}"), HttpStatusCode.NotFound)).Should().Be("not_found");

        // Outro aplicativo da mesma empresa que não é o Conecta: 404 na leitura e na reconciliação (falha fechada, nunca lista vazia).
        var other = await ConnectAsync(ownerA, [Scope], clientId: "outro-" + Guid.NewGuid().ToString("N")[..6]);
        Code(await Json(await other.GetAsync($"{Api}/whatsapp-opt-outs/{rowA.Id}"), HttpStatusCode.NotFound)).Should().Be("not_found");
        Code(await Json(await other.GetAsync($"{Api}/whatsapp-opt-outs"), HttpStatusCode.NotFound)).Should().Be("not_found");
    }
}
