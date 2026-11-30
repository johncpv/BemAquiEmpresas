using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using BemAqui.Integration.Tests.Finance;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// REC-01f, integração (Testcontainers, dois tenants): regressão do tenant sem assinatura (Konebras: estado vazio, nada gravado), fotografia diária idempotente
/// (repetida e em paralelo, dois tenants), números que fecham com a tabela, exportação sem dado pessoal e auditada, acesso sem permissão, atraso só com
/// <c>finance.view</c>, IDOR por tenant e a carga de 10 mil assinaturas.
/// </summary>
public sealed partial class RecurringRevenuePanelTests(SubscriptionAdjustmentFixture fixture) : IClassFixture<SubscriptionAdjustmentFixture>
{
    private const string Url = "/api/v1/subscriptions/revenue";

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement;
    }

    /// <summary>Contrato do cliente com uma assinatura por linha: ativa desde <c>Started</c> (nula = agendada), suspensa em <c>SuspendedOn</c>.</summary>
    private Task<Guid> SeedAsync(Tenant tenant, Guid party, params (decimal Amount, DateOnly? Started, string Plan, DateOnly? SuspendedOn)[] subscriptions) =>
        fixture.QueryAsync(tenant, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var quote = new Quote { Number = "ORC-R-" + Guid.NewGuid().ToString("N")[..8], PartyId = party, Status = QuoteStatus.Approved, TotalPrice = 1_000m, CreatedAt = now };
            var contract = new Contract
            {
                Number = "CTR-R-" + Guid.NewGuid().ToString("N")[..8], QuoteId = quote.Id, PartyId = party, SignedAt = Today.AddMonths(-6), TotalValue = 1_000m,
                RevenueAccountId = Guid.CreateVersion7(), CreatedAt = now,
            };
            db.AddRange(quote, contract);
            foreach (var (amount, started, plan, suspendedOn) in subscriptions)
            {
                var terms = SubscriptionTerms.Defaults(amount, 10);
                if (started is null)
                {
                    terms = terms with { StartMode = SubscriptionStartMode.Date, StartDate = Today.AddMonths(1) };
                }

                var sub = ContractSubscription.From(contract.Id, party, null, null, plan, terms, now);
                if (started is { } s)
                {
                    sub.Activate(s);
                }

                db.Add(sub);
                if (suspendedOn is { } on)
                {
                    db.Add(SubscriptionChange.Applied(sub, SubscriptionChangeKind.Suspend, on, "Teste", null, now));
                    sub.Suspend("Teste", now);
                }
            }

            await db.SaveChangesAsync();
            return contract.Id;
        });

    [Fact]
    public async Task Regressao_sem_assinatura_estado_vazio_e_fotografia_idempotente_em_dois_tenants()
    {
        // Konebras (tenant B, sem assinatura): o painel responde vazio, sem número, e a fotografia não grava nada.
        var (_, ownerB) = await fixture.ActorAsync(fixture.TenantB, owner: true, recentTwoFactor: false);
        var empty = await GetJsonAsync(ownerB, Url);
        empty.GetProperty("hasSubscriptions").GetBoolean().Should().BeFalse();
        empty.GetProperty("cards").GetProperty("mrr").GetDecimal().Should().Be(0m);
        empty.GetProperty("rows").GetArrayLength().Should().Be(0);
        empty.GetProperty("series").GetArrayLength().Should().Be(0);
        empty.GetProperty("upcoming").GetArrayLength().Should().Be(0);
        (await fixture.RunAsync<MrrSnapshotService, bool>(fixture.TenantB, s => s.TakeAsync())).Should().BeFalse();

        // Tenant A com assinatura: repetida e em paralelo, uma linha só no dia; B continua sem nenhuma.
        var (_, ownerA) = await fixture.ActorAsync(fixture.TenantA, owner: true, recentTwoFactor: false);
        var party = await BillingSlipFixture.CustomerAsync(ownerA);
        await SeedAsync(fixture.TenantA, party, (700m, Today.AddMonths(-2), "Snapshot", null));
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => fixture.RunAsync<MrrSnapshotService, bool>(fixture.TenantA, s => s.TakeAsync())));
        (await fixture.RunAsync<MrrSnapshotService, bool>(fixture.TenantA, s => s.TakeAsync())).Should().BeTrue();
        var rows = await fixture.QueryAsync(fixture.TenantA, db => db.MrrSnapshots.AsNoTracking().Where(s => s.SnapshotDate == Today).ToListAsync());
        rows.Should().ContainSingle().Which.Mrr.Should().BeGreaterThanOrEqualTo(700m);
        (await fixture.QueryAsync(fixture.TenantB, db => db.MrrSnapshots.CountAsync())).Should().Be(0);
        var latest = await fixture.RunAsync<MrrSnapshotService, BemAqui.Commercial.Contracts.RecurringRevenueSnapshot?>(fixture.TenantA, s => s.LatestAsync());
        latest!.SnapshotDate.Should().Be(Today);
        (await fixture.RunAsync<MrrSnapshotService, BemAqui.Commercial.Contracts.RecurringRevenueSnapshot?>(fixture.TenantB, s => s.LatestAsync())).Should().BeNull();

        // IDOR: o cliente do tenant A filtrado no tenant B não traz nada.
        var cross = await GetJsonAsync(ownerB, $"{Url}?partyId={party}");
        cross.GetProperty("hasSubscriptions").GetBoolean().Should().BeFalse();
        cross.GetProperty("rows").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Numeros_fecham_com_a_tabela_e_a_exportacao_e_sem_dado_pessoal_e_auditada()
    {
        var (ownerId, owner) = await fixture.ActorAsync(fixture.TenantA, owner: true, recentTwoFactor: false);
        var party = await BillingSlipFixture.CustomerAsync(owner);
        var contract = await SeedAsync(fixture.TenantA, party,
            (500m, Today.AddMonths(-3), "Plano A", null),
            (300m, Today.AddMonths(-2), "Plano B", null),
            (200m, Today.AddMonths(-5), "Plano A", Today.AddMonths(-2)),
            (800m, null, "Plano C", null));

        var view = await GetJsonAsync(owner, $"{Url}?partyId={party}&pageSize=100");
        view.GetProperty("hasSubscriptions").GetBoolean().Should().BeTrue();
        var cards = view.GetProperty("cards");
        var rows = view.GetProperty("rows").EnumerateArray().ToList();
        rows.Should().HaveCount(4);
        rows.All(r => r.GetProperty("contractId").GetGuid() == contract).Should().BeTrue();
        var sum = rows.Sum(r => r.GetProperty("mrr").GetDecimal());
        cards.GetProperty("mrr").GetDecimal().Should().Be(800m);
        view.GetProperty("totalMrr").GetDecimal().Should().Be(800m);
        sum.Should().Be(800m, "os cartões fecham com a soma das linhas");
        cards.GetProperty("arr").GetDecimal().Should().Be(9_600m);
        cards.GetProperty("activeCount").GetInt32().Should().Be(2);
        cards.GetProperty("averageTicket").GetDecimal().Should().Be(400m);
        cards.GetProperty("suspendedCount").GetInt32().Should().Be(1);
        cards.GetProperty("startingCount").GetInt32().Should().Be(1);
        cards.GetProperty("startingMrr").GetDecimal().Should().Be(800m);
        cards.GetProperty("overdueCount").GetInt32().Should().Be(0, "o proprietário vê o atraso (finance.view)");
        view.GetProperty("canSeeOverdue").GetBoolean().Should().BeTrue();
        view.GetProperty("series").GetArrayLength().Should().Be(12);
        var series = view.GetProperty("series").EnumerateArray().ToList();
        series[^1].GetProperty("mrr").GetDecimal().Should().Be(800m);
        series[^4].GetProperty("mrr").GetDecimal().Should().Be(700m, "há 3 meses: o Plano A e a suspensa (antes da suspensão)");
        rows.Select(r => r.GetProperty("situation").GetString()).Should().BeEquivalentTo(["Active", "Active", "Suspended", "Scheduled"]);

        // Filtro por plano: as linhas e os cartões mudam juntos.
        var planA = await GetJsonAsync(owner, $"{Url}?partyId={party}&plan={Uri.EscapeDataString("Plano A")}");
        planA.GetProperty("cards").GetProperty("mrr").GetDecimal().Should().Be(500m);
        planA.GetProperty("rows").GetArrayLength().Should().Be(2);

        // Exportação: as mesmas linhas, só nome e valores, e a auditoria com os filtros.
        var export = await owner.GetAsync($"{Url}/export?partyId={party}");
        export.StatusCode.Should().Be(HttpStatusCode.OK);
        export.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        var csv = Encoding.UTF8.GetString(await export.Content.ReadAsByteArrayAsync());
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        lines.Should().HaveCount(5);
        lines[0].Should().Contain("Cliente;Plano;Mensalidade;MRR da competência");
        lines.Skip(1).Should().OnlyContain(l => l.Contains("Cliente Boleto", StringComparison.Ordinal));
        csv.Should().NotContain("@");
        DocumentPattern().IsMatch(csv).Should().BeFalse("sem CPF/CNPJ");
        (await fixture.QueryAsync(fixture.TenantA, db => db.AuditEntries.CountAsync(a => a.Entity == RecurringRevenueService.ExportEntity && a.Action == AuditActions.Exported
            && a.UserId == ownerId))).Should().Be(1);

        // Mês inválido ou no futuro: 422 com o campo.
        (await owner.GetAsync($"{Url}?month=2099-01")).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // Plano acima de 120 caracteres (vai para a auditoria da exportação): 422.
        (await owner.GetAsync($"{Url}/export?plan={new string('x', RecurringRevenueService.PlanMaxLength + 1)}")).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Sem_subscriptions_view_e_403_e_sem_finance_view_o_atraso_some()
    {
        var (_, quotesOnly) = await fixture.ActorAsync(fixture.TenantA, owner: false, recentTwoFactor: false, "quotes.view");
        var denied = await quotesOnly.GetAsync(Url);
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await denied.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("forbidden");
        (await quotesOnly.GetAsync(Url + "/export")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (_, viewer) = await fixture.ActorAsync(fixture.TenantA, owner: false, recentTwoFactor: false, "subscriptions.view");
        var party = await BillingSlipFixture.CustomerAsync((await fixture.ActorAsync(fixture.TenantA, owner: true, recentTwoFactor: false)).Client);
        await SeedAsync(fixture.TenantA, party, (450m, Today.AddMonths(-1), "Plano V", null));
        var view = await GetJsonAsync(viewer, $"{Url}?partyId={party}");
        view.GetProperty("canSeeOverdue").GetBoolean().Should().BeFalse();
        view.GetProperty("cards").GetProperty("overdueCount").ValueKind.Should().Be(JsonValueKind.Null);
        view.GetProperty("cards").GetProperty("overdueBalance").ValueKind.Should().Be(JsonValueKind.Null);
        view.GetProperty("rows")[0].GetProperty("overdueBalance").ValueKind.Should().Be(JsonValueKind.Null);
        view.GetProperty("cards").GetProperty("mrr").GetDecimal().Should().Be(450m);
    }

    [Fact]
    [Trait(LoadTest.Trait, LoadTest.Value)]
    public async Task Carga_10_mil_assinaturas_responde_em_menos_de_1_segundo()
    {
        var (_, owner) = await fixture.ActorAsync(fixture.TenantA, owner: true, recentTwoFactor: false);
        var party = await BillingSlipFixture.CustomerAsync(owner);
        var contract = await SeedAsync(fixture.TenantA, party, (99m, Today.AddMonths(-8), "Carga", null));
        try
        {
            // 9.999 cópias da assinatura semeada, direto no banco (sem 10 mil linhas de auditoria).
            await fixture.QueryAsync(fixture.TenantA, async db =>
            {
                var columns = await db.Database.SqlQueryRaw<string>(
                        "SELECT column_name AS \"Value\" FROM information_schema.columns WHERE table_schema = 'commercial' AND table_name = 'contract_subscriptions' AND column_name <> 'id'")
                    .ToListAsync();
                var list = string.Join(", ", columns.Select(c => "\"" + c + "\""));
#pragma warning disable EF1002 // colunas lidas do information_schema, sem entrada do usuário
                return await db.Database.ExecuteSqlRawAsync(
                    $"INSERT INTO commercial.contract_subscriptions (id, {list}) SELECT gen_random_uuid(), {list} FROM commercial.contract_subscriptions t, generate_series(1, 9999) WHERE t.contract_id = {{0}}",
                    contract);
#pragma warning restore EF1002
            });

            (await GetJsonAsync(owner, Url)).GetProperty("total").GetInt32().Should().BeGreaterThanOrEqualTo(10_000);
            var watch = Stopwatch.StartNew();
            var view = await GetJsonAsync(owner, $"{Url}?partyId={party}");
            watch.Stop();
            view.GetProperty("cards").GetProperty("mrr").GetDecimal().Should().Be(990_000m);
            watch.ElapsedMilliseconds.Should().BeLessThan(1_000);
        }
        finally
        {
            await fixture.QueryAsync(fixture.TenantA, db => db.Database.ExecuteSqlAsync($"DELETE FROM commercial.contract_subscriptions WHERE contract_id = {contract}"));
        }
    }

    [GeneratedRegex(@"\d{14}|\d{11}|\d{2}\.\d{3}\.\d{3}/\d{4}-\d{2}")]
    private static partial Regex DocumentPattern();
}
