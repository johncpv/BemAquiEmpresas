using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Finance.Application;
using BemAqui.Finance.Application.Reconciliation;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// BNK-05b, integração: "Resgate de aplicação" a partir da linha de entrada. O principal volta como transferência da conta de aplicação (fora da
/// DRE) e só o rendimento entra como lançamento sem OP; a soma tem de bater com a linha (422), a linha conciliada não concilia de novo (409) e a
/// conta de aplicação pode nascer no diálogo (com <c>finance.create</c>).
/// </summary>
public partial class ReconciliationTests
{
    private static Task<HttpResponseMessage> RedemptionAsync(HttpClient client, Guid account, Guid line, uint version, decimal principal, decimal yield, Guid? from = null,
        string? newAccountName = null, Guid? yieldAccountId = null, decimal? openingBalance = null) =>
        client.PostAsJsonAsync(Account(account) + $"/reconciliation/lines/{line}/redemption", new
        {
            fromAccountId = from, newAccountName, principal, yield, yieldAccountId, reason = (string?)null, backdateReason = (string?)null, lineVersion = version, openingBalance,
        });

    private static async Task<Guid> InvestmentAccountAsync(HttpClient owner)
    {
        var created = await owner.PostAsJsonAsync("/api/v1/finance/bank-accounts", new
        {
            name = "Aplicação " + Guid.NewGuid().ToString("N")[..6], kind = "Investment", bankCode = (string?)null, agency = (string?)null, account = (string?)null,
            openingBalance = (decimal?)null, openingDate = (string?)null, isDefault = false,
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Resgate_concilia_a_transferencia_e_o_rendimento_a_soma_bate_com_a_linha_e_nao_concilia_duas_vezes()
    {
        var (_, owner, account) = await AccountAsync();
        var investment = await InvestmentAccountAsync(owner);
        var lines = await LinesAsync(account, StatementSource.Api, null,
            new L(400.80m, -2, "CDB CREDITO BANCO INTER S A", StatementLineKind.Yield), new L(101.85m, -1, "CDB CREDITO BANCO INTER S A", StatementLineKind.Yield));
        var view = await ViewAsync(owner, account);

        // A soma que não bate não grava nada.
        var wrong = await ProblemAsync(await RedemptionAsync(owner, account, lines[1], VersionOf(view, lines[1]), 100m, 1m, investment), HttpStatusCode.UnprocessableEntity);
        wrong.GetProperty("detail").GetString().Should().StartWith(ReconciliationService.RedemptionSumMessage);
        (await DbAsync(db => db.FinancialTransactions.CountAsync(t => t.BankAccountId == account || t.BankAccountId == investment))).Should().Be(0);

        var done = await OkAsync(await RedemptionAsync(owner, account, lines[0], VersionOf(view, lines[0]), 400m, 0.80m, investment));
        done.GetProperty("kind").GetString().Should().Be("Redemption");
        done.GetProperty("transactions").GetInt32().Should().Be(2);

        var stored = await DbAsync(async db => new
        {
            Transfer = await db.BankTransfers.AsNoTracking().SingleAsync(t => t.ToAccountId == account),
            Entry = await db.BankEntries.AsNoTracking().SingleAsync(e => e.BankAccountId == account),
            Here = await db.FinancialTransactions.AsNoTracking().Where(t => t.BankAccountId == account).ToListAsync(),
            There = await db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.BankAccountId == investment),
            Line = await db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == lines[0]),
        });
        stored.Transfer.Should().Match<BankTransfer>(t => t.FromAccountId == investment && t.Amount == 400m && t.Date == Today.AddDays(-2));
        stored.Entry.Should().Match<BankEntry>(e => e.Kind == BankEntryKind.Yield && e.Amount == 0.80m && e.Date == Today.AddDays(-2));
        stored.Here.Should().HaveCount(2).And.OnlyContain(t => t.Reconciled && t.StatementLineId == lines[0]);
        stored.Here.Sum(t => t.Amount).Should().Be(400.80m);
        stored.Here.Should().ContainSingle(t => t.Type == TransactionType.Transfer && t.Amount == 400m, "o principal é transferência, fora da DRE");
        stored.There.Amount.Should().Be(-400m);
        stored.Line.Status.Should().Be(StatementLineStatus.Reconciled);

        // A mesma linha não vira um segundo resgate.
        (await ProblemAsync(await RedemptionAsync(owner, account, lines[0], stored.Line.Version, 400m, 0.80m, investment), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be("bank_statement_line_not_pending");
        (await DbAsync(db => db.BankTransfers.CountAsync(t => t.ToAccountId == account))).Should().Be(1);
    }

    [Fact]
    public async Task Conta_de_aplicacao_criada_no_dialogo_com_quem_cadastra()
    {
        var (_, owner, account) = await AccountAsync();
        var (_, payer, _) = await UserAsync(false, "finance.view", "finance.edit", "finance.pay");
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(7.85m, -1, "RESGATE APLICACAO POUPANCA", StatementLineKind.Other));
        var view = await ViewAsync(owner, account);
        var name = "Conta de aplicação Inter " + Guid.NewGuid().ToString("N")[..6];

        // Criar a conta é cadastro: quem só paga escolhe uma que já existe.
        (await ProblemAsync(await RedemptionAsync(payer, account, lines[0], VersionOf(view, lines[0]), 7.85m, 0m, newAccountName: name), HttpStatusCode.Forbidden))
            .GetProperty("code").GetString().Should().Be("forbidden");

        var done = await OkAsync(await RedemptionAsync(owner, account, lines[0], VersionOf(view, lines[0]), 7.85m, 0m, newAccountName: name));
        done.GetProperty("transactions").GetInt32().Should().Be(1, "sem rendimento, só a transferência");
        var created = await DbAsync(db => db.BankAccounts.AsNoTracking().SingleAsync(a => a.Name == name));
        created.Kind.Should().Be(BankAccountKind.Investment);
        created.IsDefault.Should().BeFalse();
        (await DbAsync(db => db.BankTransfers.AsNoTracking().SingleAsync(t => t.ToAccountId == account))).FromAccountId.Should().Be(created.Id);
        (await DbAsync(db => db.BankEntries.CountAsync(e => e.BankAccountId == account))).Should().Be(0);
    }

    [Fact]
    public async Task Resgate_recusa_conta_que_nao_e_de_aplicacao_saida_e_falha_no_meio_sem_deixar_nada()
    {
        var (_, owner, account) = await AccountAsync();
        var other = await BankIntegrationFixture.BankAccountAsync(owner, "341");
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(50.30m, -1, "CDB CREDITO", StatementLineKind.Yield), new L(-20m, -1, "APLICACAO CDB", StatementLineKind.Other));
        var view = await ViewAsync(owner, account);
        var version = VersionOf(view, lines[0]);

        foreach (var wrong in new[] { other, account })
        {
            (await ProblemAsync(await RedemptionAsync(owner, account, lines[0], version, 50m, 0.30m, wrong), HttpStatusCode.UnprocessableEntity))
                .GetProperty("errors").TryGetProperty("fromAccountId", out _).Should().BeTrue("só conta de aplicação ativa, nunca a própria conta");
        }

        (await ProblemAsync(await RedemptionAsync(owner, account, lines[1], VersionOf(view, lines[1]), 20m, 0m, newAccountName: "Aplicação X"), HttpStatusCode.UnprocessableEntity))
            .GetProperty("detail").GetString().Should().Be("Só uma entrada do banco é resgate de aplicação.");

        // Falha depois da transferência (conta de despesa no rendimento): nada fica, nem a conta nova.
        var expense = await DbAsync(db => db.Accounts.Where(a => a.Code == "3.5").Select(a => a.Id).SingleAsync());
        var name = "Aplicação " + Guid.NewGuid().ToString("N")[..6];
        await ProblemAsync(await RedemptionAsync(owner, account, lines[0], version, 50m, 0.30m, newAccountName: name, yieldAccountId: expense), HttpStatusCode.UnprocessableEntity);
        (await DbAsync(db => db.BankTransfers.CountAsync(t => t.ToAccountId == account))).Should().Be(0, "a transferência é desfeita com a transação");
        (await DbAsync(db => db.BankAccounts.IgnoreQueryFilters().CountAsync(a => a.Name == name))).Should().Be(0, "a conta nova também");
        (await DbAsync(db => db.FinancialTransactions.CountAsync(t => t.BankAccountId == account))).Should().Be(0);
        (await DbAsync(db => db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == lines[0]))).Status.Should().Be(StatementLineStatus.Pending);

        // B6: casas decimais no campo certo e valor acima do limite como 422.
        (await ProblemAsync(await RedemptionAsync(owner, account, lines[0], version, 50m, 0.301m, other), HttpStatusCode.UnprocessableEntity))
            .GetProperty("errors").TryGetProperty("yield", out _).Should().BeTrue();
        (await ProblemAsync(await RedemptionAsync(owner, account, lines[0], version, 79_228_162_514_264_337_593_543_950_335m, 1m, other), HttpStatusCode.UnprocessableEntity))
            .GetProperty("detail").GetString().Should().Be("Valor acima do limite.");
    }

    [Fact]
    public async Task Conta_de_aplicacao_nasce_com_o_que_estava_aplicado_e_fica_fora_do_caixa_disponivel()
    {
        var (_, owner, account) = await AccountAsync();
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(400.80m, -1, "CDB CREDITO BANCO INTER S A", StatementLineKind.Yield));
        var view = await ViewAsync(owner, account);
        var name = "Conta de aplicação " + Guid.NewGuid().ToString("N")[..6];
        await OkAsync(await RedemptionAsync(owner, account, lines[0], VersionOf(view, lines[0]), 400m, 0.80m, newAccountName: name));
        var created = await DbAsync(db => db.BankAccounts.AsNoTracking().SingleAsync(a => a.Name == name));
        created.Should().Match<BankAccount>(a => a.OpeningBalance == 400m && a.OpeningDate == Today.AddDays(-1));

        var balances = await OkAsync(await owner.GetAsync("/api/v1/finance/bank-accounts/balances"));
        var accounts = balances.GetProperty("accounts").EnumerateArray().ToList();
        var mine = accounts.Single(a => a.GetProperty("id").GetGuid() == created.Id);
        mine.GetProperty("currentBalance").GetDecimal().Should().Be(0m, "o resgate devolveu tudo o que estava aplicado");
        mine.GetProperty("investment").GetBoolean().Should().BeTrue();
        balances.GetProperty("consolidated").GetDecimal().Should().Be(accounts.Where(a => !a.GetProperty("investment").GetBoolean()).Sum(a => a.GetProperty("currentBalance").GetDecimal()));
        balances.GetProperty("investments").GetDecimal().Should().Be(accounts.Where(a => a.GetProperty("investment").GetBoolean()).Sum(a => a.GetProperty("currentBalance").GetDecimal()));

        // A conta de aplicação não é padrão nem paga OP.
        var asDefault = await owner.PutAsJsonAsync($"/api/v1/finance/bank-accounts/{created.Id}", new
        {
            name, kind = "Investment", bankCode = (string?)null, agency = (string?)null, account = (string?)null, openingBalance = 400m, openingDate = Iso(Today.AddDays(-1)), isDefault = true,
        });
        (await ProblemAsync(asDefault, HttpStatusCode.UnprocessableEntity)).GetProperty("errors").TryGetProperty("isDefault", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Conta_com_integracao_nao_vira_aplicacao()
    {
        var (_, owner, account) = await AccountAsync();
        await DbAsync(async db =>
        {
            var row = await db.BankAccounts.SingleAsync(a => a.Id == account);
            row.Provider = BankProvider.Inter;
            return await db.SaveChangesAsync();
        });
        var response = await owner.PutAsJsonAsync($"/api/v1/finance/bank-accounts/{account}", new
        {
            name = "Inter integrada", kind = "Investment", bankCode = (string?)null, agency = (string?)null, account = (string?)null, openingBalance = (decimal?)null,
            openingDate = (string?)null, isDefault = false,
        });
        (await ProblemAsync(response, HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString().Should().Be(BankAccountService.IntegratedKindMessage);
    }
}
