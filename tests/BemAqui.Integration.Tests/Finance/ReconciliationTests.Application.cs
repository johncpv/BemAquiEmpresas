using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// BNK-05c, integração: "Aplicação" a partir da linha de saída, o espelho do resgate. O valor sai desta conta como transferência para a conta de
/// aplicação (sem receita nem despesa), a linha concilia com a perna desta conta, tudo na mesma transação, e desfazer não estorna a transferência.
/// </summary>
public partial class ReconciliationTests
{
    private static Task<HttpResponseMessage> ApplicationAsync(HttpClient client, Guid account, Guid line, uint version, decimal amount, Guid? to = null, string? newAccountName = null,
        decimal? openingBalance = null, bool confirmDuplicate = false) =>
        client.PostAsJsonAsync(Account(account) + $"/reconciliation/lines/{line}/application", new
        {
            toAccountId = to, newAccountName, amount, backdateReason = (string?)null, lineVersion = version, openingBalance, confirmDuplicate,
        });

    private static async Task<decimal> BalanceOfAsync(HttpClient client, Guid account)
    {
        var balances = await OkAsync(await client.GetAsync("/api/v1/finance/bank-accounts/balances"));
        return balances.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == account).GetProperty("currentBalance").GetDecimal();
    }

    [Fact]
    public async Task Aplicacao_concilia_a_transferencia_sem_receita_nem_despesa_e_fica_fora_do_caixa()
    {
        var (_, owner, account) = await AccountAsync();
        var investment = await InvestmentAccountAsync(owner);
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(-1000m, -2, "APLICACAO CDB", StatementLineKind.Other));
        var view = await ViewAsync(owner, account);

        var done = await OkAsync(await ApplicationAsync(owner, account, lines[0], VersionOf(view, lines[0]), 1000m, investment));
        done.GetProperty("kind").GetString().Should().Be("Application");
        done.GetProperty("transactions").GetInt32().Should().Be(1);

        var stored = await DbAsync(async db => new
        {
            Transfer = await db.BankTransfers.AsNoTracking().SingleAsync(t => t.FromAccountId == account),
            Here = await db.FinancialTransactions.AsNoTracking().Where(t => t.BankAccountId == account).ToListAsync(),
            There = await db.FinancialTransactions.AsNoTracking().Where(t => t.BankAccountId == investment).ToListAsync(),
            Entries = await db.BankEntries.CountAsync(e => e.BankAccountId == account || e.BankAccountId == investment),
            Line = await db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == lines[0]),
        });
        stored.Transfer.Should().Match<BankTransfer>(t => t.ToAccountId == investment && t.Amount == 1000m && t.Date == Today.AddDays(-2));
        stored.Here.Should().ContainSingle().Which.Should().Match<FinancialTransaction>(t => t.Amount == -1000m && t.Reconciled && t.StatementLineId == lines[0] && t.Type == TransactionType.Transfer);
        stored.There.Should().ContainSingle().Which.Amount.Should().Be(1000m);
        stored.Entries.Should().Be(0, "aplicação não é receita nem despesa: sem lançamento sem OP e fora da DRE");
        stored.Line.Status.Should().Be(StatementLineStatus.Reconciled);

        (await BalanceOfAsync(owner, account)).Should().Be(-1000m);
        (await BalanceOfAsync(owner, investment)).Should().Be(1000m, "\"Aplicações financeiras\" ganha o que saiu da corrente");
        var balances = await OkAsync(await owner.GetAsync("/api/v1/finance/bank-accounts/balances"));
        var accounts = balances.GetProperty("accounts").EnumerateArray().ToList();
        balances.GetProperty("consolidated").GetDecimal().Should().Be(accounts.Where(a => !a.GetProperty("investment").GetBoolean()).Sum(a => a.GetProperty("currentBalance").GetDecimal()));
        balances.GetProperty("investments").GetDecimal().Should().Be(accounts.Where(a => a.GetProperty("investment").GetBoolean()).Sum(a => a.GetProperty("currentBalance").GetDecimal()));

        // A mesma linha não vira uma segunda aplicação.
        (await ProblemAsync(await ApplicationAsync(owner, account, lines[0], stored.Line.Version, 1000m, investment), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be("bank_statement_line_not_pending");
        (await DbAsync(db => db.BankTransfers.CountAsync(t => t.FromAccountId == account))).Should().Be(1);
    }

    [Fact]
    public async Task Aplicacao_cria_a_conta_com_saldo_inicial_zero_e_desfazer_nao_estorna()
    {
        var (_, owner, account) = await AccountAsync();
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(-1000m, -2, "APLICACAO CDB", StatementLineKind.Other));
        var view = await ViewAsync(owner, account);
        var name = "Conta de aplicação " + Guid.NewGuid().ToString("N")[..6];

        var done = await OkAsync(await ApplicationAsync(owner, account, lines[0], VersionOf(view, lines[0]), 1000m, newAccountName: name));
        var created = await DbAsync(db => db.BankAccounts.AsNoTracking().SingleAsync(a => a.Name == name));
        created.Should().Match<BankAccount>(a => a.Kind == BankAccountKind.Investment && a.OpeningBalance == 0m && !a.IsDefault);
        (await BalanceOfAsync(owner, created.Id)).Should().Be(1000m);

        // Desfazer: a linha volta a pendente e a perna a não conciliada; a transferência continua, para estornar à parte.
        var rid = done.GetProperty("reconciliationId").GetGuid();
        var version = await DbAsync(db => db.BankReconciliations.AsNoTracking().Where(r => r.Id == rid).Select(r => r.Version).SingleAsync());
        await OkAsync(await owner.PostAsJsonAsync(Account(account) + $"/reconciliations/{rid}/undo", new { reason = "Linha errada", version }));
        var after = await DbAsync(async db => new
        {
            Line = await db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == lines[0]),
            Leg = await db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.BankAccountId == account),
            Transfer = await db.BankTransfers.AsNoTracking().SingleAsync(t => t.FromAccountId == account),
        });
        after.Line.Status.Should().Be(StatementLineStatus.Pending);
        after.Leg.Reconciled.Should().BeFalse();
        after.Transfer.ReversedAt.Should().BeNull("desfazer a conciliação não estorna a transferência");
    }

    [Fact]
    public async Task Aplicacao_recusa_entrada_destino_invalido_e_valor_diferente()
    {
        var (_, owner, account) = await AccountAsync();
        var other = await BankIntegrationFixture.BankAccountAsync(owner, "341");
        var investment = await InvestmentAccountAsync(owner);
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(500m, -1, "CDB CREDITO", StatementLineKind.Yield), new L(-1000m, -1, "APLICACAO CDB", StatementLineKind.Other));
        var view = await ViewAsync(owner, account);
        var inflow = VersionOf(view, lines[0]);
        var outflow = VersionOf(view, lines[1]);

        // Linha de entrada nunca é aplicação.
        (await ProblemAsync(await ApplicationAsync(owner, account, lines[0], inflow, 500m, investment), HttpStatusCode.UnprocessableEntity))
            .GetProperty("detail").GetString().Should().Be("Só uma saída do banco é aplicação financeira.");

        // Destino: conta que não é de aplicação, a própria conta, id que não existe e nem destino nem nome.
        foreach (var wrong in new[] { other, account, Guid.NewGuid() })
        {
            (await ProblemAsync(await ApplicationAsync(owner, account, lines[1], outflow, 1000m, wrong), HttpStatusCode.UnprocessableEntity))
                .GetProperty("errors").TryGetProperty("toAccountId", out _).Should().BeTrue("só conta de aplicação ativa, diferente da origem");
        }

        (await ProblemAsync(await ApplicationAsync(owner, account, lines[1], outflow, 1000m), HttpStatusCode.UnprocessableEntity)).GetProperty("errors").TryGetProperty("toAccountId", out _).Should().BeTrue();

        // Valor diferente da linha, casas decimais e acima do limite.
        foreach (var amount in new[] { 900m, 1000.001m, 79_228_162_514_264_337_593_543_950_335m, 0m })
        {
            (await ProblemAsync(await ApplicationAsync(owner, account, lines[1], outflow, amount, investment), HttpStatusCode.UnprocessableEntity))
                .GetProperty("errors").TryGetProperty("amount", out _).Should().BeTrue(amount.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        (await DbAsync(db => db.FinancialTransactions.CountAsync(t => t.BankAccountId == account || t.BankAccountId == investment))).Should().Be(0);
        (await DbAsync(db => db.BankStatementLines.AsNoTracking().Where(l => l.BankAccountId == account).AllAsync(l => l.Status == StatementLineStatus.Pending))).Should().BeTrue();
    }

    [Fact]
    public async Task Aplicacao_falha_depois_de_criar_a_conta_e_nao_deixa_nada()
    {
        var (_, owner, account) = await AccountAsync();
        // Quem cadastra e paga, mas não aprova: a conta nova tem menos de 30 dias, então a transferência é recusada depois de a conta ser criada.
        var (_, payer, _) = await UserAsync(true, "finance.view", "finance.edit", "finance.pay", "finance.create");
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(-1000m, -1, "APLICACAO CDB", StatementLineKind.Other));
        var view = await ViewAsync(owner, account);
        var name = "Aplicação " + Guid.NewGuid().ToString("N")[..6];

        (await ProblemAsync(await ApplicationAsync(payer, account, lines[0], VersionOf(view, lines[0]), 1000m, newAccountName: name), HttpStatusCode.Forbidden))
            .GetProperty("code").GetString().Should().Be("transfer_to_new_account");
        (await DbAsync(db => db.BankAccounts.IgnoreQueryFilters().CountAsync(a => a.Name == name))).Should().Be(0, "a conta nova é desfeita com a transação");
        (await DbAsync(db => db.BankTransfers.CountAsync(t => t.FromAccountId == account))).Should().Be(0);
        (await DbAsync(db => db.FinancialTransactions.CountAsync(t => t.BankAccountId == account))).Should().Be(0);
        (await DbAsync(db => db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == lines[0]))).Status.Should().Be(StatementLineStatus.Pending);

        // Sem finance.create, nem tenta criar a conta.
        var (_, onlyPay, _) = await UserAsync(true, "finance.view", "finance.edit", "finance.pay");
        (await ProblemAsync(await ApplicationAsync(onlyPay, account, lines[0], VersionOf(view, lines[0]), 1000m, newAccountName: name), HttpStatusCode.Forbidden))
            .GetProperty("code").GetString().Should().Be("forbidden");
    }

    [Fact]
    public async Task Aplicacao_pede_2FA_vai_para_a_revisao_acima_da_alcada_e_nao_sai_da_fila_por_desfazer()
    {
        var (_, owner, account) = await AccountAsync();
        var investment = await InvestmentAccountAsync(owner);
        // Conta de aplicação com mais de 30 dias: quem paga, sem aprovar, pode transferir para ela.
        await DbAsync(db => db.BankAccounts.Where(a => a.Id == investment).ExecuteUpdateAsync(a => a.SetProperty(x => x.CreatedAt, DateTimeOffset.UtcNow.AddDays(-40))));
        var (_, payer, _) = await UserAsync(true, "finance.view", "finance.edit", "finance.pay");
        var (_, noOtp, _) = await UserAsync(false, "finance.view", "finance.edit", "finance.pay");
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(-9000m, -2, "APLICACAO CDB", StatementLineKind.Other, "11222333000181", "Banco Exemplo"), new L(-50m, -2, "APLICACAO CDB 2", StatementLineKind.Other));
        var view = await ViewAsync(owner, account);

        // M6: a aplicação é saída de dinheiro, então pede o 2FA de novo; sem ele nada acontece.
        (await ApplicationAsync(noOtp, account, lines[0], VersionOf(view, lines[0]), 9000m, investment)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await DbAsync(db => db.BankTransfers.CountAsync(t => t.FromAccountId == account))).Should().Be(0);

        // Quem aplica mas não é aprovador deixa a aplicação "a revisar"; o Proprietário é avisado e ela entra na fila.
        var done = await OkAsync(await ApplicationAsync(payer, account, lines[0], VersionOf(view, lines[0]), 9000m, investment));
        done.GetProperty("reviewRequired").GetBoolean().Should().BeTrue();
        var rid = done.GetProperty("reconciliationId").GetGuid();
        (await OkAsync(await owner.GetAsync("/api/v1/finance/reconciliations/to-review"))).EnumerateArray().Select(i => i.GetProperty("reconciliationId").GetGuid()).Should().Contain(rid);

        // M4: desfazer a aplicação ainda não revisada é recusado; revisada, desfaz.
        await ProblemAsync(await UndoAsync(owner, account, rid, await ReconciliationVersionAsync(rid), false), HttpStatusCode.Conflict);
        await OkAsync(await owner.PostAsync($"/api/v1/finance/reconciliations/{rid}/reviewed", null));
        await OkAsync(await UndoAsync(owner, account, rid, await ReconciliationVersionAsync(rid), false));

        // B1: transação em aberto igual, perto da data, pede confirmação.
        await TxAsync(account, -50m, -3, "Já registrado");
        (await ProblemAsync(await ApplicationAsync(owner, account, lines[1], VersionOf(await ViewAsync(owner, account), lines[1]), 50m, investment), HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("possible_duplicate");
        await OkAsync(await ApplicationAsync(owner, account, lines[1], VersionOf(await ViewAsync(owner, account), lines[1]), 50m, investment, confirmDuplicate: true));
    }
}
