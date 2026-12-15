using System.Data.Common;
using System.Net;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using BemAqui.Host.Persistence.Migrations;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// Revisão de segurança da REC-01g: cobrança pelo ERP só com opt-in (A1), reenvio igual idempotente (M1), quantidade de pessoa travada para o aplicativo (M2),
/// junção da migration pela situação (M3), 422 do código ambíguo no GET (B1) e a variação contra o último mês cobrado ou confirmado, com a janela até o mês
/// seguinte (B2).
/// </summary>
public partial class SubscriptionUsageTests
{
    private static string Month(int ahead) => SubscriptionUsageRules.FormatCompetence(SubscriptionUsageRules.MonthOf(Today).AddMonths(ahead));

    private Task<Result<UsageActionResult>> ConfirmAsync(Guid contractId, Guid subscriptionId, string competence, uint version) =>
        RunAsync<SubscriptionUsageService, Result<UsageActionResult>>(x => x.ConfirmAsync(contractId, subscriptionId, competence, new ConfirmUsageInput(version)));

    [Fact]
    public async Task A1_assinatura_do_aplicativo_so_gera_titulo_com_opt_in_da_cobranca_pelo_erp()
    {
        var s = await SetupAsync("semoptin", billingByErp: false);
        (await QueryAsync(db => db.ContractSubscriptions.Where(x => x.Id == s.SubscriptionId).Select(x => x.BillingByErp).SingleAsync()))
            .Should().BeFalse("quem não informa billingByErp nasce fora da cobrança automática");
        // Sem piso nenhum, para só o opt-in decidir.
        await ClearFloorAsync(s.SubscriptionId);
        await BillAsync();
        (await TitlesAsync(s.SubscriptionId)).Should().BeEmpty("sem opt-in o ERP não cobra: o aplicativo pode já emitir o mesmo título");
        (await BodyAsync(await s.App.GetAsync(Subscriptions + s.Subscription), HttpStatusCode.OK)).GetProperty("billingByErp").GetBoolean().Should().BeFalse();

        // O financeiro liga na aba (subscriptions.edit): versão errada é 409; ligada, o piso vai para a primeira competência com vencimento a 3 dias.
        var (contractId, version) = await QueryAsync(async db =>
        {
            var x = await db.ContractSubscriptions.AsNoTracking().SingleAsync(y => y.Id == s.SubscriptionId);
            return (x.ContractId, x.Version);
        });
        var stale = await RunAsync<SubscriptionUsageService, Result<BillingByErpResult>>(x =>
            x.SetBillingByErpAsync(contractId, s.SubscriptionId, new BillingByErpInput(true, version + 1)));
        stale.Error!.Code.Should().Be("concurrency_conflict");
        var on = await RunAsync<SubscriptionUsageService, Result<BillingByErpResult>>(x =>
            x.SetBillingByErpAsync(contractId, s.SubscriptionId, new BillingByErpInput(true, version)));
        on.IsSuccess.Should().BeTrue(on.Error?.Message);
        on.Value!.BillingByErp.Should().BeTrue();
        on.Value.BillingFrom.Should().Be(SubscriptionUsageRules.FirstBillableCompetence(Today, 10, SubscriptionUsageService.BillingNoticeDays), "nada retroativo ao ligar");

        await ClearFloorAsync(s.SubscriptionId);
        await BillAsync();
        (await TitlesAsync(s.SubscriptionId)).Should().ContainSingle("com opt-in, o título do mês sai").Which.Amount.Should().Be(199.30m);

        // Pelo PUT do contrato: billingByErp true liga na criação; a leitura mostra o campo.
        var viaPut = await SetupAsync("optinput");
        (await BodyAsync(await viaPut.App.GetAsync(Subscriptions + viaPut.Subscription), HttpStatusCode.OK)).GetProperty("billingByErp").GetBoolean().Should().BeTrue();
        var contract = await BodyAsync(await viaPut.App.GetAsync(Contracts + viaPut.Contract), HttpStatusCode.OK);
        contract.GetProperty("subscriptions")[0].GetProperty("billingByErp").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task M1_M2_reenvio_igual_nao_muda_nada_e_o_aplicativo_nao_troca_a_quantidade_de_uma_pessoa()
    {
        // 10 × R$ 10,00 + 1 × R$ 1,00 = R$ 101,00 → 20 administrativos = R$ 201,00 (99%): aguardando confirmação; uma pessoa confirma.
        var s = await SetupAsync("trava", adminPrice: 10m, adminQuantity: 10, operatorPrice: 1m, operatorQuantity: 1);
        var current = SubscriptionUsageRules.MonthOf(Today);
        (await BodyAsync(await PostUsageAsync(s, Usage(Month(0), (s.Admin, 20))), HttpStatusCode.OK)).GetProperty("status").GetString().Should().Be("pending_confirmation");
        var (contractId, version) = await UsageVersionAsync(s.SubscriptionId, current);
        (await ConfirmAsync(contractId, s.SubscriptionId, Month(0), version)).IsSuccess.Should().BeTrue();
        var before = await QueryAsync(db => db.SubscriptionUsages.AsNoTracking().SingleAsync(u => u.SubscriptionId == s.SubscriptionId && u.Competence == current));

        // M1: as mesmas quantidades não mudam nada e a resposta é a mesma.
        var same = await BodyAsync(await PostUsageAsync(s, Usage(Month(0), (s.Admin, 20))), HttpStatusCode.OK);
        same.GetProperty("status").GetString().Should().Be("confirmed");
        same.GetProperty("amount").GetDecimal().Should().Be(201m);
        var after = await QueryAsync(db => db.SubscriptionUsages.AsNoTracking().SingleAsync(u => u.SubscriptionId == s.SubscriptionId && u.Competence == current));
        after.Status.Should().Be(UsageStatus.Confirmed);
        after.ConfirmedAt.Should().Be(before.ConfirmedAt);
        after.ConfirmedBy.Should().Be(before.ConfirmedBy);
        after.ReportedAt.Should().Be(before.ReportedAt);
        after.Version.Should().Be(before.Version, "nada foi gravado");

        // M2: quantidade diferente sobre a confirmada é 409 usage_period_locked, sem mudar nada.
        (await BodyAsync(await PostUsageAsync(s, Usage(Month(0), (s.Admin, 21))), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be(SubscriptionUsageService.LockedCode);
        (await QueryAsync(db => db.SubscriptionUsages.AsNoTracking().SingleAsync(u => u.SubscriptionId == s.SubscriptionId && u.Competence == current))).Version
            .Should().Be(before.Version);

        // M2: a informada à mão também trava para o aplicativo; o mesmo valor continua idempotente.
        var adminItem = await QueryAsync(db => db.SubscriptionItems.Where(i => i.SubscriptionId == s.SubscriptionId && i.Position == 1).Select(i => i.Id).SingleAsync());
        var manual = await RunAsync<SubscriptionUsageService, Result<UsageActionResult>>(x =>
            x.ReportManuallyAsync(contractId, s.SubscriptionId, Month(1), new ManualUsageInput([new ManualUsageItemInput(adminItem, 20m)])));
        manual.IsSuccess.Should().BeTrue(manual.Error?.Message);
        manual.Value!.Usage.Source.Should().Be(UsageSource.Manual);
        (await BodyAsync(await PostUsageAsync(s, Usage(Month(1), (s.Admin, 25))), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be(SubscriptionUsageService.LockedCode);
        (await BodyAsync(await PostUsageAsync(s, Usage(Month(1), (s.Admin, 20))), HttpStatusCode.OK)).GetProperty("amount").GetDecimal().Should().Be(201m);
    }

    [Fact]
    public async Task B2_variacao_compara_com_o_ultimo_mes_cobrado_ou_confirmado_e_a_janela_vai_ate_o_mes_seguinte()
    {
        var s = await SetupAsync("base");
        // R$ 199,30 contratados → 3 administrativos no mês: R$ 249,20 (+25%), informado.
        (await BodyAsync(await PostUsageAsync(s, Usage(Month(0), (s.Admin, 3))), HttpStatusCode.OK)).GetProperty("status").GetString().Should().Be("reported");
        // 4 no mês seguinte: R$ 299,10. Contra o envio anterior seria +20%; contra o contratado (nada cobrado nem confirmado), +50%: espera confirmação.
        (await BodyAsync(await PostUsageAsync(s, Usage(Month(1), (s.Admin, 4))), HttpStatusCode.OK)).GetProperty("status").GetString()
            .Should().Be("pending_confirmation", "envios seguidos abaixo do limite não sobem o valor sem confirmação");

        // Uma pessoa confirma 5 administrativos no mês (R$ 349,00); 6 no seguinte (R$ 398,90) fica +14% sobre o confirmado: informado.
        (await BodyAsync(await PostUsageAsync(s, Usage(Month(0), (s.Admin, 5))), HttpStatusCode.OK)).GetProperty("status").GetString().Should().Be("pending_confirmation");
        var (contractId, version) = await UsageVersionAsync(s.SubscriptionId, SubscriptionUsageRules.MonthOf(Today));
        (await ConfirmAsync(contractId, s.SubscriptionId, Month(0), version)).IsSuccess.Should().BeTrue();
        var next = await BodyAsync(await PostUsageAsync(s, Usage(Month(1), (s.Admin, 6))), HttpStatusCode.OK);
        next.GetProperty("status").GetString().Should().Be("reported", "a base é o mês confirmado");
        next.GetProperty("amount").GetDecimal().Should().Be(398.90m);

        (await BodyAsync(await PostUsageAsync(s, Usage(Month(2), (s.Admin, 6))), HttpStatusCode.UnprocessableEntity))
            .GetProperty("errors").TryGetProperty("competence", out _).Should().BeTrue("a janela vai até o mês seguinte ao atual");
    }

    [Fact]
    public async Task B1_codigo_repetido_em_dois_contratos_responde_422_no_get_e_com_o_contrato_200()
    {
        var s = await SetupAsync("dup");
        var party = NewId("cli");
        (await SendAsync(s.App, HttpMethod.Put, Parties + party, new { document = NewCnpj(), legalName = "Pagadora " + party + " Ltda" })).StatusCode.Should().Be(HttpStatusCode.Created);
        var other = NewId("ctr");
        var body = new
        {
            partyExternalId = party, title = "Outro plano", startsOn = Iso(Today),
            subscriptions = new[] { new { externalId = s.Subscription, billingDay = 10, startsOn = Iso(Today), items = new[] { new { itemCode = s.Admin, unitPrice = 49.90m, quantity = 1 } } } },
        };
        await BodyAsync(await SendAsync(s.App, HttpMethod.Put, Contracts + other, body), HttpStatusCode.Created);

        var ambiguous = await BodyAsync(await s.App.GetAsync(Subscriptions + s.Subscription), HttpStatusCode.UnprocessableEntity);
        ambiguous.GetProperty("errors").TryGetProperty("contractExternalId", out _).Should().BeTrue("o mesmo 422 do envio do uso, não 404");
        var chosen = await BodyAsync(await s.App.GetAsync(Subscriptions + s.Subscription + "?contractExternalId=" + other), HttpStatusCode.OK);
        chosen.GetProperty("contractExternalId").GetString().Should().Be(other);
    }

    [Fact]
    public async Task M3_migration_junta_na_ativa_mais_antiga_e_soma_so_as_linhas_da_mesma_situacao()
    {
        var schema = "rec01g_m3_" + Guid.NewGuid().ToString("N")[..8];
        var contract = Guid.CreateVersion7();
        var (cancelled, active, active2, scheduled, quote) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var t0 = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);

        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
        await db.Database.OpenConnectionAsync();
        // Tudo numa transação desfeita no fim: o esquema de cópia (sem índices) recebe as linhas antigas da INT-07b e roda o mesmo SQL da migration.
        await using var tx = await db.Database.BeginTransactionAsync();
        var connection = db.Database.GetDbConnection();
        var transaction = tx.GetDbTransaction();
        var setup = string.Join('\n',
            "CREATE SCHEMA " + schema + ";",
            "CREATE TABLE " + schema + ".contract_subscriptions AS SELECT * FROM commercial.contract_subscriptions WHERE false;",
            "CREATE TABLE " + schema + ".subscription_items AS SELECT * FROM commercial.subscription_items WHERE false;",
            "INSERT INTO " + schema + ".contract_subscriptions (id, contract_id, external_id, status, created_at, item_id, plan_name, external_unit_price, external_quantity, monthly_amount) VALUES",
            Row(cancelled, contract, "ass-1", "Cancelled", t0, "Cancelado", 10m, 1, 10m) + ",",
            Row(active, contract, "ass-1", "Active", t0.AddDays(1), "Administrativo", 20m, 2, 40m) + ",",
            Row(active2, contract, "ass-1", "Active", t0.AddDays(2), "Operacional", 5m, 3, 15m) + ",",
            Row(scheduled, contract, "ass-1", "Scheduled", t0.AddDays(3), "Agendado", 7m, 1, 7m) + ",",
            Row(quote, contract, null, "Active", t0, "Suporte mensal", null, null, 500m) + ";");
        await ExecAsync(connection, transaction, setup);
        await ExecAsync(connection, transaction, SubscriptionItemsUsageRec01g.DataSql(schema));

        var rows = (await ReadAsync(connection, transaction,
                "SELECT id::text || '|' || status || '|' || COALESCE(merged_into_id::text, '-') || '|' || monthly_amount::text || '|' || (billing_start_competence IS NOT NULL)::text FROM "
                + schema + ".contract_subscriptions"))
            .Select(r => r.Split('|')).ToDictionary(p => Guid.Parse(p[0]), p => (Status: p[1], Merged: p[2], Amount: decimal.Parse(p[3], System.Globalization.CultureInfo.InvariantCulture), Floor: p[4] == "true"));
        var items = (await ReadAsync(connection, transaction, "SELECT subscription_id::text FROM " + schema + ".subscription_items")).GroupBy(Guid.Parse).ToDictionary(g => g.Key, g => g.Count());
        await tx.RollbackAsync();

        rows[active].Should().Be(("Active", "-", 55m, true), "a principal é a ativa mais antiga, com a soma só das linhas ativas (40 + 15) e o piso");
        rows[active2].Should().Be(("Ended", active.ToString(), 15m, false), "mesma situação: juntada na principal");
        rows[cancelled].Should().Be(("Cancelled", active.ToString(), 10m, false), "situação diferente: fica só como histórico, fora da soma, com a situação de antes");
        rows[scheduled].Should().Be(("Ended", active.ToString(), 7m, false), "situação diferente e viva: encerrada, fora da soma");
        rows[quote].Should().Be(("Active", "-", 500m, false), "a do orçamento não muda");
        items[active].Should().Be(2, "os itens das linhas de mesma situação");
        items[cancelled].Should().Be(1, "a de situação diferente fica com o próprio item");
        items[scheduled].Should().Be(1);
        items[quote].Should().Be(1);
        items.Should().NotContainKey(active2);
    }

    private static string Row(Guid id, Guid contract, string? code, string status, DateTimeOffset created, string name, decimal? unitPrice, int? quantity, decimal amount) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"('{id}', '{contract}', {(code is null ? "NULL" : "'" + code + "'")}, '{status}', '{created:O}', NULL, '{name}', {(unitPrice is { } p ? p.ToString(System.Globalization.CultureInfo.InvariantCulture) : "NULL")}, {(quantity is { } q ? q.ToString(System.Globalization.CultureInfo.InvariantCulture) : "NULL")}, {amount})");

    private static async Task ExecAsync(DbConnection connection, DbTransaction transaction, string sql)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> ReadAsync(DbConnection connection, DbTransaction transaction, string sql)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }
}
