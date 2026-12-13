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

    /// <summary>Linha do extrato (API do banco) na conta, no dia do repasse.</summary>
    private Task<Guid> StatementLineAsync(Tenant tenant, Guid bank, decimal amount) => _h.WithDbAsync(tenant, async db =>
    {
        var batch = new BankStatementBatch
        {
            BankAccountId = bank, Source = StatementSource.Api, Trigger = StatementTrigger.Manual, BankVerified = true, NewCount = 1, ImportedAt = DateTimeOffset.UtcNow,
        };
        db.BankStatementBatches.Add(batch);
        var line = new BankStatementLine
        {
            BankAccountId = bank, BatchId = batch.Id, Date = Day, Amount = amount, Description = "REPASSE CANAL", Kind = StatementLineKind.Pix,
            ExternalId = "x-" + Guid.NewGuid().ToString("N"), Source = StatementSource.Api, BankVerified = true, Sequence = 0, ImportedAt = DateTimeOffset.UtcNow,
        };
        db.BankStatementLines.Add(line);
        await db.SaveChangesAsync();
        return line.Id;
    });

    private static async Task<uint> VersionAsync(HttpClient client, Guid import) =>
        (await ChannelOrderHarness.JsonAsync(await client.GetAsync($"{Base}/{import}"))).GetProperty("version").GetUInt32();

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, Guid import, uint version, object? decisions = null) =>
        client.PostAsJsonAsync($"{Base}/{import}/confirm", new { version, decisions });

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

    // ---- CA 7, 12, 16 e 17: confirmar baixa o título pela linha do extrato, lança as tarifas e grava quem e quando; de novo (e ao mesmo tempo) não duplica.

    [Fact]
    public async Task Confirmar_baixa_o_titulo_lanca_as_despesas_e_nao_duplica()
    {
        var (_, import, receivable, _) = await ImportedAsync(A);
        var (_, owner) = await _h.OwnerAsync(A, recentTwoFactor: true);

        var preview = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"{Base}/{import}/confirmation-preview", new { }));
        (preview.GetProperty("canConfirm").GetBoolean(), preview.GetProperty("noDifference").GetBoolean(), preview.GetProperty("titles").GetInt32(),
            preview.GetProperty("cash").GetDecimal(), preview.GetProperty("expenses").GetDecimal()).Should().Be((true, true, 1, 240m, 60m));
        preview.GetProperty("feeAccountsToConfirm").GetBoolean().Should().BeTrue("o mapeamento ainda não foi confirmado com a contadora");

        // Sem a prova recente do 2FA e só com ver: recusado, nada baixado.
        var (_, noOtp) = await _h.OwnerAsync(A);
        var version = await VersionAsync(owner, import);
        var refused = await ConfirmAsync(noOtp, import, version);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(refused)).Should().Be("two_factor_required");
        (await ConfirmAsync(await _h.UserAsync(A, "marketplaces.view", recentTwoFactor: true), import, version)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));

        // Duas confirmações ao mesmo tempo (réplicas): uma baixa, a outra recebe conflito.
        var (_, other) = await _h.OwnerAsync(A, recentTwoFactor: true);
        var both = await Task.WhenAll(ConfirmAsync(owner, import, version), ConfirmAsync(other, import, version));
        both.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        both.Single(r => r.StatusCode != HttpStatusCode.OK).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var title = await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivable));
        (title.Status, title.PaidAmount, title.ExpectedFee, title.Amount).Should().Be((ReceivableStatus.Paid, 240m, (decimal?)60m, 240m));
        (await _h.WithDbAsync(A, db => db.ReceivableSettlements.AsNoTracking().Where(s => s.ReceivableId == receivable).Select(s => s.Source).ToListAsync()))
            .Should().Equal(SettlementSource.Channel);
        (await PostingsAsync(A, import)).Should().Be((1, 1, 60m));
        var confirmed = await _h.WithDbAsync(A, db => db.PayoutImports.AsNoTracking().SingleAsync(i => i.Id == import));
        (confirmed.ConfirmedAt is not null, confirmed.ConfirmedBy is not null, confirmed.StatementLineId is not null).Should().Be((true, true, true));
        // A linha usada é uma linha pendente de 240 do caixa (o tenant de teste é compartilhado: pode ser a de outro caso, a mais antiga).
        (await _h.WithDbAsync(A, db => db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == confirmed.StatementLineId))).Status.Should().Be(StatementLineStatus.Reconciled);
        (await _h.WithDbAsync(A, db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains("ChannelPayoutConfirmed")).Select(m => m.Payload).ToListAsync()))
            .Count(p => p.Contains(import.ToString(), StringComparison.Ordinal))
            .Should().Be(1);
        var expenseId = await _h.WithDbAsync(A, db => db.ChannelExpenses.Where(e => e.SourceId == import).Select(e => e.Id.ToString()).SingleAsync());
        (await _h.WithDbAsync(A, db => db.AuditEntries.CountAsync(a => a.EntityId == expenseId))).Should().BeGreaterThan(0, "a despesa é auditada");

        // De novo, um a um e no conjunto: nada é baixado duas vezes.
        var again = await ConfirmAsync(owner, import, await VersionAsync(owner, import));
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(again)).Should().Be(ChannelPayoutConfirmation.AlreadyConfirmedCode);
        var many = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"{Base}/confirm",
            new { items = new[] { new { id = import, version = await VersionAsync(owner, import) } } }));
        (many.GetProperty("confirmed").GetInt32(), many.GetProperty("failed").GetInt32()).Should().Be((0, 1));
        (await PostingsAsync(A, import)).Should().Be((1, 1, 60m));
        (await _h.WithDbAsync(A, db => db.ReceivableSettlements.AsNoTracking().CountAsync(s => s.ReceivableId == receivable))).Should().Be(1);
    }

    // ---- CA 17: quem enviou o arquivo não confirma; outra pessoa com marketplaces.approve confirma.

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
        await StatementLineAsync(A, bank, 240m);
        var version = await VersionAsync(uploader, import);

        var refused = await ConfirmAsync(uploader, import, version);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(refused)).Should().Be(ChannelPayoutConfirmation.SegregationCode);
        (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));

        var approver = await _h.UserAsync(A, "marketplaces.view,marketplaces.approve", recentTwoFactor: true);
        (await ConfirmAsync(approver, import, version)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivable))).Status.Should().Be(ReceivableStatus.Paid);
        (await _h.WithDbAsync(A, db => db.PayoutImports.AsNoTracking().SingleAsync(i => i.Id == import))).SelfConfirmed.Should().BeFalse();
    }

    // ---- CA 10: diferença acima da tolerância não entra sozinha; só com decisão e justificativa.

    [Fact]
    public async Task Diferenca_acima_da_tolerancia_exige_decisao()
    {
        var (_, import, receivable, _) = await ImportedAsync(A, net: 230m);
        var (_, owner) = await _h.OwnerAsync(A, recentTwoFactor: true);

        var preview = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"{Base}/{import}/confirmation-preview", new { }));
        (preview.GetProperty("canConfirm").GetBoolean(), preview.GetProperty("noDifference").GetBoolean()).Should().Be((false, false));
        preview.GetProperty("blocks").EnumerateArray().Select(b => b.GetProperty("code").GetString()).Should().Contain("payout_decision_required");

        var version = await VersionAsync(owner, import);
        var undecided = await ConfirmAsync(owner, import, version);
        undecided.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await CodeAsync(undecided)).Should().Be("payout_decision_required");
        var many = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"{Base}/confirm", new { items = new[] { new { id = import, version } } }));
        many.GetProperty("confirmed").GetInt32().Should().Be(0, "diferença nunca entra no lote sem diferença");
        (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));

        var order = await _h.WithDbAsync(A, db => db.PayoutReleases.Where(r => r.ImportId == import && r.ChannelOrderExternalId != null).Select(r => r.ChannelOrderExternalId).SingleAsync());
        var noJustification = await ConfirmAsync(owner, import, version, new { orders = new[] { new { orderExternalId = order, decision = "AcceptAsFee" } } });
        (await CodeAsync(noJustification)).Should().Be("payout_justification_required");

        var ok = await ChannelOrderHarness.JsonAsync(await ConfirmAsync(owner, import, version,
            new { orders = new[] { new { orderExternalId = order, decision = "AcceptAsFee" } }, justification = "Tarifa extra confirmada no painel do canal" }));
        (ok.GetProperty("cash").GetDecimal(), ok.GetProperty("expenses").GetDecimal()).Should().Be((230m, 70m));
        var title = await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivable));
        (title.Status, title.ExpectedFee, title.Amount).Should().Be((ReceivableStatus.Paid, (decimal?)70m, 230m));
        (await _h.WithDbAsync(A, db => db.ChannelExpenses.AsNoTracking().Where(e => e.SourceId == import).Select(e => e.Kind).ToListAsync()))
            .Should().BeEquivalentTo([ChannelFeeKinds.Commission, ChannelFeeKinds.Other]);
        (await _h.WithDbAsync(A, db => db.PayoutImports.AsNoTracking().SingleAsync(i => i.Id == import))).ConfirmJustification
            .Should().Be("Tarifa extra confirmada no painel do canal");
    }

    // ---- CA 18: desfazer a confirmação estorna a baixa e a despesa (nada apagado), devolve a linha e o título; depois confirma de novo.

    [Fact]
    public async Task Desfazer_estorna_a_baixa_e_a_despesa_e_permite_confirmar_de_novo()
    {
        var (_, import, receivable, _) = await ImportedAsync(A);
        var (_, owner) = await _h.OwnerAsync(A, recentTwoFactor: true);
        (await ConfirmAsync(owner, import, await VersionAsync(owner, import))).StatusCode.Should().Be(HttpStatusCode.OK);
        var line = (await _h.WithDbAsync(A, db => db.PayoutImports.AsNoTracking().SingleAsync(i => i.Id == import))).StatementLineId!.Value;

        var version = await VersionAsync(owner, import);
        (await owner.PostAsJsonAsync($"{Base}/{import}/undo", new { version, reason = " " })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var (_, noOtp) = await _h.OwnerAsync(A);
        (await noOtp.PostAsJsonAsync($"{Base}/{import}/undo", new { version, reason = "Linha errada" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await owner.PostAsJsonAsync($"{Base}/{import}/undo", new { version, reason = "Linha do extrato errada" })).StatusCode.Should().Be(HttpStatusCode.OK);

        var title = await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivable));
        (title.Status, title.PaidAmount, title.Amount, title.ExpectedFee).Should().Be((ReceivableStatus.Open, 0m, 240m, (decimal?)60m));
        (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));
        (await _h.WithDbAsync(A, db => db.ChannelExpenses.AsNoTracking().SingleAsync(e => e.SourceId == import))).ReversalReason.Should().Be("Linha do extrato errada");
        (await _h.WithDbAsync(A, db => db.ChannelSettlements.AsNoTracking().CountAsync(s => s.SourceId == import))).Should().Be(1, "estorno, não exclusão");
        (await _h.WithDbAsync(A, db => db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == line))).Status.Should().Be(StatementLineStatus.Pending);
        var undone = await _h.WithDbAsync(A, db => db.PayoutImports.AsNoTracking().SingleAsync(i => i.Id == import));
        (undone.ConfirmedAt, undone.UndoReason).Should().Be(((DateTimeOffset?)null, "Linha do extrato errada"));

        // O repasse volta a conferido e confirma de novo, com uma baixa ativa só.
        (await ConfirmAsync(owner, import, await VersionAsync(owner, import))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PostingsAsync(A, import)).Should().Be((1, 1, 60m));
        (await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivable))).Status.Should().Be(ReceivableStatus.Paid);
    }

    // ---- CA 5: fora de uma requisição de pessoa (job, consumidor), os contratos do Financeiro recusam sem lançar nada.

    [Fact]
    public async Task Contratos_recusam_fora_de_requisicao_de_pessoa()
    {
        var (_, import, receivable, line) = await ImportedAsync(A);
        var (bank, ledger) = await _h.WithDbAsync(A, async db => (
            await db.BankStatementLines.Where(l => l.Id == line).Select(l => l.BankAccountId).SingleAsync(),
            await db.Accounts.Where(a => a.AcceptsEntries && a.IsActive && a.DreGroup != DreGroup.GrossRevenue).Select(a => a.Id).FirstAsync()));
        await using var scope = await _h.ScopeAsync(A);
        var expenses = scope.ServiceProvider.GetRequiredService<IChannelExpenses>();
        var posted = await expenses.PostAsync(new ChannelExpensePost(import, "REP-X", Day, bank, [new ChannelExpenseLine(ChannelFeeKinds.Commission, ledger, null, 60m)]));
        (posted.IsFailure, posted.Error!.Code).Should().Be((true, ChannelExpenseService.UserRequiredCode));
        var settled = await scope.ServiceProvider.GetRequiredService<IChannelSettlements>().SettleAsync(new ChannelSettlementRequest(import, "REP-X", bank, line, false,
            [new ChannelSettlementItemInput(receivable, 1, 60m, 240m)], [], []));
        settled.IsFailure.Should().BeTrue();
        (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));
    }

    // ---- CA 20: ids de outra empresa respondem 404.

    [Fact]
    public async Task Ids_de_outra_empresa_respondem_404()
    {
        await _h.ReadyAsync(B);
        var (_, import, _, _) = await ImportedAsync(A);
        var (_, ownerB) = await _h.OwnerAsync(B, recentTwoFactor: true);

        (await ownerB.PostAsJsonAsync($"{Base}/{import}/confirmation-preview", new { })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ConfirmAsync(ownerB, import, 1)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ownerB.PostAsJsonAsync($"{Base}/{import}/undo", new { version = 1, reason = "x" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await PostingsAsync(A, import)).Should().Be((0, 0, 0m));
    }
}
