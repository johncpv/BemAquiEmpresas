using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// BNK-05a, integração: "Lançar despesa" e "Lançar receita" a partir da linha sem par. Numa transação só: título já pago (ou recebido) na data do extrato, transação e
/// conciliação, sem OP. Acima da alçada de quem lançou marca "a revisar"; a regra "Lembrar" sugere a categoria na próxima linha; desfazer pode estornar tudo junto.
/// </summary>
public partial class ReconciliationTests
{
    private static Task<HttpResponseMessage> LaunchAsync(HttpClient client, Guid account, Guid line, uint version, Guid? category, Guid? party = null, string? partyName = null,
        bool remember = false, string? keyword = null, Guid? costCenter = null) =>
        client.PostAsJsonAsync(Account(account) + $"/reconciliation/lines/{line}/launch", new
        {
            partyId = party, partyName, accountId = category, costCenterId = costCenter, note = (string?)null, rememberRule = remember, ruleKeyword = keyword, backdateReason = (string?)null, lineVersion = version,
        });

    private Task<Guid> ChartAsync(string code) => DbAsync(db => db.Accounts.Where(a => a.Code == code).Select(a => a.Id).SingleAsync());

    private static async Task<Guid> SupplierAsync(HttpClient owner)
    {
        var created = await owner.PostAsJsonAsync("/api/v1/parties", new
        {
            kind = "PJ", document = BillingSlipFixture.NewCnpj(), legalName = "Fornecedor Extrato " + Guid.NewGuid().ToString("N")[..6], tradeName = (string?)null, roles = new[] { "Supplier" },
            billingAddress = new { kind = "Billing", zipCode = "01310100", street = "Avenida Paulista", number = "1000", complement = (string?)null, district = "Bela Vista", city = "São Paulo", ibgeCode = "3550308", state = "SP", isDefault = true },
            mainContact = (object?)null,
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Lancar_despesa_cria_titulo_pago_transacao_e_conciliacao_sem_OP_e_a_retirada_fica_fora_da_DRE()
    {
        var (_, owner, account) = await AccountAsync();
        var supplier = await SupplierAsync(owner);
        var withdrawal = await ChartAsync("5.3");
        var expense = await ChartAsync("3.3");
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(-599.60m, -2, "PIX TTRS SERVICOS", StatementLineKind.Pix, null, "Ttrs Servicos"), new L(-80m, -2, "PIX PAPELARIA", StatementLineKind.Pix));
        var view = await ViewAsync(owner, account);

        var done = await OkAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), withdrawal, supplier));
        done.GetProperty("kind").GetString().Should().Be("Launch");
        done.GetProperty("reviewRequired").GetBoolean().Should().BeFalse("o Proprietário está dentro da alçada");
        var stored = await DbAsync(async db => new
        {
            Payable = await db.Payables.AsNoTracking().SingleAsync(p => p.PartyId == supplier),
            Tx = await db.FinancialTransactions.AsNoTracking().Where(t => t.BankAccountId == account).ToListAsync(),
            Line = await db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == lines[0]),
            Orders = await db.PaymentOrderItems.CountAsync(),
        });
        stored.Payable.Should().Match<Payable>(p => p.Status == PayableStatus.Paid && p.PaidAmount == 599.60m && p.AccountId == withdrawal && p.IssueDate == Today.AddDays(-2));
        stored.Tx.Should().ContainSingle().Which.Should().Match<FinancialTransaction>(t => t.Amount == -599.60m && t.Type == TransactionType.Payment && t.Reconciled && t.StatementLineId == lines[0] && t.PayableId == stored.Payable.Id);
        stored.Line.Status.Should().Be(StatementLineStatus.Reconciled);
        (await DbAsync(db => db.Accounts.AsNoTracking().Where(a => a.Id == withdrawal).Select(a => a.DreGroup).SingleAsync())).Should().Be(DreGroup.OutsideDre, "Retirada de sócios fica fora da DRE");
        (await BalanceOfAsync(owner, account)).Should().Be(-599.60m);

        // A mesma linha não vira dois lançamentos.
        (await ProblemAsync(await LaunchAsync(owner, account, lines[0], stored.Line.Version, expense, supplier), HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("bank_statement_line_not_pending");
        (await DbAsync(db => db.Payables.CountAsync(p => p.PartyId == supplier))).Should().Be(1);

        // Fornecedor novo só com o nome: nasce o cadastro mínimo e o título.
        var name = "Papelaria Nova " + Guid.NewGuid().ToString("N")[..6];
        await OkAsync(await LaunchAsync(owner, account, lines[1], VersionOf(view, lines[1]), expense, partyName: name));
        var created = await DbAsync(db => db.Payables.AsNoTracking().SingleAsync(p => p.AccountId == expense && p.Amount == 80m && p.IssueDate == Today.AddDays(-2)));
        created.Status.Should().Be(PayableStatus.Paid);
    }

    [Fact]
    public async Task Lancar_receita_cria_titulo_recebido_transacao_e_conciliacao()
    {
        var (_, owner, account) = await AccountAsync();
        var (customer, _) = await CustomerAsync(owner);
        var revenue = await ChartAsync("1.4");
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(1000m, -1, "PIX RECEBIDO ACME", StatementLineKind.Pix));
        var view = await ViewAsync(owner, account);

        var done = await OkAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), revenue, customer));
        done.GetProperty("kind").GetString().Should().Be("Launch");
        var stored = await DbAsync(async db => new
        {
            Receivable = await db.Receivables.AsNoTracking().SingleAsync(r => r.PartyId == customer),
            Tx = await db.FinancialTransactions.AsNoTracking().Where(t => t.BankAccountId == account).ToListAsync(),
        });
        stored.Receivable.Status.Should().Be(ReceivableStatus.Paid);
        stored.Tx.Should().ContainSingle().Which.Should().Match<FinancialTransaction>(t => t.Amount == 1000m && t.Reconciled && t.StatementLineId == lines[0] && t.ReceivableId == stored.Receivable.Id);
        (await BalanceOfAsync(owner, account)).Should().Be(1000m);

        // Despesa não aceita conta de receita, e receita não aceita conta de despesa.
        var expenseLines = await LinesAsync(account, StatementSource.Api, null, new L(-10m, -1, "PIX X"), new L(10m, -1, "PIX Y"));
        view = await ViewAsync(owner, account);
        await ProblemAsync(await LaunchAsync(owner, account, expenseLines[0], VersionOf(view, expenseLines[0]), revenue, customer), HttpStatusCode.UnprocessableEntity);
        await ProblemAsync(await LaunchAsync(owner, account, expenseLines[1], VersionOf(view, expenseLines[1]), await ChartAsync("3.3"), customer), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Lancar_falha_no_meio_nao_deixa_fornecedor_titulo_nem_transacao()
    {
        var (_, owner, account) = await AccountAsync();
        var revenue = await ChartAsync("1.4");
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(-50m, -1, "PIX FALHA"));
        var view = await ViewAsync(owner, account);
        var name = "Fornecedor Falha " + Guid.NewGuid().ToString("N")[..6];

        // O fornecedor novo é criado antes; a conta de receita derruba o título: nada fica.
        await ProblemAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), revenue, partyName: name), HttpStatusCode.UnprocessableEntity);
        (await DbAsync(db => db.Parties.IgnoreQueryFilters().CountAsync(p => p.LegalName == name))).Should().Be(0, "o fornecedor novo é desfeito com a transação");
        (await DbAsync(db => db.FinancialTransactions.CountAsync(t => t.BankAccountId == account))).Should().Be(0);
        (await DbAsync(db => db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == lines[0]))).Status.Should().Be(StatementLineStatus.Pending);
    }

    [Fact]
    public async Task Lancar_pede_permissao_valida_ids_de_outros_e_marca_a_revisar_acima_da_alcada()
    {
        var (_, owner, account) = await AccountAsync();
        var other = await BankIntegrationFixture.BankAccountAsync(owner, "341");
        var supplier = await SupplierAsync(owner);
        var expense = await ChartAsync("3.3");
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(-300m, -1, "PIX A"), new L(-40m, -1, "PIX B"), new L(-60m, -1, "PIX C"));
        var otherLine = (await LinesAsync(other, StatementSource.Api, null, new L(-20m, -1, "PIX OUTRA CONTA")))[0];
        var view = await ViewAsync(owner, account);
        var (_, editor, _) = await UserAsync(true, "finance.view", "finance.edit");
        var (payerId, payer, _) = await UserAsync(true, "finance.view", "finance.pay");

        // Sem finance.pay: 403. IDOR: linha de outra conta é 404; categoria, fornecedor e centro de custo que não existem são 422.
        await ProblemAsync(await LaunchAsync(editor, account, lines[0], VersionOf(view, lines[0]), expense, supplier), HttpStatusCode.Forbidden);
        await ProblemAsync(await LaunchAsync(owner, account, otherLine, 1, expense, supplier), HttpStatusCode.NotFound);
        await ProblemAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), Guid.NewGuid(), supplier), HttpStatusCode.UnprocessableEntity);
        await ProblemAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), expense, Guid.NewGuid()), HttpStatusCode.UnprocessableEntity);
        await ProblemAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), expense, supplier, costCenter: Guid.NewGuid()), HttpStatusCode.UnprocessableEntity);
        (await DbAsync(db => db.Payables.CountAsync(p => p.PartyId == supplier))).Should().Be(0);

        // Cadastrar fornecedor novo exige parties.create.
        await ProblemAsync(await LaunchAsync(payer, account, lines[0], VersionOf(view, lines[0]), expense, partyName: "Novo Sem Permissao"), HttpStatusCode.Forbidden);

        // Quem paga mas não aprova lança mesmo assim e o lançamento fica "a revisar" para o aprovador, que é avisado.
        var done = await OkAsync(await LaunchAsync(payer, account, lines[0], VersionOf(view, lines[0]), expense, supplier));
        done.GetProperty("reviewRequired").GetBoolean().Should().BeTrue();
        var rid = done.GetProperty("reconciliationId").GetGuid();
        (await DbAsync(db => db.Notifications.AsNoTracking().CountAsync(n => n.Type == "finance.reconciliation" && n.Title.Contains("acima da alçada")))).Should().BeGreaterThan(0);
        var queue = await OkAsync(await owner.GetAsync("/api/v1/finance/reconciliations/to-review"));
        queue.EnumerateArray().Select(i => i.GetProperty("reconciliationId").GetGuid()).Should().Contain(rid);
        await ProblemAsync(await payer.GetAsync("/api/v1/finance/reconciliations/to-review"), HttpStatusCode.Forbidden);
        await OkAsync(await owner.PostAsync($"/api/v1/finance/reconciliations/{rid}/reviewed", null));
        (await OkAsync(await owner.GetAsync("/api/v1/finance/reconciliations/to-review"))).EnumerateArray().Select(i => i.GetProperty("reconciliationId").GetGuid()).Should().NotContain(rid);
        await ProblemAsync(await owner.PostAsync($"/api/v1/finance/reconciliations/{rid}/reviewed", null), HttpStatusCode.Conflict);
        payerId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Lembrar_guarda_a_regra_e_a_proxima_linha_ja_vem_com_a_categoria()
    {
        var (_, owner, account) = await AccountAsync();
        var supplier = await SupplierAsync(owner);
        var withdrawal = await ChartAsync("5.3");
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(-599.60m, -3, "PIX TTRS SERVICOS", StatementLineKind.Pix, null, "Ttrs Servicos"));
        var view = await ViewAsync(owner, account);
        await OkAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), withdrawal, supplier, remember: true, keyword: "TTRS"));

        var next = await LinesAsync(account, StatementSource.Api, null, new L(-120m, -1, "PIX TTRS SERVICOS", StatementLineKind.Pix));
        view = await ViewAsync(owner, account);
        Unpaired(view, next[0]).GetProperty("launchAccountId").GetGuid().Should().Be(withdrawal, "a regra Lembrar sugere a categoria");

        // Lembrar de novo com outra categoria atualiza a mesma regra, sem duplicar.
        var expense = await ChartAsync("3.3");
        await OkAsync(await LaunchAsync(owner, account, next[0], VersionOf(view, next[0]), expense, supplier, remember: true, keyword: "ttrs"));
        (await DbAsync(db => db.BankStatementRules.Where(r => r.EntryKind == BankEntryKind.OtherOut).Select(r => r.Keyword).ToListAsync())).Count(k => string.Equals(k, "ttrs", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
    }

    [Fact]
    public async Task Desfazer_um_lancamento_do_extrato_pode_estornar_o_titulo_e_a_transacao_juntos()
    {
        var (_, owner, account) = await AccountAsync();
        var supplier = await SupplierAsync(owner);
        var (customer, _) = await CustomerAsync(owner);
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(-200m, -2, "PIX DESFAZER"), new L(300m, -2, "PIX RECEBER"));
        var view = await ViewAsync(owner, account);
        var out1 = await OkAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), await ChartAsync("3.3"), supplier));
        var in1 = await OkAsync(await LaunchAsync(owner, account, lines[1], VersionOf(view, lines[1]), await ChartAsync("1.4"), customer));

        foreach (var launched in new[] { out1, in1 })
        {
            var rid = launched.GetProperty("reconciliationId").GetGuid();
            var version = await DbAsync(db => db.BankReconciliations.AsNoTracking().Where(r => r.Id == rid).Select(r => r.Version).SingleAsync());
            await OkAsync(await owner.PostAsJsonAsync(Account(account) + $"/reconciliations/{rid}/undo", new { reason = "Lançado errado", version, reverseLaunch = true }));
        }

        var after = await DbAsync(async db => new
        {
            Payable = await db.Payables.AsNoTracking().SingleAsync(p => p.PartyId == supplier),
            Receivable = await db.Receivables.AsNoTracking().SingleAsync(r => r.PartyId == customer),
            Lines = await db.BankStatementLines.AsNoTracking().Where(l => lines.Contains(l.Id)).ToListAsync(),
        });
        after.Payable.Status.Should().Be(PayableStatus.Cancelled);
        after.Receivable.Status.Should().Be(ReceivableStatus.Cancelled);
        after.Lines.Should().OnlyContain(l => l.Status == StatementLineStatus.Pending);
        (await BalanceOfAsync(owner, account)).Should().Be(0m, "as transações inversas zeram a conta");
    }
}
