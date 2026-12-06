using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Health;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00d2: a Saúde da integração com PostgreSQL real: o resumo por conta, a resposta sem dado sensível, o isolamento entre empresas, a tela que abre com a fila parada,
/// e os eventos urgentes (sino e e-mail agrupado, janela, preferência, evento resolvido). Usa o host da fila (relógio controlado); a classe roda um teste por vez.
/// </summary>
public class ChannelHealthTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly QueueHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static async Task<JsonElement> JsonAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static JsonElement Row(JsonElement list, Guid accountId) => list.EnumerateArray().Single(e => e.GetProperty("accountId").GetGuid() == accountId);

    // ---- CA 2: chip único por conta
    [Fact]
    public async Task Cada_conta_tem_um_chip_e_o_motivo_e_canal_desligado_nao_e_parado()
    {
        var (_, client) = await _h.OwnerAsync(A);
        var ok = await _h.AccountAsync(A, QueueHarness.Basic);
        var expired = await _h.AccountAsync(A, QueueHarness.Basic, a => a.MarkAccessExpired("Reautorize no canal."));
        var off = await _h.AccountAsync(A, "semconector");
        var summary = await JsonAsync(client, "/api/v1/marketplaces/health");
        (Row(summary, ok).GetProperty("chip").GetString(), Row(summary, ok).GetProperty("reason").GetString()).Should().Be(("Ok", "ok"));
        (Row(summary, expired).GetProperty("chip").GetString(), Row(summary, expired).GetProperty("reason").GetString()).Should().Be(("Stopped", "access_expired"));
        (Row(summary, off).GetProperty("chip").GetString(), Row(summary, off).GetProperty("reason").GetString()).Should().Be(("NotReleased", "not_released"));
        Row(summary, off).GetProperty("status").GetString().Should().Be("Connected", "a situação gravada não muda");
    }

    // ---- CA 3 e 5: fila parada; a tela lê as tabelas
    [Fact]
    public async Task Com_a_fila_parada_a_saude_abre_e_mostra_a_fila_atrasada()
    {
        Probe.Reset();
        QueueTokens.Blocked.Clear();
        var (_, client) = await _h.OwnerAsync(A);
        var account = await _h.AccountAsync(A, QueueHarness.Basic);
        QueueTokens.Blocked[account] = true;
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "item-1");
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "item-2");
        _h.Clock.Advance(TimeSpan.FromHours(3));

        var summary = await JsonAsync(client, "/api/v1/marketplaces/health");
        var row = Row(summary, account);
        (row.GetProperty("chip").GetString(), row.GetProperty("reason").GetString(), row.GetProperty("reasonCount").GetInt32()).Should().Be(("Stopped", "queue_stopped", 2));
        var queue = Row(await JsonAsync(client, "/api/v1/marketplaces/health/queue"), account);
        queue.GetProperty("pending").GetInt32().Should().Be(2);
        queue.GetProperty("delayMinutes").GetInt32().Should().BeGreaterThan(120);
        queue.GetProperty("oldestAt").ValueKind.Should().Be(JsonValueKind.String);
    }

    [Fact]
    public async Task Canal_que_pediu_para_ir_devagar_aparece_com_a_hora_de_volta()
    {
        var (_, client) = await _h.OwnerAsync(A);
        var account = await _h.AccountAsync(A, QueueHarness.Basic);
        var until = _h.Clock.GetUtcNow().AddMinutes(25);
        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<ChannelBudget>().PauseAsync(account, SyncPolicy.WindowOf(_h.Clock.GetUtcNow()), until, CancellationToken.None);
        }

        var queue = Row(await JsonAsync(client, "/api/v1/marketplaces/health/queue"), account);
        queue.GetProperty("throttledUntil").GetDateTimeOffset().Should().BeCloseTo(until, TimeSpan.FromSeconds(1));
        var summary = Row(await JsonAsync(client, "/api/v1/marketplaces/health"), account);
        (summary.GetProperty("chip").GetString(), summary.GetProperty("reason").GetString()).Should().Be(("Attention", "throttled"));
    }

    // ---- CA 3: falhas por causa, com a ação
    [Fact]
    public async Task Falhas_vem_por_causa_com_o_pedido_que_parou_para_reenviar()
    {
        var (_, client) = await _h.OwnerAsync(A);
        var account = await _h.AccountAsync(A, QueueHarness.Basic);
        Guid requestId;
        await using (var scope = await _h.ScopeAsync(A))
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            var request = SyncRequest.Create(account, QueueHarness.Stock, "item-9", "{}", SyncPriority.Stock, SyncRequestOrigin.System, _h.Clock.GetUtcNow(), _h.Clock.GetUtcNow()).Value;
            request.DeadLetter("transient: O canal não respondeu depois de várias tentativas.", _h.Clock.GetUtcNow());
            db.SyncRequests.Add(request);
            await db.SaveChangesAsync();
            requestId = request.Id;
            var health = scope.ServiceProvider.GetRequiredService<IChannelHealth>();
            await health.RecordAsync(account, HealthKinds.CallFailed, QueueHarness.Stock, HealthSeverity.Critical, "Uma chamada ao canal não foi concluída depois de várias tentativas.");
            await health.RecordAsync(account, HealthKinds.CallFailed, QueueHarness.Stock, HealthSeverity.Critical, "Uma chamada ao canal não foi concluída depois de várias tentativas.");
        }

        var failures = (await JsonAsync(client, "/api/v1/marketplaces/health/failures")).EnumerateArray().Where(e => e.GetProperty("accountId").GetGuid() == account).ToList();
        failures.Should().Contain(f => f.GetProperty("cause").GetString() == "channel_down" && f.GetProperty("count").GetInt32() == 2);
        var stopped = failures.Single(f => f.GetProperty("cause").GetString() == "request_stopped");
        stopped.GetProperty("requestId").GetGuid().Should().Be(requestId, "é o pedido que o botão Reenviar usa");

        // "Reenviar" (rota da MKT-00d1): a linha some da lista de paradas e a confirmação vem como pedido pendente.
        var resend = await client.PostAsync($"/api/v1/marketplaces/sync-requests/{requestId}/resend", null);
        resend.StatusCode.Should().Be(HttpStatusCode.OK, await resend.Content.ReadAsStringAsync());
        (await JsonAsync(client, "/api/v1/marketplaces/health/failures")).EnumerateArray()
            .Should().NotContain(f => f.GetProperty("accountId").GetGuid() == account && f.GetProperty("cause").GetString() == "request_stopped");
    }

    // ---- CA 4: nada sensível e isolamento entre empresas
    [Fact]
    public async Task A_resposta_so_traz_codigos_contagens_e_horarios_e_nunca_dado_de_outra_empresa()
    {
        var (_, clientA) = await _h.OwnerAsync(A);
        var (_, clientB) = await _h.OwnerAsync(B);
        var account = await _h.AccountAsync(A, QueueHarness.Basic);
        await using (var scope = await _h.ScopeAsync(A))
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            var request = SyncRequest.Create(account, QueueHarness.Stock, "item-7", "{\"ref\":\"SEGREDO-PAYLOAD\"}", SyncPriority.Stock, SyncRequestOrigin.System, _h.Clock.GetUtcNow(), _h.Clock.GetUtcNow()).Value;
            request.DeadLetter("transient: COMPRADOR-MARIA-DA-SILVA 123.456.789-09 token=abc", _h.Clock.GetUtcNow());
            db.SyncRequests.Add(request);
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IChannelHealth>().RecordAsync(account, HealthKinds.CallRejected, QueueHarness.Stock, HealthSeverity.Warning, "O canal recusou uma chamada; confira o pedido e reenvie.");
        }

        foreach (var url in new[] { "", "/queue", "/failures", "/access" })
        {
            var response = await clientA.GetAsync("/api/v1/marketplaces/health" + url);
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            body.Should().NotContainAny("SEGREDO-PAYLOAD", "COMPRADOR", "123.456.789-09", "token=", "payload", "lastError", "message");
            var other = await clientB.GetAsync("/api/v1/marketplaces/health" + url);
            (await other.Content.ReadAsStringAsync()).Should().NotContain(account.ToString(), "a conta de outra empresa não existe aqui");
        }

        var idor = await clientB.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/email-notices", new { soldWithoutStock = false, shippingDeadline = false, version = 1u });
        idor.StatusCode.Should().Be(HttpStatusCode.NotFound, "a rota por conta não acha a conta de outra empresa");
    }

    // ---- CA 8: falhas de rotina viram um aviso agrupado por conta, só para quem pode agir
    [Fact]
    public async Task Falhas_de_rotina_viram_um_aviso_agrupado_que_leva_a_saude_e_so_para_quem_edita()
    {
        Probe.Reset();
        QueueTokens.Blocked.Clear();
        var (owner, _) = await _h.OwnerAsync(A);
        var (viewer, _) = await tenancy.SeedUserAsync(A, "v" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        var account = await _h.AccountAsync(A, QueueHarness.Dead);
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "g1");
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "g2");
        Probe.Behavior = _ => BemAqui.Marketplaces.Application.Connectors.ConnectorError.Transient();
        await _h.RunAsync(A, account);
        _h.Clock.Advance(TimeSpan.FromMinutes(2));
        await _h.RunAsync(A, account);
        _h.Clock.Advance(TimeSpan.FromMinutes(5));
        await _h.RunAsync(A, account);
        Probe.Reset();

        (await _h.RequestsAsync(A, account)).Should().OnlyContain(r => r.Status == SyncRequestStatus.DeadLettered);
        var notices = await WithDbAsync(A, db => db.Notifications.AsNoTracking().Where(n => n.Type == SyncRunner.DeadLetterNotificationType && n.Title.Contains("chamada")).ToListAsync());
        var mine = notices.Where(n => n.UserId == owner).ToList();
        mine.Should().ContainSingle("um aviso por conta, nunca um por chamada");
        mine[0].Title.Should().StartWith("2 chamadas falharam na conta");
        mine[0].Link.Should().Be("/app/canais/saude");
        notices.Should().NotContain(n => n.UserId == viewer, "quem não tem marketplaces.edit não recebe o aviso");
    }

    // ---- CA 9: e-mail de evento urgente
    [Fact]
    public async Task Evento_urgente_gera_sino_e_um_email_agrupado_sem_dado_do_comprador_e_a_janela_segura_o_seguinte()
    {
        var (owner, _) = await _h.OwnerAsync(A);
        var account = await _h.AccountAsync(A, QueueHarness.Basic);
        await RecordAsync(A, account, HealthKinds.SoldWithoutStock, "2000012", "2000013", "2000014");
        await RunNotifierAsync(A);

        var mails = await MailsAsync(A, account);
        mails.Should().ContainSingle();
        var mail = mails.Single();
        mail.Template.Should().Be(UrgentEventNotifier.Template);
        mail.Model.Should().Contain("3 pedidos vendidos sem saldo").And.Contain("2000012").And.Contain("2000014").And.Contain("/app/canais/saude");
        mail.Model.Should().NotContainAny("cpf", "telefone", "endereço", "buyer", "comprador");
        (await WithDbAsync(A, db => db.Notifications.AsNoTracking().Where(n => n.UserId == owner && n.Type == UrgentEventNotifier.NotificationType).ToListAsync()))
            .Where(n => n.Title.Contains("2000012") || n.Title.Contains("2000013") || n.Title.Contains("2000014")).Should().HaveCount(3).And.OnlyContain(n => n.Link == "/app/canais/saude" && n.Title.Contains("sem saldo"));

        // Evento novo dentro da janela: o sino sai, o e-mail espera.
        await RecordAsync(A, account, HealthKinds.SoldWithoutStock, "2000015");
        await RunNotifierAsync(A);
        (await MailsAsync(A, account)).Should().HaveCount(1, "a janela segura o segundo e-mail da conta e do tipo");

        // Passada a janela, o pendente sai sozinho, sem repetir os já enviados.
        _h.Clock.Advance(TimeSpan.FromMinutes(16));
        await RunNotifierAsync(A);
        var second = (await MailsAsync(A, account)).Single(m => m.Id != mail.Id);
        second.Model.Should().Contain("1 pedido vendido sem saldo").And.Contain("2000015").And.NotContain("2000012");
        await RunNotifierAsync(A);
        (await MailsAsync(A, account)).Should().HaveCount(2, "nada pendente: nenhum e-mail repetido");
    }

    [Fact]
    public async Task Evento_resolvido_antes_do_envio_sai_da_lista_e_tipo_desligado_nao_envia()
    {
        await _h.OwnerAsync(A);
        var account = await _h.AccountAsync(A, QueueHarness.Basic);
        await RecordAsync(A, account, HealthKinds.ShippingDeadline, "3000001", "3000002");
        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<IChannelHealth>().ResolveAsync(account, HealthKinds.ShippingDeadline, "3000001");
        }

        await RunNotifierAsync(A);
        var mail = (await MailsAsync(A, account)).Single();
        mail.Model.Should().Contain("3000002").And.NotContain("3000001").And.Contain("1 pedido com o prazo de despacho vencendo");

        var off = await _h.AccountAsync(A, QueueHarness.Basic, a => a.SetEmailNotices(false, false));
        await RecordAsync(A, off, HealthKinds.SoldWithoutStock, "4000001");
        await RunNotifierAsync(A);
        (await MailsAsync(A, off)).Should().BeEmpty("os dois tipos estão desligados nos parâmetros");
        (await WithDbAsync(A, db => db.Notifications.AsNoTracking().AnyAsync(n => n.Type == UrgentEventNotifier.NotificationType && n.Title.Contains("4000001")))).Should().BeTrue("o sino não depende do e-mail");
    }

    // ---- CA 11: avisos por e-mail da conta
    [Fact]
    public async Task Avisos_por_email_nascem_ligados_podem_ser_desligados_e_a_mudanca_e_auditada()
    {
        var (_, client) = await _h.OwnerAsync(A);
        var account = await _h.AccountAsync(A, QueueHarness.Basic);
        var detail = await JsonAsync(client, $"/api/v1/marketplaces/accounts/{account}");
        (detail.GetProperty("emailSoldWithoutStock").GetBoolean(), detail.GetProperty("emailShippingDeadline").GetBoolean()).Should().Be((true, true));
        var version = detail.GetProperty("version").GetUInt32();

        var response = await client.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/email-notices", new { soldWithoutStock = false, shippingDeadline = true, version });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var saved = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        (saved.GetProperty("emailSoldWithoutStock").GetBoolean(), saved.GetProperty("emailShippingDeadline").GetBoolean()).Should().Be((false, true));

        var stale = await client.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/email-notices", new { soldWithoutStock = true, shippingDeadline = true, version });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict, "a versão lida ficou para trás");

        var audit = await WithDbAsync(A, db => db.AuditEntries.AsNoTracking().Where(l => l.Entity == "ChannelAccount" && l.EntityId == account.ToString()).ToListAsync());
        audit.Should().Contain(l => l.Changes.Contains("emailSoldWithoutStock"), "a mudança fica no histórico da conta");
    }

    private async Task<T> WithDbAsync<T>(Tenant tenant, Func<BemAqui.Host.Persistence.TenantDbContext, Task<T>> action) => await _h.WithDbAsync(tenant, action);

    private async Task RecordAsync(Tenant tenant, Guid account, string kind, params string[] references)
    {
        await using var scope = await _h.ScopeAsync(tenant);
        var health = scope.ServiceProvider.GetRequiredService<IChannelHealth>();
        foreach (var reference in references)
        {
            await health.RecordAsync(account, kind, reference, HealthSeverity.Warning, "Pedido precisa de atenção.");
        }
    }

    private async Task<int> RunNotifierAsync(Tenant tenant)
    {
        await using var scope = await _h.ScopeAsync(tenant);
        return await scope.ServiceProvider.GetRequiredService<UrgentEventNotifier>().RunAsync();
    }

    private sealed record Mail(Guid Id, string Template, string Model);

    /// <summary>E-mails de evento urgente da conta: o log guarda o modelo; o <c>RelatedId</c> é o primeiro evento do grupo.</summary>
    private async Task<List<Mail>> MailsAsync(Tenant tenant, Guid account) => await WithDbAsync(tenant, async db =>
    {
        var events = await db.HealthEvents.AsNoTracking().Where(h => h.AccountId == account).Select(h => h.Id).ToListAsync();
        var logs = await db.EmailLogs.AsNoTracking().Where(e => e.Template == UrgentEventNotifier.Template && e.RelatedId != null && events.Contains(e.RelatedId.Value)).ToListAsync();
        // Um e-mail por destinatário: agrupa pelo primeiro evento (o mesmo lote), para contar "um e-mail" por conta e tipo.
        return logs.GroupBy(l => l.RelatedId).Select(g => new Mail(g.Key!.Value, g.First().Template, g.First().Model)).ToList();
    });
}
