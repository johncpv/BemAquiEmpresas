using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Platform;

/// <summary>
/// INT-17: checklist de homologação. A evidência das empresas de teste é fixada por aplicativo pelo <see cref="PartnerEvidenceSwitch"/> (sem empresa de teste
/// provisionada); as fontes de evidência são provadas à parte, no banco real do tenant A. Marcar item manual, o bloqueio da promoção, o 2FA e a auditoria passam
/// pelas rotas da plataforma.
/// </summary>
public partial class PlatformAuthTests
{
    /// <summary>Evidência fixa por <c>client_id</c>; sem entrada, vale o coletor de verdade (que não acha empresa de teste liberada).</summary>
    public sealed class PartnerEvidenceSwitch
    {
        public ConcurrentDictionary<string, IReadOnlyList<PartnerEvidence>> Facts { get; } = new(StringComparer.Ordinal);
    }

    private sealed class FixedEvidenceCollector(IPartnerAppEvidenceCollector inner, PartnerEvidenceSwitch state) : IPartnerAppEvidenceCollector
    {
        public Task<PartnerEvidenceSet> CollectAsync(Guid partnerAppId, string clientId, DateTimeOffset since, CancellationToken cancellationToken = default) =>
            state.Facts.TryGetValue(clientId, out var facts)
                ? Task.FromResult(new PartnerEvidenceSet(facts, [new PartnerChecklistSandbox("sbx-exemplo", "Empresa de teste", true)]))
                : inner.CollectAsync(partnerAppId, clientId, since, cancellationToken);
    }

    private static readonly string[] Blockers =
    [
        PartnerEvidenceCodes.PersonalDataRefused, PartnerEvidenceCodes.RateLimitViolated, PartnerEvidenceCodes.RateLimitUnchecked, PartnerEvidenceCodes.RefusalsCapped,
    ];

    /// <summary>Todos os fatos que cumprem o checklist, de uma hora atrás (sem os que bloqueiam: recusa por dado pessoal, 429 antes da espera, leitura cortada e teto).</summary>
    private static List<PartnerEvidence> FullEvidence() =>
        typeof(PartnerEvidenceCodes).GetFields().Select(f => (string)f.GetValue(null)!).Where(c => !Blockers.Contains(c))
            .Select(c => new PartnerEvidence(c, DateTimeOffset.UtcNow.AddHours(-1), "Chamada de teste " + c)).ToList();

    /// <summary>Deixa o checklist cumprido: a evidência fixa e as marcas dos itens manuais (11 e 12) pela rota.</summary>
    private async Task ChecklistDoneAsync(HttpClient client, string clientId)
    {
        tenancy.State<PartnerEvidenceSwitch>().Facts[clientId] = FullEvidence();
        foreach (var item in new[] { "11", "12" })
        {
            await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{clientId}/checklist/{item}/mark", new { note = "Conferido com o parceiro." }));
        }
    }

    private static JsonElement Item(JsonElement checklist, string code) => checklist.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("code").GetString() == code);

    [Fact]
    public async Task Checklist_mostra_pendente_marca_manual_bloqueia_e_promove_com_2FA()
    {
        var admin = await AdminWithSessionAsync();
        var client = PartnerClient(admin);
        var id = NewClientId();
        await OkAsync(await client.PostAsJsonAsync(PartnerApps, Input(id, scopes: ["parties.view", "parties.create"])));
        await OkAsync(await MoveAsync(client, id, "Testing"));
        await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/test/generate", new { totpCode = await FreshCodeAsync(admin) }));
        await OkAsync(await MoveAsync(client, id, "Certifying"));

        // CA 1: sem evidência (nenhuma empresa de teste), automático é Pendente e manual é Manual; o 7 não se aplica (sem uso de assinatura).
        var empty = await OkAsync(await client.GetAsync($"{PartnerApps}/{id}/checklist"));
        empty.GetProperty("items").GetArrayLength().Should().Be(PartnerAppChecklist.Items.Count);
        Item(empty, "2").GetProperty("state").GetString().Should().Be("Pending");
        Item(empty, "4").GetProperty("missing").EnumerateArray().Select(m => m.GetString()).Should().ContainSingle("só o passo do escopo que o aplicativo tem");
        Item(empty, "11").GetProperty("state").GetString().Should().Be("Manual");
        Item(empty, "7").GetProperty("state").GetString().Should().Be("NotApplicable");
        empty.GetProperty("canPromote").GetBoolean().Should().BeFalse();
        empty.GetProperty("promoteBlockedReason").GetString().Should().StartWith("Falta cumprir");

        // CA 4: com pendente, a promoção é recusada (a evidência só é lida depois do 2FA válido) e nada muda.
        (await ProblemCodeAsync(await MoveAsync(client, id, "Homologated", "Conferido.", await FreshCodeAsync(admin)))).Should().Be("partner_app_checklist_pending");
        (await DetailAsync(client, id)).GetProperty("status").GetString().Should().Be("Certifying");

        // CA 3: item manual com observação grava quem marcou; sem observação, 422; automático não se marca; marcar de novo, 409.
        (await client.PostAsJsonAsync($"{PartnerApps}/{id}/checklist/11/mark", new { note = " " })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ProblemCodeAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/checklist/2/mark", new { note = "Tentativa." })))
            .Should().Be("partner_app_checklist_automatic");
        var marked = await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/checklist/11/mark", new { note = "Fila de envio vista na demonstração." }));
        Item(marked, "11").GetProperty("state").GetString().Should().Be("Fulfilled");
        Item(marked, "11").GetProperty("mark").GetProperty("by").GetString().Should().Be(admin.Email);
        Item(marked, "11").GetProperty("mark").GetProperty("note").GetString().Should().Be("Fila de envio vista na demonstração.");
        (await ProblemCodeAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/checklist/11/mark", new { note = "De novo." })))
            .Should().Be("partner_app_checklist_marked");
        (await client.PostAsJsonAsync($"{PartnerApps}/{id}/checklist/99/mark", new { note = "x" })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Desmarcar e marcar de novo: os dois ficam na auditoria do catálogo, com o super admin.
        await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/checklist/11/unmark", new { }));
        await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/checklist/11/mark", new { note = "Fila de envio vista na demonstração." }));
        var appId = (await DetailAsync(client, id)).GetProperty("id").GetString();
        var adminId = await CatalogQueryAsync(db => db.PlatformAdmins.Where(a => a.NormalizedEmail == admin.Email).Select(a => a.Id).SingleAsync());
        var audit = await CatalogQueryAsync(db => db.AuditEntries.Where(a => a.Entity == "PartnerApp" && a.EntityId == appId).Select(a => new { a.Action, a.UserId, a.Changes })
            .ToListAsync());
        audit.Where(a => a.Action == "PartnerAppChecklistItemMarked").Should().HaveCount(2).And.OnlyContain(a => a.UserId == adminId && (a.Changes ?? string.Empty).Contains("Fila de envio"));
        audit.Should().ContainSingle(a => a.Action == "PartnerAppChecklistItemUnmarked");

        // Voltar para teste é auditado com o motivo; a marca continua.
        await OkAsync(await MoveAsync(client, id, "Testing", "Faltou o lote corrigido."));
        (await CatalogQueryAsync(db => db.AuditEntries.CountAsync(a => a.EntityId == appId && a.Action == "PartnerAppBackToTesting"))).Should().Be(1);
        await OkAsync(await MoveAsync(client, id, "Certifying"));

        // CA 2: a evidência das empresas de teste cumpre os automáticos sem ação humana; com o 12 marcado, a promoção libera.
        tenancy.State<PartnerEvidenceSwitch>().Facts[id] = FullEvidence();
        await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/checklist/12/mark", new { note = "Termo assinado e contato de segurança cadastrado." }));
        var ready = await OkAsync(await client.GetAsync($"{PartnerApps}/{id}/checklist"));
        Item(ready, "2").GetProperty("state").GetString().Should().Be("Fulfilled");
        Item(ready, "2").GetProperty("evidence").GetArrayLength().Should().Be(1);
        ready.GetProperty("canPromote").GetBoolean().Should().BeTrue(ready.GetRawText());
        ready.GetProperty("pending").GetInt32().Should().Be(0);

        // CA 5: a promoção pede o 2FA; com ele, a situação muda, a auditoria guarda o checklist e a credencial de produção libera.
        (await ProblemCodeAsync(await MoveAsync(client, id, "Homologated", "Checklist cumprido.", "000000"))).Should().Be("auth.2fa_invalid_code");
        await ResetStepUpFailuresAsync(admin.Email);
        await OkAsync(await MoveAsync(client, id, "Homologated", "Checklist cumprido.", await FreshCodeAsync(admin)));
        (await DetailAsync(client, id)).GetProperty("status").GetString().Should().Be("Homologated");
        (await CatalogQueryAsync(db => db.AuditEntries.Where(a => a.EntityId == appId && a.Action == "PartnerAppHomologated").Select(a => a.Changes).SingleAsync()))
            .Should().Contain("\"item\": \"8b\"").And.Contain("sbx-exemplo");
        (await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/production/generate", new { totpCode = await FreshCodeAsync(admin) })))
            .GetProperty("secret").GetString().Should().StartWith("bqa_live_");

        // Homologado: o checklist fica só para leitura.
        (await ProblemCodeAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/checklist/11/unmark", new { }))).Should().Be("partner_app_checklist_closed");
    }

    [Fact]
    public async Task Fontes_de_evidencia_leem_o_banco_da_empresa_pelo_client_id()
    {
        var clientId = NewClientId();
        var other = NewClientId();
        var now = DateTimeOffset.UtcNow;
        await using (var scope = await TenantScopeAsync(tenancy.TenantA.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAquiDbContext>();
            var party = "PUT /api/v1/integration/parties/{externalId} app:" + clientId;
            var replayedAt = now.AddMinutes(-5);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO shared.idempotency_records (key, scope, body_hash, status_code, created_at, replayed_at) VALUES ({Guid.NewGuid()}, {party}, 'h', 200, {now.AddMinutes(-10)}, {replayedAt})");
            const string route = "/api/v1/integration/receivables/{externalId}";
            var foreign = "PUT /api/v1/integration/contracts/{externalId} app:" + other;
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO shared.idempotency_records (key, scope, body_hash, status_code, created_at) VALUES ({Guid.NewGuid()}, {foreign}, 'h', 200, {now.AddMinutes(-10)})");
            // B2: o cancelamento conta pela rota do aplicativo (registro de idempotência dele).
            var cancel = SharedPartnerEvidenceSource.CancelReceivableCall + " app:" + clientId;
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO shared.idempotency_records (key, scope, body_hash, status_code, created_at) VALUES ({Guid.NewGuid()}, {cancel}, 'h', 200, {now.AddMinutes(-8)})");
            foreach (var (at, status, code, message) in new[]
                     {
                         (now.AddMinutes(-30), 429, "rate_limited", SharedPartnerEvidenceSource.RateLimitMessage(30)),
                         (now.AddDays(-2), 422, PartnerFreeText.PersonalDataCode, "Texto com dado pessoal."),
                     })
            {
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                     INSERT INTO shared.partner_api_refusals (id, client_id, app_id, occurred_at, method, route, status, code, message)
                     VALUES ({Guid.NewGuid()}, {clientId}, {Guid.NewGuid()}, {at}, 'POST', {route}, {status}, {code}, {message})
                     """);
            }

            var facts = new List<PartnerEvidence>();
            foreach (var source in scope.ServiceProvider.GetServices<IPartnerEvidenceSource>())
            {
                facts.AddRange(await source.CollectAsync(clientId, now.AddDays(-PartnerAppChecklist.WindowDays)));
            }

            facts.Select(f => f.Code).Should().BeEquivalentTo(
                [PartnerEvidenceCodes.WriteAccepted, PartnerEvidenceCodes.PartySent, PartnerEvidenceCodes.IdempotencyReplayed, PartnerEvidenceCodes.RateLimited,
                    PartnerEvidenceCodes.RateLimitRespected, PartnerEvidenceCodes.PersonalDataRefused, PartnerEvidenceCodes.ReceivableCancelled],
                "o contrato do outro aplicativo não aparece");
            facts.Single(f => f.Code == PartnerEvidenceCodes.PartySent).Detail.Should().Be("PUT /api/v1/integration/parties/{externalId}");
            facts.Single(f => f.Code == PartnerEvidenceCodes.IdempotencyReplayed).At.Should().BeCloseTo(replayedAt, TimeSpan.FromSeconds(1));

            // Item 10: a recusa por dado pessoal de 2 dias atrás deixa o item pendente.
            var items = PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, ["parties.create"], hasWebhook: false, facts,
                new Dictionary<string, PartnerChecklistMarkView>(), now);
            items.Single(i => i.Code == "10").State.Should().Be("Pending");
            items.Single(i => i.Code == "9").State.Should().Be("Fulfilled");
            items.Single(i => i.Code == "3").State.Should().Be("Fulfilled");

            // M1: 429 seguido de outro antes do Retry-After vira violação (e não respeito), mesmo com a espera do último já passada.
            var hasty = NewClientId();
            foreach (var at in new[] { now.AddMinutes(-20), now.AddMinutes(-20).AddSeconds(2) })
            {
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                     INSERT INTO shared.partner_api_refusals (id, client_id, app_id, occurred_at, method, route, status, code, message)
                     VALUES ({Guid.NewGuid()}, {hasty}, {Guid.NewGuid()}, {at}, 'POST', {route}, 429, 'rate_limited', {SharedPartnerEvidenceSource.RateLimitMessage(30)})
                     """);
            }

            var hastyFacts = await new SharedPartnerEvidenceSource(db, TimeProvider.System).CollectAsync(hasty, now.AddDays(-PartnerAppChecklist.WindowDays));
            hastyFacts.Select(f => f.Code).Should().Contain(PartnerEvidenceCodes.RateLimitViolated).And.NotContain(PartnerEvidenceCodes.RateLimitRespected);

            // M2: 1000 recusas gerais em 24 h marcam o teto; os 429 não contam no teto geral.
            var noisy = NewClientId();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                 INSERT INTO shared.partner_api_refusals (id, client_id, app_id, occurred_at, method, route, status, code, message)
                 SELECT gen_random_uuid(), {noisy}, {Guid.NewGuid()}, {now.AddHours(-3)} + make_interval(secs => g), 'POST', {route}, 422, 'validation', 'x'
                 FROM generate_series(1, {PartnerApiRefusalStore.DailyCapPerApp}) g
                 """);
            (await PartnerApiRefusalStore.CappedAtAsync(db, noisy, now.AddDays(-7))).Should().NotBeNull();
            (await PartnerApiRefusalStore.CappedAtAsync(db, hasty, now.AddDays(-7))).Should().BeNull();
        }
    }
}
