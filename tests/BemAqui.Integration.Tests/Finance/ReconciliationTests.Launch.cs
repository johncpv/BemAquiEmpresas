using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static BemAqui.Integration.Tests.Finance.BankIntegrationFixture;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// BNK-05a, integração: "Lançar despesa" e "Lançar receita" a partir da linha sem par. Numa transação só: título já pago (ou recebido) na data do extrato, transação e
/// conciliação, sem OP. Acima da alçada de quem lançou marca "a revisar"; a regra "Lembrar" sugere a categoria na próxima linha; desfazer pode estornar tudo junto.
/// </summary>
public partial class ReconciliationTests
{
    private static Task<HttpResponseMessage> LaunchAsync(HttpClient client, Guid account, Guid line, uint version, Guid? category, Guid? party = null, string? partyName = null,
        bool remember = false, string? keyword = null, Guid? costCenter = null, bool confirm = false) =>
        client.PostAsJsonAsync(Account(account) + $"/reconciliation/lines/{line}/launch", new
        {
            partyId = party, partyName, accountId = category, costCenterId = costCenter, note = (string?)null, rememberRule = remember, ruleKeyword = keyword, backdateReason = (string?)null, lineVersion = version, confirmDuplicate = confirm,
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
        done.GetProperty("reviewRequired").GetBoolean().Should().BeTrue("Retirada de sócios, fora da DRE, sempre espera a revisão (B4)");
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

        // Quem não vê a contraparte inteira (sem finance.edit) precisa escolher o terceiro (M5).
        await ProblemAsync(await LaunchAsync(payer, account, lines[0], VersionOf(view, lines[0]), expense), HttpStatusCode.UnprocessableEntity);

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
        await OkAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), withdrawal, supplier, remember: true, keyword: "TTRS SERVICOS"));

        var next = await LinesAsync(account, StatementSource.Api, null, new L(-120m, -1, "PIX TTRS SERVICOS", StatementLineKind.Pix));
        view = await ViewAsync(owner, account);
        Unpaired(view, next[0]).GetProperty("launchAccountId").GetGuid().Should().Be(withdrawal, "a regra Lembrar sugere a categoria");

        // Lembrar de novo com outra categoria atualiza a mesma regra, sem duplicar.
        var expense = await ChartAsync("3.3");
        await OkAsync(await LaunchAsync(owner, account, next[0], VersionOf(view, next[0]), expense, supplier, remember: true, keyword: "ttrs servicos"));
        (await DbAsync(db => db.BankStatementRules.Where(r => r.EntryKind == BankEntryKind.OtherOut).Select(r => r.Keyword).ToListAsync())).Count(k => string.Equals(k, "ttrs servicos", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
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
    private Task<int> SetOwnerModeAsync(SelfApprovalMode mode) => DbAsync(async db =>
    {
        var parameter = await db.FinanceParameters.SingleOrDefaultAsync(p => p.Key == FinanceParametersService.OwnerCanApproveOwn);
        if (parameter is null)
        {
            db.FinanceParameters.Add(new FinanceParameter { Key = FinanceParametersService.OwnerCanApproveOwn, Value = (int)mode, UpdatedAt = DateTimeOffset.UtcNow });
        }
        else
        {
            parameter.Value = (int)mode;
        }

        return await db.SaveChangesAsync();
    });

    /// <summary>Limita a faixa padrão de alçada ao valor dado (e devolve o teto de antes, para restaurar).</summary>
    private Task<decimal?> CapApprovalRuleAsync(decimal? max) => DbAsync(async db =>
    {
        var rule = await db.ApprovalRules.SingleAsync(r => r.SeedKey == ApprovalRule.DefaultSeedKey && r.DocumentType == ApprovalRule.PaymentOrder);
        var before = rule.MaxAmount;
        rule.MaxAmount = max;
        await db.SaveChangesAsync();
        return before;
    });

    private static Task<HttpResponseMessage> UndoAsync(HttpClient client, Guid account, Guid reconciliation, uint version, bool reverse, string reason = "Lançado errado") =>
        client.PostAsJsonAsync(Account(account) + $"/reconciliations/{reconciliation}/undo", new { reason, version, reverseLaunch = reverse });

    private Task<uint> ReconciliationVersionAsync(Guid id) => DbAsync(db => db.BankReconciliations.AsNoTracking().Where(r => r.Id == id).Select(r => r.Version).SingleAsync());

    [Fact]
    public async Task Desfazer_e_estornar_e_tudo_ou_nada_pede_aprovador_e_2FA()
    {
        var (_, owner, account) = await AccountAsync();
        var (customer, _) = await CustomerAsync(owner);
        var supplier = await SupplierAsync(owner);
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(5000m, -2, "PIX RECEBER"), new L(-700m, -2, "PIX PAGAR"));
        var view = await ViewAsync(owner, account);
        var received = await OkAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), await ChartAsync("1.4"), customer));
        var paid = await OkAsync(await LaunchAsync(owner, account, lines[1], VersionOf(view, lines[1]), await ChartAsync("3.3"), supplier));
        var (_, editor, _) = await UserAsync(true, "finance.view", "finance.edit");
        var (_, approverNoOtp, _) = await UserAsync(false, "finance.view", "finance.edit", "finance.approve");

        foreach (var launched in new[] { received, paid })
        {
            var rid = launched.GetProperty("reconciliationId").GetGuid();
            var version = await ReconciliationVersionAsync(rid);

            // Sem finance.approve: 403 e nada muda (A1/M1). Sem o 2FA de novo: também recusa.
            (await ProblemAsync(await UndoAsync(editor, account, rid, version, true), HttpStatusCode.Forbidden)).GetProperty("code").GetString().Should().Be("reverse_requires_approval");
            (await UndoAsync(approverNoOtp, account, rid, version, true)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var unchanged = await DbAsync(async db => new
            {
                Reconciliation = await db.BankReconciliations.AsNoTracking().SingleAsync(r => r.Id == rid),
                Receivable = await db.Receivables.AsNoTracking().CountAsync(r => r.PartyId == customer && r.Status == ReceivableStatus.Paid),
                Payable = await db.Payables.AsNoTracking().CountAsync(p => p.PartyId == supplier && p.Status == PayableStatus.Paid),
                Lines = await db.BankStatementLines.AsNoTracking().CountAsync(l => lines.Contains(l.Id) && l.Status == StatementLineStatus.Reconciled),
                Reversals = await db.FinancialTransactions.CountAsync(t => t.BankAccountId == account && t.ReversesTransactionId != null),
            });
            unchanged.Reconciliation.UndoneAt.Should().BeNull();
            unchanged.Receivable.Should().Be(1);
            unchanged.Payable.Should().Be(1);
            unchanged.Lines.Should().Be(2);
            unchanged.Reversals.Should().Be(0, "a recusa não deixa estorno gravado pela metade");
        }

        // O Proprietário (aprova, com 2FA) desfaz e estorna; o Proprietário é avisado do estorno do pagamento.
        foreach (var launched in new[] { received, paid })
        {
            var rid = launched.GetProperty("reconciliationId").GetGuid();
            await OkAsync(await UndoAsync(owner, account, rid, await ReconciliationVersionAsync(rid), true));
        }

        (await DbAsync(db => db.Notifications.AsNoTracking().CountAsync(n => n.Type == "finance.payable" && n.Title.Contains("lançado a partir do extrato foi estornado")))).Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Alcada_soma_os_pix_do_mesmo_destino_em_30_dias_e_o_terceiro_vai_para_a_revisao()
    {
        var (_, owner, account) = await AccountAsync();
        var supplier = await SupplierAsync(owner);
        var expense = await ChartAsync("3.3");
        var lines = await LinesAsync(account, StatementSource.Api, null,
            new L(-4900m, -3, "PIX TTRS 1", StatementLineKind.Pix, "11222333000181", "Ttrs Servicos"), new L(-4900m, -2, "PIX TTRS 2", StatementLineKind.Pix, "11222333000181", "Ttrs Servicos"),
            new L(-4900m, -1, "PIX TTRS 3", StatementLineKind.Pix, "11222333000181", "Ttrs Servicos"));
        var view = await ViewAsync(owner, account);
        var before = await CapApprovalRuleAsync(10_000m);
        try
        {
            var first = await OkAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), expense, supplier));
            var second = await OkAsync(await LaunchAsync(owner, account, lines[1], VersionOf(view, lines[1]), expense, supplier));
            var third = await OkAsync(await LaunchAsync(owner, account, lines[2], VersionOf(view, lines[2]), expense, supplier));
            first.GetProperty("reviewRequired").GetBoolean().Should().BeFalse();
            second.GetProperty("reviewRequired").GetBoolean().Should().BeFalse("9.800 ainda cabe na faixa de 10 mil");
            third.GetProperty("reviewRequired").GetBoolean().Should().BeTrue("14.700 em 30 dias para o mesmo destino passa da alçada: fracionamento");
        }
        finally
        {
            await CapApprovalRuleAsync(before);
        }
    }

    [Fact]
    public async Task Quem_lancou_nao_revisa_o_proprio_lancamento_e_a_fila_nao_sai_por_desfazer_sem_estorno()
    {
        var (_, owner, account) = await AccountAsync();
        var (_, otherOwner, _) = await fixture.ActorAsync(fixture.Tenancy.TenantA, HostA, owner: true, recentTwoFactor: true);
        var supplier = await SupplierAsync(owner);
        var withdrawal = await ChartAsync("5.3");
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(-599.60m, -2, "PIX TTRS SERVICOS"), new L(-80m, -2, "PIX OUTRO"));
        var view = await ViewAsync(owner, account);
        await SetOwnerModeAsync(SelfApprovalMode.Never);
        try
        {
            // Retirada de sócios (fora da DRE) sempre vai para a revisão (B4).
            var done = await OkAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), withdrawal, supplier));
            done.GetProperty("reviewRequired").GetBoolean().Should().BeTrue();
            var rid = done.GetProperty("reconciliationId").GetGuid();

            // M4: desfazer SEM estornar não tira da fila; com estorno, sim.
            var version = await ReconciliationVersionAsync(rid);
            (await ProblemAsync(await UndoAsync(owner, account, rid, version, false), HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("review_pending");

            // M3: com vários Proprietários e o modo Nunca, quem lançou não marca "Revisado"; outro aprovador marca.
            (await ProblemAsync(await owner.PostAsync($"/api/v1/finance/reconciliations/{rid}/reviewed", null), HttpStatusCode.Forbidden)).GetProperty("code").GetString().Should().Be("review_by_author");
            await OkAsync(await otherOwner.PostAsync($"/api/v1/finance/reconciliations/{rid}/reviewed", null));

            // Revisado, o desfazer sem estorno volta a valer.
            await OkAsync(await UndoAsync(owner, account, rid, await ReconciliationVersionAsync(rid), false));

            // O Proprietário único (ou o modo que permite) revisa o próprio: aqui, com o modo Qualquer aprovador.
            await SetOwnerModeAsync(SelfApprovalMode.AnyApprover);
            view = await ViewAsync(owner, account);
            var again = await OkAsync(await LaunchAsync(owner, account, lines[1], VersionOf(view, lines[1]), withdrawal, supplier));
            await OkAsync(await owner.PostAsync($"/api/v1/finance/reconciliations/{again.GetProperty("reconciliationId").GetGuid()}/reviewed", null));
        }
        finally
        {
            await SetOwnerModeAsync(SelfApprovalMode.AnyApprover);
        }
    }

    [Fact]
    public async Task Quem_ve_a_contraparte_mascarada_nunca_cadastra_com_o_nome_real_do_extrato()
    {
        var (_, owner, account) = await AccountAsync();
        var expense = await ChartAsync("3.3");
        var (_, masked, _) = await UserAsync(true, "finance.view", "finance.pay", "parties.create");
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(-30m, -1, "PIX MASC 1", StatementLineKind.Pix, "11222333000181", "Mascarada Fulana Ltda"), new L(-31m, -1, "PIX MASC 2", StatementLineKind.Pix, "11222333000181", "Mascarada Fulana Ltda"));
        var view = await ViewAsync(owner, account);

        // Sem partyId nem nome digitado: 422, e nenhum cadastro com o nome do extrato.
        await ProblemAsync(await LaunchAsync(masked, account, lines[0], VersionOf(view, lines[0]), expense), HttpStatusCode.UnprocessableEntity);
        (await DbAsync(db => db.Parties.IgnoreQueryFilters().CountAsync(p => p.LegalName == "Mascarada Fulana Ltda"))).Should().Be(0);

        // Digitando o nome, vale o digitado (nunca o do extrato).
        await OkAsync(await LaunchAsync(masked, account, lines[1], VersionOf(view, lines[1]), expense, partyName: "Digitado Pelo Usuario"));
        (await DbAsync(db => db.Parties.IgnoreQueryFilters().CountAsync(p => p.LegalName == "Digitado Pelo Usuario"))).Should().Be(1);
        (await DbAsync(db => db.Parties.IgnoreQueryFilters().CountAsync(p => p.LegalName == "Mascarada Fulana Ltda"))).Should().Be(0);
    }

    [Fact]
    public async Task Lancar_recusa_transacao_aberta_igual_ate_confirmar_e_a_regra_Lembrar_exige_palavra_e_nao_reativa()
    {
        var (_, owner, account) = await AccountAsync();
        var supplier = await SupplierAsync(owner);
        var expense = await ChartAsync("3.3");
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(-91.37m, -2, "PIX DUPLICADO"), new L(-12m, -1, "PIX REGRA CURTA", StatementLineKind.Pix, null, "Regra Longa Ltda"));
        var view = await ViewAsync(owner, account);
        await TxAsync(account, -91.37m, -3, "Pagamento já registrado");

        // B1: já existe a transação de mesmo valor a menos de 3 dias: 409 com a opção de confirmar.
        (await ProblemAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), expense, supplier), HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("possible_duplicate");
        (await DbAsync(db => db.Payables.CountAsync(p => p.PartyId == supplier))).Should().Be(0);
        await OkAsync(await LaunchAsync(owner, account, lines[0], VersionOf(view, lines[0]), expense, supplier, confirm: true));

        // B3: palavra com menos de 5 caracteres não vira regra; regra desativada não é reativada.
        await ProblemAsync(await LaunchAsync(owner, account, lines[1], VersionOf(view, lines[1]), expense, supplier, remember: true, keyword: "abc"), HttpStatusCode.UnprocessableEntity);
        var ruleId = await DbAsync(async db =>
        {
            var rule = new BankStatementRule { Keyword = "regra longa", LineKind = null, EntryKind = BankEntryKind.OtherOut, AccountId = await db.Accounts.Where(a => a.Code == "5.3").Select(a => a.Id).SingleAsync(), IsActive = false, CreatedAt = DateTimeOffset.UtcNow };
            db.BankStatementRules.Add(rule);
            await db.SaveChangesAsync();
            return rule.Id;
        });
        await OkAsync(await LaunchAsync(owner, account, lines[1], VersionOf(view, lines[1]), expense, supplier, remember: true, keyword: "REGRA LONGA"));
        var stored = await DbAsync(db => db.BankStatementRules.AsNoTracking().SingleAsync(r => r.Id == ruleId));
        stored.IsActive.Should().BeFalse("a regra desativada fica como está");
        stored.AccountId.Should().NotBe(expense);
    }

    [Fact]
    public async Task Duas_requisicoes_na_mesma_linha_geram_um_lancamento_e_um_409()
    {
        var (_, owner, account) = await AccountAsync();
        var (_, owner2, _) = await fixture.ActorAsync(fixture.Tenancy.TenantA, HostA, owner: true, recentTwoFactor: true);
        var supplier = await SupplierAsync(owner);
        var expense = await ChartAsync("3.3");
        var lines = await LinesAsync(account, StatementSource.Api, null, new L(-77.77m, -1, "PIX CORRIDA"));
        var view = await ViewAsync(owner, account);
        var version = VersionOf(view, lines[0]);

        var both = await Task.WhenAll(LaunchAsync(owner, account, lines[0], version, expense, supplier), LaunchAsync(owner2, account, lines[0], version, expense, supplier));
        both.Select(r => r.StatusCode).OrderBy(c => c).Should().Equal(HttpStatusCode.OK, HttpStatusCode.Conflict);
        (await DbAsync(db => db.Payables.CountAsync(p => p.PartyId == supplier))).Should().Be(1);
        (await DbAsync(db => db.FinancialTransactions.CountAsync(t => t.BankAccountId == account && t.ReversesTransactionId == null))).Should().Be(1);
        (await BalanceOfAsync(owner, account)).Should().Be(-77.77m);
    }
}
