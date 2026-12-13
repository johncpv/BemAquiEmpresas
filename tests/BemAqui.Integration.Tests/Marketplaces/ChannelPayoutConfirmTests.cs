using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Payouts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using BemAqui.Finance.Application;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00m2, integração (Testcontainers, conector de teste, nenhum canal real): confirmar o repasse baixa o título contra o canal pela linha do extrato e lança as
/// despesas pelo contrato do Financeiro; confirmar de novo (inclusive ao mesmo tempo) não duplica; quem enviou o arquivo não confirma; diferença acima da tolerância
/// só com decisão; desfazer estorna (nada é apagado); 2FA e permissão; IDOR.
/// </summary>
public class ChannelPayoutConfirmTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private DateOnly Today => BusinessTime.Today(_h.Clock);

    private DateOnly Day => Today.AddDays(-1);

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private const string Base = "/api/v1/marketplaces/payouts";

    /// <summary>Conta pronta com um pedido pago de 300 (tarifas de 60, título de 240), "Onde lançar cada tarifa" preenchido e o caixa como "Onde o dinheiro cai".</summary>
    private async Task<(Guid Account, string Seller, OrderScript Script, string OrderId, Guid ReceivableId, Guid Bank)> ReadyAsync(Tenant tenant)
    {
        var (account, seller, script) = await _h.AccountAsync(tenant);
        var (product, _) = await _h.ProductAsync(tenant, 20);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(tenant, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 150m)]);
        script.Fees[id] = new ChannelFeesData("BRL", 300m,
        [
            new ChannelFeeData(ChannelFeeKinds.Commission, 40m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource),
            new ChannelFeeData(ChannelFeeKinds.SellerShipping, 20m, ChannelFeeDirection.Charge, ChannelFeeSource.ShipmentResource, "envio-1"),
        ], Today.AddDays(5));
        await _h.FetchAsync(tenant, account, id);
        var receivable = (await _h.MirrorAsync(tenant, account, id))!.ReceivableId!.Value;
        var bank = await _h.WithDbAsync(tenant, async db =>
        {
            var bankId = await db.BankAccounts.Where(b => b.IsActive).OrderBy(b => b.Name).Select(b => b.Id).FirstAsync();
            var entity = await db.ChannelAccounts.SingleAsync(a => a.Id == account);
            entity.SetPayoutSettings(bankId, 0m, 50m).IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
            return bankId;
        });

        var (_, owner) = await _h.OwnerAsync(tenant);
        var url = $"/api/v1/marketplaces/accounts/{account}/fee-accounts";
        var view = await ChannelOrderHarness.JsonAsync(await owner.GetAsync(url));
        var expense = view.GetProperty("options").EnumerateArray().First().GetProperty("id").GetGuid();
        var all = new { rows = ChannelFeeKinds.All.Select(k => new { kind = k, ledgerAccountId = (Guid?)expense }).ToArray(), payoutDaysAfterDelivery = (int?)7, costCenterId = (Guid?)null };
        (await owner.PutAsJsonAsync(url, all)).StatusCode.Should().Be(HttpStatusCode.OK);
        return (account, seller, script, id, receivable, bank);
    }

    private PayoutLineRaw Release(string order, decimal net = 240m) =>
        new("R" + order, PayoutReleaseKinds.OrderRelease, ChannelFeeKinds.Commission, order, net + 60m, 60m, net, Day);

    /// <summary>O saque do canal para "Onde o dinheiro cai": é o valor que a linha do extrato tem.</summary>
    private PayoutLineRaw Withdrawal(string order, decimal net) => new("W" + order, PayoutReleaseKinds.Withdrawal, null, null, 0m, 0m, net, Day);

    /// <summary>Linha do extrato na conta (API do banco; com <paramref name="importedBy"/>, OFX importado por essa pessoa), no dia do repasse ou no dado.</summary>
    private Task<Guid> StatementLineAsync(Tenant tenant, Guid bank, decimal amount, DateOnly? date = null, Guid? importedBy = null) => _h.WithDbAsync(tenant, async db =>
    {
        var source = importedBy is null ? StatementSource.Api : StatementSource.Ofx;
        var batch = new BankStatementBatch
        {
            BankAccountId = bank, Source = source, Trigger = importedBy is null ? StatementTrigger.Manual : StatementTrigger.Upload, BankVerified = true, NewCount = 1,
            ImportedAt = DateTimeOffset.UtcNow, ImportedBy = importedBy,
        };
        db.BankStatementBatches.Add(batch);
        var line = new BankStatementLine
        {
            BankAccountId = bank, BatchId = batch.Id, Date = date ?? Day, Amount = amount, Description = "REPASSE CANAL", Kind = StatementLineKind.Pix,
            ExternalId = "x-" + Guid.NewGuid().ToString("N"), Source = source, BankVerified = true, Sequence = 0, ImportedAt = DateTimeOffset.UtcNow,
        };
        db.BankStatementLines.Add(line);
        await db.SaveChangesAsync();
        return line.Id;
    });

    private static async Task<uint> VersionAsync(HttpClient client, Guid import) =>
        (await ChannelOrderHarness.JsonAsync(await client.GetAsync($"{Base}/{import}"))).GetProperty("version").GetUInt32();

    /// <summary>"Confirmar repasse" com a linha do extrato mostrada na prévia e as decisões.</summary>
    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, Guid import, uint version, Guid? line, object[]? orders = null, string? justification = null) =>
        client.PostAsJsonAsync($"{Base}/{import}/confirm", new { version, decisions = new { orders, noOrder = (string?)null, justification, statementLineId = line } });

    private static object Decide(string order, string decision) => new { orderExternalId = order, decision };

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;

    private Task<(int Settlements, int Expenses, decimal ExpenseTotal)> PostingsAsync(Tenant tenant, Guid import) => _h.WithDbAsync(tenant, async db => (
        await db.ChannelSettlements.AsNoTracking().CountAsync(s => s.SourceId == import && s.UndoneAt == null),
        await db.ChannelExpenses.AsNoTracking().CountAsync(e => e.SourceId == import && e.ReversedAt == null),
        await db.ChannelExpenses.AsNoTracking().Where(e => e.SourceId == import && e.ReversedAt == null).SumAsync(e => e.Amount)));

    private async Task<(Guid Account, Guid Import, Guid Receivable, Guid Line)> ImportedAsync(Tenant tenant, decimal net = 240m)
    {
        var (account, seller, script, id, receivable, bank) = await ReadyAsync(tenant);
        script.Payouts[Day] = new PayoutReportRaw(seller, "BRL", Day, Day, [Release(id, net), Withdrawal(id, net)]);
        await _h.EnqueueAsync(tenant, account, PayoutSyncKinds.Import, PayoutSyncKinds.Key(Day));
        await _h.RunAsync(tenant, account);
        var import = await _h.WithDbAsync(tenant, db => db.PayoutImports.Where(i => i.AccountId == account).Select(i => i.Id).SingleAsync());
        var line = await StatementLineAsync(tenant, bank, net);
        return (account, import, receivable, line);
    }

    private Task<decimal> BalanceAsync(Tenant tenant, Guid bank) =>
        _h.WithDbAsync(tenant, db => db.FinancialTransactions.AsNoTracking().Where(t => t.BankAccountId == bank).SumAsync(t => t.Amount));

    private Task<Guid> BankOfAsync(Tenant tenant, Guid line) =>
        _h.WithDbAsync(tenant, db => db.BankStatementLines.AsNoTracking().Where(l => l.Id == line).Select(l => l.BankAccountId).SingleAsync());

    /// <summary>Parâmetros da autoconfirmação da conciliação (FIN-10b): modo, teto por par e por dia (o tenant de teste é desta classe; volta ao padrão no fim).</summary>
    private Task<int> SelfConfirmAsync(SelfApprovalMode mode, decimal cap, decimal dailyCap) => _h.WithDbAsync(A, async db =>
    {
        foreach (var (key, value) in new[]
                 {
                     (FinanceParametersService.ReconciliationSelfConfirm, (decimal)mode), (FinanceParametersService.ReconciliationSelfConfirmCap, cap),
                     (FinanceParametersService.ReconciliationSelfConfirmDailyCap, dailyCap),
                 })
        {
            var row = await db.FinanceParameters.SingleOrDefaultAsync(p => p.Key == key);
            if (row is null)
            {
                db.FinanceParameters.Add(new FinanceParameter { Key = key, Value = value });
            }
            else
            {
                row.Value = value;
            }
        }

        return await db.SaveChangesAsync();
    });

    /// <summary>As outras linhas pendentes do mesmo valor na conta saem do caminho (o tenant é compartilhado pelos casos da classe).</summary>
    private Task<int> OnlyPendingLineAsync(Guid bank, Guid keep, decimal amount) => _h.WithDbAsync(A, db => db.BankStatementLines
        .Where(l => l.BankAccountId == bank && l.Id != keep && l.Amount == amount && l.Status == StatementLineStatus.Pending)
        .ExecuteUpdateAsync(u => u.SetProperty(l => l.Status, StatementLineStatus.Ignored)));

    // ---- CA 7, 12, 16, 17 e 6: confirmar baixa o título pela linha escolhida, lança as tarifas sem mexer no saldo e grava quem e quando; de novo (e ao mesmo tempo)
    // não duplica.

    [Fact]
    public async Task Confirmar_baixa_o_titulo_lanca_as_despesas_e_nao_duplica()
    {
        var (_, import, receivable, line) = await ImportedAsync(A);
        var bank = await BankOfAsync(A, line);
        var (_, owner) = await _h.OwnerAsync(A, recentTwoFactor: true);

        var preview = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"{Base}/{import}/confirmation-preview", new { statementLineId = line }));
        (preview.GetProperty("canConfirm").GetBoolean(), preview.GetProperty("noDifference").GetBoolean(), preview.GetProperty("titles").GetInt32(),
            preview.GetProperty("cash").GetDecimal(), preview.GetProperty("expenses").GetDecimal()).Should().Be((true, true, 1, 240m, 60m));
        preview.GetProperty("feeAccountsToConfirm").GetBoolean().Should().BeTrue("o mapeamento ainda não foi confirmado com a contadora");
        preview.GetProperty("statementLine").GetProperty("id").GetGuid().Should().Be(line);

        // Sem a prova recente do 2FA e só com ver: recusado, nada baixado.
        var (_, noOtp) = await _h.OwnerAsync(A);
        var version = await VersionAsync(owner, import);
        var refused = await ConfirmAsync(noOtp, import, version, line);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(refused)).Should().Be("two_factor_required");
        (await ConfirmAsync(await _h.UserAsync(A, "marketplaces.view", recentTwoFactor: true), import, version, line)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));

        // Duas confirmações ao mesmo tempo (réplicas): uma baixa, a outra recebe conflito. O saldo sobe só o que caiu (CA 6).
        var before = await BalanceAsync(A, bank);
        var (_, other) = await _h.OwnerAsync(A, recentTwoFactor: true);
        var both = await Task.WhenAll(ConfirmAsync(owner, import, version, line), ConfirmAsync(other, import, version, line));
        both.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        both.Single(r => r.StatusCode != HttpStatusCode.OK).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await BalanceAsync(A, bank)).Should().Be(before + 240m, "a despesa entra no DRE e não no saldo");

        var title = await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivable));
        (title.Status, title.PaidAmount, title.ExpectedFee, title.Amount).Should().Be((ReceivableStatus.Paid, 240m, (decimal?)60m, 240m));
        (await _h.WithDbAsync(A, db => db.ReceivableSettlements.AsNoTracking().Where(s => s.ReceivableId == receivable).Select(s => s.Source).ToListAsync()))
            .Should().Equal(SettlementSource.Channel);
        (await PostingsAsync(A, import)).Should().Be((1, 1, 60m));
        var confirmed = await _h.WithDbAsync(A, db => db.PayoutImports.AsNoTracking().SingleAsync(i => i.Id == import));
        (confirmed.ConfirmedAt is not null, confirmed.ConfirmedBy is not null, confirmed.StatementLineId).Should().Be((true, true, (Guid?)line));
        (await _h.WithDbAsync(A, db => db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == line))).Status.Should().Be(StatementLineStatus.Reconciled);
        (await _h.WithDbAsync(A, db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains("ChannelPayoutConfirmed")).Select(m => m.Payload).ToListAsync()))
            .Count(p => p.Contains(import.ToString(), StringComparison.Ordinal))
            .Should().Be(1);
        var expenseId = await _h.WithDbAsync(A, db => db.ChannelExpenses.Where(e => e.SourceId == import).Select(e => e.Id.ToString()).SingleAsync());
        (await _h.WithDbAsync(A, db => db.AuditEntries.CountAsync(a => a.EntityId == expenseId))).Should().BeGreaterThan(0, "a despesa é auditada");

        // De novo, um a um e no conjunto: nada é baixado duas vezes.
        var again = await ConfirmAsync(owner, import, await VersionAsync(owner, import), line);
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(again)).Should().Be(ChannelPayoutConfirmation.AlreadyConfirmedCode);
        var many = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"{Base}/confirm",
            new { items = new[] { new { id = import, version = await VersionAsync(owner, import) } } }));
        (many.GetProperty("confirmed").GetInt32(), many.GetProperty("failed").GetInt32()).Should().Be((0, 1));
        (await PostingsAsync(A, import)).Should().Be((1, 1, 60m));
        (await _h.WithDbAsync(A, db => db.ReceivableSettlements.AsNoTracking().CountAsync(s => s.ReceivableId == receivable))).Should().Be(1);

        // Revisão M1: o "Desfazer conciliação" comum do Financeiro recusa a conciliação de um repasse.
        var reconciliation = await _h.WithDbAsync(A, db => db.ChannelSettlements.AsNoTracking().Where(s => s.SourceId == import).Select(s => s.ReconciliationId).SingleAsync());
        var reconVersion = await _h.WithDbAsync(A, db => db.BankReconciliations.AsNoTracking().Where(r => r.Id == reconciliation).Select(r => r.Version).SingleAsync());
        var common = await owner.PostAsJsonAsync($"/api/v1/finance/bank-accounts/{bank}/reconciliations/{reconciliation}/undo", new { reason = "Teste", version = reconVersion });
        common.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(common)).Should().Be(BemAqui.Finance.Application.Reconciliation.ReconciliationService.ChannelReconciliationCode);
        (await _h.WithDbAsync(A, db => db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == line))).Status.Should().Be(StatementLineStatus.Reconciled);
    }

    // ---- Revisão M4: com mais de uma linha do mesmo valor na janela, a pessoa escolhe (a mais perto do saque vem primeiro); linha que mudou é recusada.

    [Fact]
    public async Task Duas_linhas_do_mesmo_valor_pedem_a_escolha_da_linha()
    {
        var (_, import, receivable, near) = await ImportedAsync(A);
        var bank = await BankOfAsync(A, near);
        var far = await StatementLineAsync(A, bank, 240m, Today); // hoje: baixa no futuro é recusada
        var (_, owner) = await _h.OwnerAsync(A, recentTwoFactor: true);

        var preview = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"{Base}/{import}/confirmation-preview", new { }));
        preview.GetProperty("blocks").EnumerateArray().Select(b => b.GetProperty("code").GetString()).Should().Contain(ChannelPayoutConfirmation.LineChoiceCode);
        var candidates = preview.GetProperty("statementLines").EnumerateArray().ToList();
        candidates.Select(c => c.GetProperty("id").GetGuid()).Should().Contain([near, far]);
        DateOnly.Parse(candidates[0].GetProperty("date").GetString()!, Inv).Should().Be(Day, "a da data do saque vem primeiro");

        var version = await VersionAsync(owner, import);
        var unchosen = await ConfirmAsync(owner, import, version, null);
        unchosen.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await CodeAsync(unchosen)).Should().Be(ChannelPayoutConfirmation.LineChoiceCode);
        (await CodeAsync(await ConfirmAsync(owner, import, version, Guid.NewGuid()))).Should().Be(ChannelPayoutConfirmation.LineGoneCode);
        (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));

        (await ConfirmAsync(owner, import, version, far)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _h.WithDbAsync(A, db => db.PayoutImports.AsNoTracking().SingleAsync(i => i.Id == import))).StatementLineId.Should().Be(far);
        (await _h.WithDbAsync(A, db => db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == near))).Status.Should().Be(StatementLineStatus.Pending);
        (await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivable))).Status.Should().Be(ReceivableStatus.Paid);
    }

    // ---- CA 16: quem enviou o arquivo não confirma (a prévia já diz, sem ler o Financeiro); outra pessoa com marketplaces.approve confirma.

    [Fact]
    public async Task Quem_enviou_o_arquivo_nao_confirma()
    {
        var (account, seller, _, id, receivable, bank) = await ReadyAsync(A);
        var (_, uploader) = await _h.OwnerAsync(A, recentTwoFactor: true);
        var content = string.Join('\n',
            $"#repasses;{seller};BRL;{Day.ToString("yyyy-MM-dd", Inv)};{Day.ToString("yyyy-MM-dd", Inv)}",
            string.Join(';', "R" + id, PayoutReleaseKinds.OrderRelease, ChannelFeeKinds.Commission, id, "300", "60", "240", Day.ToString("yyyy-MM-dd", Inv)),
            string.Join(';', "W" + id, PayoutReleaseKinds.Withdrawal, string.Empty, string.Empty, "0", "0", "240", Day.ToString("yyyy-MM-dd", Inv)));
        (await uploader.PostAsync($"/api/v1/marketplaces/accounts/{account}/payouts/file",
            new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", "repasses.csv" } })).StatusCode.Should().Be(HttpStatusCode.OK);
        var import = await _h.WithDbAsync(A, db => db.PayoutImports.Where(i => i.AccountId == account).Select(i => i.Id).SingleAsync());
        var line = await StatementLineAsync(A, bank, 240m);
        var version = await VersionAsync(uploader, import);

        var preview = await ChannelOrderHarness.JsonAsync(await uploader.PostAsJsonAsync($"{Base}/{import}/confirmation-preview", new { statementLineId = line }));
        preview.GetProperty("blocks").EnumerateArray().Single().GetProperty("code").GetString().Should().Be(ChannelPayoutConfirmation.SegregationCode);
        (preview.GetProperty("statementLine").ValueKind, preview.GetProperty("expenseLines").GetArrayLength()).Should().Be((JsonValueKind.Null, 0));

        var refused = await ConfirmAsync(uploader, import, version, line);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(refused)).Should().Be(ChannelPayoutConfirmation.SegregationCode);
        (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));

        // Revisão B1: sem finance.view, a prévia não mostra a linha do extrato nem as contas contábeis.
        var approver = await _h.UserAsync(A, "marketplaces.view,marketplaces.approve", recentTwoFactor: true);
        var blind = await ChannelOrderHarness.JsonAsync(await approver.PostAsJsonAsync($"{Base}/{import}/confirmation-preview", new { statementLineId = line }));
        (blind.GetProperty("statementLine").ValueKind, blind.GetProperty("statementLines").GetArrayLength()).Should().Be((JsonValueKind.Null, 0));
        blind.GetProperty("expenseLines").EnumerateArray().Should().OnlyContain(e => e.GetProperty("ledgerAccountName").ValueKind == JsonValueKind.Null);

        (await ConfirmAsync(approver, import, version, line)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivable))).Status.Should().Be(ReceivableStatus.Paid);
        (await _h.WithDbAsync(A, db => db.PayoutImports.AsNoTracking().SingleAsync(i => i.Id == import))).SelfConfirmed.Should().BeFalse();
    }

    // ---- CA 10: diferença acima da tolerância não entra sozinha; só com decisão e justificativa.

    [Fact]
    public async Task Diferenca_acima_da_tolerancia_exige_decisao()
    {
        var (_, import, receivable, line) = await ImportedAsync(A, net: 230m);
        var (_, owner) = await _h.OwnerAsync(A, recentTwoFactor: true);

        var preview = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"{Base}/{import}/confirmation-preview", new { statementLineId = line }));
        (preview.GetProperty("canConfirm").GetBoolean(), preview.GetProperty("noDifference").GetBoolean()).Should().Be((false, false));
        preview.GetProperty("blocks").EnumerateArray().Select(b => b.GetProperty("code").GetString()).Should().Contain("payout_decision_required");

        var version = await VersionAsync(owner, import);
        var undecided = await ConfirmAsync(owner, import, version, line);
        undecided.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await CodeAsync(undecided)).Should().Be("payout_decision_required");
        var many = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"{Base}/confirm", new { items = new[] { new { id = import, version } } }));
        many.GetProperty("confirmed").GetInt32().Should().Be(0, "diferença nunca entra no lote sem diferença");
        (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));

        var order = await _h.WithDbAsync(A, db => db.PayoutReleases.Where(r => r.ImportId == import && r.ChannelOrderExternalId != null).Select(r => r.ChannelOrderExternalId!).SingleAsync());
        var noJustification = await ConfirmAsync(owner, import, version, line, [Decide(order, "AcceptAsFee")]);
        (await CodeAsync(noJustification)).Should().Be("payout_justification_required");

        var ok = await ChannelOrderHarness.JsonAsync(await ConfirmAsync(owner, import, version, line, [Decide(order, "AcceptAsFee")], "Tarifa extra confirmada no painel do canal"));
        (ok.GetProperty("cash").GetDecimal(), ok.GetProperty("expenses").GetDecimal()).Should().Be((230m, 70m));
        var title = await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivable));
        (title.Status, title.ExpectedFee, title.Amount).Should().Be((ReceivableStatus.Paid, (decimal?)70m, 230m));
        (await _h.WithDbAsync(A, db => db.ChannelExpenses.AsNoTracking().Where(e => e.SourceId == import).Select(e => e.Kind).ToListAsync()))
            .Should().BeEquivalentTo([ChannelFeeKinds.Commission, ChannelFeeKinds.Other]);
        (await _h.WithDbAsync(A, db => db.PayoutImports.AsNoTracking().SingleAsync(i => i.Id == import))).ConfirmJustification
            .Should().Be("Tarifa extra confirmada no painel do canal");
    }

    // ---- CA 18 e 6: desfazer estorna a baixa e a despesa (nada apagado), devolve a linha, o título e o saldo; depois confirma de novo.

    [Fact]
    public async Task Desfazer_estorna_a_baixa_e_a_despesa_e_permite_confirmar_de_novo()
    {
        var (_, import, receivable, line) = await ImportedAsync(A);
        var bank = await BankOfAsync(A, line);
        var (_, owner) = await _h.OwnerAsync(A, recentTwoFactor: true);
        var before = await BalanceAsync(A, bank);
        (await ConfirmAsync(owner, import, await VersionAsync(owner, import), line)).StatusCode.Should().Be(HttpStatusCode.OK);

        var version = await VersionAsync(owner, import);
        (await owner.PostAsJsonAsync($"{Base}/{import}/undo", new { version, reason = " " })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var (_, noOtp) = await _h.OwnerAsync(A);
        (await noOtp.PostAsJsonAsync($"{Base}/{import}/undo", new { version, reason = "Linha errada" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await owner.PostAsJsonAsync($"{Base}/{import}/undo", new { version, reason = "Linha do extrato errada" })).StatusCode.Should().Be(HttpStatusCode.OK);

        var title = await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivable));
        (title.Status, title.PaidAmount, title.Amount, title.ExpectedFee).Should().Be((ReceivableStatus.Open, 0m, 240m, (decimal?)60m));
        (await BalanceAsync(A, bank)).Should().Be(before, "o estorno devolve o saldo");
        (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));
        (await _h.WithDbAsync(A, db => db.ChannelExpenses.AsNoTracking().SingleAsync(e => e.SourceId == import))).ReversalReason.Should().Be("Linha do extrato errada");
        (await _h.WithDbAsync(A, db => db.ChannelSettlements.AsNoTracking().CountAsync(s => s.SourceId == import))).Should().Be(1, "estorno, não exclusão");
        (await _h.WithDbAsync(A, db => db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == line))).Status.Should().Be(StatementLineStatus.Pending);
        var undone = await _h.WithDbAsync(A, db => db.PayoutImports.AsNoTracking().SingleAsync(i => i.Id == import));
        (undone.ConfirmedAt, undone.UndoReason).Should().Be(((DateTimeOffset?)null, "Linha do extrato errada"));

        // O repasse volta a conferido e confirma de novo, com uma baixa ativa só.
        (await ConfirmAsync(owner, import, await VersionAsync(owner, import), line)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PostingsAsync(A, import)).Should().Be((1, 1, 60m));
        (await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivable))).Status.Should().Be(ReceivableStatus.Paid);
    }

    // ---- Revisão M2: dois repasses no mesmo pedido; o mais antigo só se desfaz depois do mais novo (o instantâneo do título é o de antes de cada um).

    [Fact]
    public async Task Desfazer_respeita_a_ordem_quando_dois_repasses_baixam_o_mesmo_titulo()
    {
        var (account, seller, script, id, receivable, bank) = await ReadyAsync(A);
        var earlier = Today.AddDays(-3);
        script.Payouts[earlier] = new PayoutReportRaw(seller, "BRL", earlier, earlier,
            [new PayoutLineRaw("R" + id, PayoutReleaseKinds.OrderRelease, ChannelFeeKinds.Commission, id, 260m, 60m, 200m, earlier),
             new PayoutLineRaw("W" + id, PayoutReleaseKinds.Withdrawal, null, null, 0m, 0m, 200m, earlier)]);
        script.Payouts[Day] = new PayoutReportRaw(seller, "BRL", Day, Day,
            [new PayoutLineRaw("S" + id, PayoutReleaseKinds.OrderRelease, ChannelFeeKinds.Commission, id, 40m, 0m, 40m, Day),
             new PayoutLineRaw("X" + id, PayoutReleaseKinds.Withdrawal, null, null, 0m, 0m, 40m, Day)]);
        foreach (var day in new[] { earlier, Day })
        {
            await _h.EnqueueAsync(A, account, PayoutSyncKinds.Import, PayoutSyncKinds.Key(day));
            await _h.RunAsync(A, account);
        }

        var imports = await _h.WithDbAsync(A, db => db.PayoutImports.AsNoTracking().Where(i => i.AccountId == account).OrderBy(i => i.PeriodTo).Select(i => i.Id).ToListAsync());
        imports.Should().HaveCount(2);
        var (first, second) = (imports[0], imports[1]);
        var firstLine = await StatementLineAsync(A, bank, 200m, earlier);
        var secondLine = await StatementLineAsync(A, bank, 40m);
        var (_, owner) = await _h.OwnerAsync(A, recentTwoFactor: true);
        var keep = new[] { Decide(id, "LeaveOpen") };
        (await ChannelOrderHarness.JsonAsync(await ConfirmAsync(owner, first, await VersionAsync(owner, first), firstLine, keep, "Resto vem no próximo repasse")))
            .GetProperty("cash").GetDecimal().Should().Be(200m);
        (await ChannelOrderHarness.JsonAsync(await ConfirmAsync(owner, second, await VersionAsync(owner, second), secondLine, keep, "Resto do pedido")))
            .GetProperty("cash").GetDecimal().Should().Be(40m);
        (await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivable))).Status.Should().Be(ReceivableStatus.Paid);

        var outOfOrder = await owner.PostAsJsonAsync($"{Base}/{first}/undo", new { version = await VersionAsync(owner, first), reason = "Teste" });
        outOfOrder.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(outOfOrder)).Should().Be(BemAqui.Finance.Application.Reconciliation.ReconciliationService.ChannelUndoOrderCode);

        (await owner.PostAsJsonAsync($"{Base}/{second}/undo", new { version = await VersionAsync(owner, second), reason = "Teste" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await owner.PostAsJsonAsync($"{Base}/{first}/undo", new { version = await VersionAsync(owner, first), reason = "Teste" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var title = await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivable));
        (title.Status, title.PaidAmount, title.ExpectedFee, title.Amount).Should().Be((ReceivableStatus.Open, 0m, (decimal?)60m, 240m));
    }

    // ---- CA 17 e revisão M3: quem importou o OFX só confirma dentro do parâmetro da FIN-10b (modo, teto por par e por dia) e com a linha única do valor.

    [Fact]
    public async Task Autoconfirmacao_segue_o_parametro_da_conciliacao()
    {
        var (_, import, _, apiLine) = await ImportedAsync(A);
        var bank = await BankOfAsync(A, apiLine);
        var (ownerId, owner) = await _h.OwnerAsync(A, recentTwoFactor: true);
        var line = await StatementLineAsync(A, bank, 240m, importedBy: ownerId);
        var version = await VersionAsync(owner, import);
        try
        {
            // Desligado (padrão): quem importou o extrato não confirma.
            (await CodeAsync(await ConfirmAsync(owner, import, version, line))).Should().Be(ChannelPayoutConfirmation.SegregationCode);

            // Ligado, mas acima do teto por par e por dia, ou com outra linha do mesmo valor perto da data: recusa.
            await SelfConfirmAsync(SelfApprovalMode.AnyApprover, 100m, 5000m);
            (await CodeAsync(await ConfirmAsync(owner, import, version, line))).Should().Be(ChannelPayoutConfirmation.SegregationCode);
            await SelfConfirmAsync(SelfApprovalMode.AnyApprover, 1000m, 100m);
            (await CodeAsync(await ConfirmAsync(owner, import, version, line))).Should().Be(ChannelPayoutConfirmation.SegregationCode);
            await SelfConfirmAsync(SelfApprovalMode.AnyApprover, 1000m, 5000m);
            (await CodeAsync(await ConfirmAsync(owner, import, version, line))).Should().Be(ChannelPayoutConfirmation.SegregationCode, "há outra linha de 240 pendente");
            (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));

            // Linha única, dentro dos tetos: confirma sozinho, com o selo.
            await OnlyPendingLineAsync(bank, line, 240m);
            (await ChannelOrderHarness.JsonAsync(await ConfirmAsync(owner, import, version, line))).GetProperty("selfConfirmed").GetBoolean().Should().BeTrue();
            (await _h.WithDbAsync(A, db => db.PayoutImports.AsNoTracking().SingleAsync(i => i.Id == import))).SelfConfirmed.Should().BeTrue();
        }
        finally
        {
            await SelfConfirmAsync(SelfApprovalMode.Never, 1000m, 5000m);
        }
    }

    // ---- CA 18 e B5: período de conciliação fechado recusa confirmar e desfazer.

    [Fact]
    public async Task Periodo_fechado_recusa_confirmar_e_desfazer()
    {
        var (_, import, _, line) = await ImportedAsync(A);
        var bank = await BankOfAsync(A, line);
        var (_, owner) = await _h.OwnerAsync(A, recentTwoFactor: true);
        var closing = new BankReconciliationClosing { BankAccountId = bank, UntilDate = Day, ClosedAt = DateTimeOffset.UtcNow };
        Task<int> Close() => _h.WithDbAsync(A, db => { db.BankReconciliationClosings.Add(closing); return db.SaveChangesAsync(); });
        Task<int> Reopen() => _h.WithDbAsync(A, db => db.BankReconciliationClosings.Where(c => c.Id == closing.Id).ExecuteDeleteAsync());
        try
        {
            await Close();
            var blocked = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"{Base}/{import}/confirmation-preview", new { statementLineId = line }));
            blocked.GetProperty("blocks").EnumerateArray().Select(b => b.GetProperty("code").GetString()).Should().Contain("reconciliation_period_closed");
            (await ConfirmAsync(owner, import, await VersionAsync(owner, import), line)).IsSuccessStatusCode.Should().BeFalse();
            (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));

            await Reopen();
            (await ConfirmAsync(owner, import, await VersionAsync(owner, import), line)).StatusCode.Should().Be(HttpStatusCode.OK);
            await Close();
            var undo = await owner.PostAsJsonAsync($"{Base}/{import}/undo", new { version = await VersionAsync(owner, import), reason = "Teste" });
            undo.IsSuccessStatusCode.Should().BeFalse();
            (await CodeAsync(undo)).Should().Be("reconciliation_period_closed");
            (await PostingsAsync(A, import)).Should().Be((1, 1, 60m));
        }
        finally
        {
            await Reopen();
        }
    }

    // ---- CA 5: fora de uma requisição de pessoa (job, consumidor), os contratos do Financeiro recusam sem lançar nada.

    [Fact]
    public async Task Contratos_recusam_fora_de_requisicao_de_pessoa()
    {
        var (_, import, receivable, line) = await ImportedAsync(A);
        var bank = await BankOfAsync(A, line);
        var ledger = await _h.WithDbAsync(A, db => db.Accounts.Where(a => a.AcceptsEntries && a.IsActive && a.DreGroup != DreGroup.GrossRevenue).Select(a => a.Id).FirstAsync());
        await using var scope = await _h.ScopeAsync(A);
        var expenses = scope.ServiceProvider.GetRequiredService<IChannelExpenses>();
        var posted = await expenses.PostAsync(new ChannelExpensePost(import, "REP-X", Day, bank, [new ChannelExpenseLine(ChannelFeeKinds.Commission, ledger, null, 60m)]));
        (posted.IsFailure, posted.Error!.Code).Should().Be((true, ChannelExpenseService.UserRequiredCode));
        var settled = await scope.ServiceProvider.GetRequiredService<IChannelSettlements>().SettleAsync(new ChannelSettlementRequest(import, "REP-X", bank, line, false,
            [new ChannelSettlementItemInput(receivable, 1, 60m, 240m)], [], []));
        settled.IsFailure.Should().BeTrue();
        (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));
    }

    // ---- CA 19: ids de outra empresa respondem 404.

    [Fact]
    public async Task Ids_de_outra_empresa_respondem_404()
    {
        await _h.ReadyAsync(B);
        var (_, import, _, line) = await ImportedAsync(A);
        var (_, ownerB) = await _h.OwnerAsync(B, recentTwoFactor: true);

        (await ownerB.PostAsJsonAsync($"{Base}/{import}/confirmation-preview", new { })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ConfirmAsync(ownerB, import, 1, line)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ownerB.PostAsJsonAsync($"{Base}/{import}/undo", new { version = 1, reason = "x" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));
    }
}
