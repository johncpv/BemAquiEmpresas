using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Finance.Application;
using BemAqui.Finance.Application.Reconciliation;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static BemAqui.Integration.Tests.Finance.BankIntegrationFixture;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// FIN-10b, integração: quem importou o OFX confirma a conciliação dele conforme o modo (CA 4 a 6), só no par exato e único até o valor
/// máximo e nunca criando lançamento ou baixa (CA 7), com selo por par no lote (CA 8), selo e histórico e aviso (CA 9) e desfazer (CA 10).
/// </summary>
public partial class ReconciliationTests
{
    /// <summary>Grava o modo e o valor máximo direto no banco (como um Proprietário que já ligou), sem passar pela troca com código.</summary>
    private Task<int> SelfConfirmAsync(SelfApprovalMode mode, decimal cap = 1000m, decimal dailyCap = 5000m) => DbAsync(async db =>
    {
        foreach (var (key, value) in new[]
        {
            (FinanceParametersService.ReconciliationSelfConfirm, (decimal)(int)mode), (FinanceParametersService.ReconciliationSelfConfirmCap, cap),
            (FinanceParametersService.ReconciliationSelfConfirmDailyCap, dailyCap),
        })
        {
            var parameter = await db.FinanceParameters.SingleOrDefaultAsync(p => p.Key == key);
            if (parameter is null)
            {
                db.FinanceParameters.Add(new FinanceParameter { Key = key, Value = value, UpdatedAt = DateTimeOffset.UtcNow });
            }
            else
            {
                parameter.Value = value;
            }
        }

        return await db.SaveChangesAsync();
    });

    private static string? Detail(JsonElement problem) => problem.GetProperty("detail").GetString();

    /// <summary>
    /// Transação com origem conhecida (achado M2): a entrada vem de um título e a saída de um lançamento sem OP; <paramref name="createdBy"/>
    /// é quem a lançou, <paramref name="entryBy"/> quem fez o lançamento sem OP e <paramref name="reverses"/>, a transação estornada.
    /// </summary>
    private Task<Guid> OriginTxAsync(Guid account, decimal amount, int day, Guid? createdBy = null, Guid? entryBy = null, Guid? reverses = null) => DbAsync(async db =>
    {
        Guid? entryId = null;
        if (amount < 0)
        {
            var entry = new BankEntry
            {
                BankAccountId = account, Kind = BankEntryKind.BankFee, Date = Today.AddDays(day), Amount = -amount, AccountId = Guid.NewGuid(), Reason = "Tarifa",
                CreatedAt = DateTimeOffset.UtcNow, CreatedBy = entryBy,
            };
            db.BankEntries.Add(entry);
            entryId = entry.Id;
        }

        var tx = new FinancialTransaction
        {
            BankAccountId = account, Date = Today.AddDays(day), Amount = amount, Type = amount > 0 ? TransactionType.Receipt : TransactionType.Payment, Description = "Movimento com origem",
            ReceivableId = amount > 0 ? Guid.NewGuid() : null, BankEntryId = entryId, ReversesTransactionId = reverses, CreatedAt = DateTimeOffset.UtcNow, CreatedBy = createdBy,
        };
        db.FinancialTransactions.Add(tx);
        await db.SaveChangesAsync();
        return tx.Id;
    });

    [Fact]
    public async Task Autoconfirmacao_segue_o_modo_os_limites_grava_o_selo_avisa_e_desfaz()
    {
        var (ownerId, owner, account) = await AccountAsync();
        var (approverId, approver, _) = await UserAsync(true, "finance.view", "finance.edit", "finance.approve", "finance.pay");
        await fixture.ActorAsync(fixture.Tenancy.TenantA, HostA, owner: true, recentTwoFactor: false); // outro Proprietário, para o aviso
        var (editorId, editor, _) = await UserAsync(false, "finance.view", "finance.edit", "finance.pay");
        var mine = await LinesAsync(account, StatementSource.Ofx, ownerId, new L(701m, -10));
        var approverLines = await LinesAsync(account, StatementSource.Ofx, approverId,
            new L(52m, -9), new L(1500m, -8), new L(300m, -7), new L(-120m, -6, "PAGTO", StatementLineKind.Boleto), new L(200m, -5), new L(-9.90m, -4, "TARIFA", StatementLineKind.Fee));
        var editorLines = await LinesAsync(account, StatementSource.Ofx, editorId, new L(33m, -3));
        var ownerTx = await OriginTxAsync(account, 701m, -10);
        var approverTx = await OriginTxAsync(account, 52m, -9);
        var bigTx = await TxAsync(account, 1500m, -8);
        var twin1 = await TxAsync(account, 300m, -7);
        await TxAsync(account, 300m, -7);
        var outflowTx = await TxAsync(account, -120m, -6);
        var half1 = await TxAsync(account, 100m, -5);
        var half2 = await TxAsync(account, 100m, -5);
        var editorTx = await OriginTxAsync(account, 33m, -3);
        try
        {
            // CA 4: "Nunca" (padrão) — como hoje.
            await SelfConfirmAsync(SelfApprovalMode.Never);
            var view = await ViewAsync(owner, account);
            PairOf(view, mine[0]).GetProperty("selfConfirm").GetBoolean().Should().BeFalse();
            view.GetProperty("selfConfirmMode").GetString().Should().Be("Never");
            var never = await ProblemAsync(await ReconcileAsync(owner, account, view, [mine[0]], [ownerTx], accepted: true), HttpStatusCode.Forbidden);
            never.GetProperty("code").GetString().Should().Be(ReconciliationService.SegregationCode);
            Detail(never).Should().Be(ReconciliationService.SegregationMessage);

            // CA 5: "Só o Proprietário" — o Proprietário confirma o próprio, com o selo e o modo; quem não é, não.
            await SelfConfirmAsync(SelfApprovalMode.OwnerOnly);
            view = await ViewAsync(owner, account);
            PairOf(view, mine[0]).GetProperty("selfConfirm").GetBoolean().Should().BeTrue();
            var done = await OkAsync(await ReconcileAsync(owner, account, view, [mine[0]], [ownerTx], accepted: true));
            var rid = done.GetProperty("reconciliationId").GetGuid();
            var stored = await DbAsync(db => db.BankReconciliations.AsNoTracking().SingleAsync(r => r.Id == rid));
            (stored.SelfConfirmed, stored.SelfConfirmMode).Should().Be((true, SelfApprovalMode.OwnerOnly));
            var approverView = await ViewAsync(approver, account);
            Detail(await ProblemAsync(await ReconcileAsync(approver, account, approverView, [approverLines[0]], [approverTx], accepted: true), HttpStatusCode.Forbidden))
                .Should().Be(SelfConfirmRules.OwnerOnlyMessage);

            // CA 9: selo na tela e no histórico; os outros Proprietários são avisados, quem confirmou não.
            view = await ViewAsync(owner, account);
            view.GetProperty("done").EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == rid).GetProperty("selfConfirmed").GetBoolean().Should().BeTrue();
            var history = await OkAsync(await owner.GetAsync(Account(account) + $"/reconciliation/lines/{mine[0]}/history"));
            history.GetProperty("entries")[0].GetProperty("selfConfirmed").GetBoolean().Should().BeTrue();
            var link = ReconciliationService.Link(account);
            (await DbAsync(db => db.Notifications.CountAsync(n => n.Link == link && n.UserId != ownerId && n.Title.EndsWith("confirmou 1 conciliação do extrato que importou.")))).Should().BeGreaterThan(0);
            (await DbAsync(db => db.Notifications.CountAsync(n => n.Link == link && n.UserId == ownerId && n.Title.Contains("do extrato que importou")))).Should().Be(0);

            // CA 10: desfazer é o de sempre; o histórico mantém o selo e a linha volta a pendente.
            var version = view.GetProperty("done").EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == rid).GetProperty("version").GetUInt32();
            await OkAsync(await editor.PostAsJsonAsync(Account(account) + $"/reconciliations/{rid}/undo", new { reason = "Conferir de novo", version }));
            history = await OkAsync(await owner.GetAsync(Account(account) + $"/reconciliation/lines/{mine[0]}/history"));
            history.GetProperty("entries")[0].GetProperty("selfConfirmed").GetBoolean().Should().BeTrue();
            history.GetProperty("entries")[0].GetProperty("undoReason").GetString().Should().Be("Conferir de novo");
            (await DbAsync(db => db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == mine[0]))).Status.Should().Be(StatementLineStatus.Pending);

            // Achado M1: depois de desfeita, a linha só é confirmada por outra pessoa (a tela já mostra o motivo).
            view = await ViewAsync(owner, account);
            PairOf(view, mine[0]).GetProperty("selfConfirm").GetBoolean().Should().BeFalse();
            PairOf(view, mine[0]).GetProperty("line").GetProperty("blockedReason").GetString().Should().Be(SelfConfirmRules.UndoneMessage);
            Detail(await ProblemAsync(await ReconcileAsync(owner, account, view, [mine[0]], [ownerTx], accepted: true), HttpStatusCode.Forbidden))
                .Should().Be(SelfConfirmRules.UndoneMessage);
            var other = await ViewAsync(approver, account);
            await OkAsync(await ReconcileAsync(approver, account, other, [mine[0]], [ownerTx], accepted: true));

            // CA 6: "Qualquer aprovador" — com finance.approve confirma; sem, não.
            await SelfConfirmAsync(SelfApprovalMode.AnyApprover);
            approverView = await ViewAsync(approver, account);
            var any = await OkAsync(await ReconcileAsync(approver, account, approverView, [approverLines[0]], [approverTx], accepted: true));
            (await DbAsync(db => db.BankReconciliations.AsNoTracking().SingleAsync(r => r.Id == any.GetProperty("reconciliationId").GetGuid())))
                .SelfConfirmMode.Should().Be(SelfApprovalMode.AnyApprover);
            var editorView = await ViewAsync(editor, account);
            PairOf(editorView, editorLines[0]).GetProperty("line").GetProperty("blockedReason").GetString().Should().Be(SelfConfirmRules.ApproveMessage);
            Detail(await ProblemAsync(await ReconcileAsync(editor, account, editorView, [editorLines[0]], [editorTx], accepted: true), HttpStatusCode.Forbidden))
                .Should().Be(SelfConfirmRules.ApproveMessage);

            // CA 7: fraude de extrato — acima do máximo, par não exato/único, saída sem origem, 1×N e os caminhos que criam.
            approverView = await ViewAsync(approver, account);
            Detail(await ProblemAsync(await ReconcileAsync(approver, account, approverView, [approverLines[1]], [bigTx], accepted: true), HttpStatusCode.Forbidden))
                .Should().StartWith("Acima de");
            Detail(await ProblemAsync(await ReconcileAsync(approver, account, approverView, [approverLines[2]], [twin1]), HttpStatusCode.Forbidden))
                .Should().Be(SelfConfirmRules.ExactMessage);
            Detail(await ProblemAsync(await ReconcileAsync(approver, account, approverView, [approverLines[3]], [outflowTx], accepted: true), HttpStatusCode.Forbidden))
                .Should().Be(SelfConfirmRules.OutflowMessage);
            Detail(await ProblemAsync(await ReconcileAsync(approver, account, approverView, [approverLines[4]], [half1, half2]), HttpStatusCode.Forbidden))
                .Should().Be(SelfConfirmRules.OnePairMessage);
            var feeVersion = AllLines(approverView).Single(l => l.GetProperty("id").GetGuid() == approverLines[5]).GetProperty("version").GetUInt32();
            var entry = await ProblemAsync(await approver.PostAsJsonAsync(Account(account) + $"/reconciliation/lines/{approverLines[5]}/bank-entry",
                new { kind = "BankFee", reason = "Tarifa", lineVersion = feeVersion }), HttpStatusCode.Forbidden);
            Detail(entry).Should().Be(SelfConfirmRules.CreateMessage);
            var settleVersion = AllLines(approverView).Single(l => l.GetProperty("id").GetGuid() == approverLines[4]).GetProperty("version").GetUInt32();
            Detail(await ProblemAsync(await approver.PostAsJsonAsync(Account(account) + $"/reconciliation/lines/{approverLines[4]}/settle", new
            {
                receivableId = Guid.NewGuid(), principal = 200m, interest = 0m, fine = 0m, discount = 0m, receivableVersion = 0u, lineVersion = settleVersion,
            }), HttpStatusCode.Forbidden)).Should().Be(SelfConfirmRules.CreateMessage);
            (await DbAsync(db => db.BankReconciliations.CountAsync(r => r.BankAccountId == account && r.UndoneAt == null))).Should().Be(2, "o par do aprovador e a linha desfeita, confirmada por outra pessoa");
        }
        finally
        {
            await SelfConfirmAsync(SelfApprovalMode.Never);
        }
    }

    [Fact]
    public async Task Aceitar_em_lote_grava_o_selo_por_par_e_recusa_o_que_passa_dos_limites()
    {
        var (_, _, account) = await AccountAsync();
        var (approverId, approver, _) = await UserAsync(false, "finance.view", "finance.edit", "finance.approve");
        var lines = await LinesAsync(account, StatementSource.Ofx, approverId, new L(61m, -6), new L(62m, -5), new L(2000m, -4));
        await OriginTxAsync(account, 61m, -6);
        await OriginTxAsync(account, 62m, -5);
        await TxAsync(account, 2000m, -4);
        try
        {
            await SelfConfirmAsync(SelfApprovalMode.AnyApprover);
            var view = await ViewAsync(approver, account);
            PairOf(view, lines[2]).GetProperty("selfConfirm").GetBoolean().Should().BeFalse("acima do máximo");
            var pairs = view.GetProperty("pairs").EnumerateArray().Select(p => new
            {
                lineId = p.GetProperty("line").GetProperty("id").GetGuid(), lineVersion = p.GetProperty("line").GetProperty("version").GetUInt32(),
                transactionId = p.GetProperty("transaction").GetProperty("id").GetGuid(), transactionVersion = p.GetProperty("transaction").GetProperty("version").GetUInt32(),
            }).ToArray();
            pairs.Should().HaveCount(3);
            var batch = await OkAsync(await approver.PostAsJsonAsync(Account(account) + "/reconciliations/accept-high", new { from = Today.AddDays(-20), to = Today, pairs }));
            batch.GetProperty("reconciled").GetInt32().Should().Be(2);
            var refused = batch.GetProperty("refused").EnumerateArray().Single();
            refused.GetProperty("lineId").GetGuid().Should().Be(lines[2]);
            refused.GetProperty("reason").GetString().Should().StartWith("Acima de");
            (await DbAsync(db => db.BankReconciliations.Where(r => r.BankAccountId == account).Select(r => new { r.SelfConfirmed, r.SelfConfirmMode }).ToListAsync()))
                .Should().HaveCount(2).And.AllSatisfy(r => r.Should().Be(new { SelfConfirmed = true, SelfConfirmMode = (SelfApprovalMode?)SelfApprovalMode.AnyApprover }));
            var link = ReconciliationService.Link(account);
            (await DbAsync(db => db.Notifications.CountAsync(n => n.Link == link && n.Title.EndsWith("confirmou 2 conciliações do extrato que importou.")))).Should().BeGreaterThan(0);
        }
        finally
        {
            await SelfConfirmAsync(SelfApprovalMode.Never);
        }
    }

    [Fact]
    public async Task Autoconfirmacao_exige_segunda_pessoa_e_origem_conhecida_na_entrada()
    {
        var (_, _, account) = await AccountAsync();
        var (approverId, approver, _) = await UserAsync(false, "finance.view", "finance.edit", "finance.approve");
        var lines = await LinesAsync(account, StatementSource.Ofx, approverId,
            new L(81m, -9), new L(-82m, -8, "TARIFA", StatementLineKind.Fee), new L(83m, -7), new L(84m, -6), new L(85m, -5));
        var createdByMe = await OriginTxAsync(account, 81m, -9, createdBy: approverId);
        var entryByMe = await OriginTxAsync(account, -82m, -8, entryBy: approverId);
        var noOrigin = await TxAsync(account, 83m, -7);
        var reversal = await OriginTxAsync(account, 84m, -6, reverses: Guid.NewGuid());
        var byOther = await OriginTxAsync(account, 85m, -5, createdBy: Guid.NewGuid());
        try
        {
            await SelfConfirmAsync(SelfApprovalMode.AnyApprover);
            var view = await ViewAsync(approver, account);
            PairOf(view, lines[0]).GetProperty("line").GetProperty("blockedReason").GetString().Should().Be(SelfConfirmRules.SecondPersonMessage);

            // A1: quem lançou a transação, ou fez o lançamento sem OP dela, e importou o extrato não confirma.
            Detail(await ProblemAsync(await ReconcileAsync(approver, account, view, [lines[0]], [createdByMe], accepted: true), HttpStatusCode.Forbidden))
                .Should().Be(SelfConfirmRules.SecondPersonMessage);
            Detail(await ProblemAsync(await ReconcileAsync(approver, account, view, [lines[1]], [entryByMe], accepted: true), HttpStatusCode.Forbidden))
                .Should().Be(SelfConfirmRules.SecondPersonMessage);

            // M2: a entrada sem título, boleto ou liquidação, ou que é estorno, também não.
            Detail(await ProblemAsync(await ReconcileAsync(approver, account, view, [lines[2]], [noOrigin], accepted: true), HttpStatusCode.Forbidden))
                .Should().Be(SelfConfirmRules.InflowMessage);
            Detail(await ProblemAsync(await ReconcileAsync(approver, account, view, [lines[3]], [reversal], accepted: true), HttpStatusCode.Forbidden))
                .Should().Be(SelfConfirmRules.InflowMessage);

            // Lançada por outra pessoa, com origem: passa com o selo.
            var done = await OkAsync(await ReconcileAsync(approver, account, view, [lines[4]], [byOther], accepted: true));
            (await DbAsync(db => db.BankReconciliations.AsNoTracking().SingleAsync(r => r.Id == done.GetProperty("reconciliationId").GetGuid()))).SelfConfirmed.Should().BeTrue();
        }
        finally
        {
            await SelfConfirmAsync(SelfApprovalMode.Never);
        }
    }

    [Fact]
    public async Task Teto_do_dia_por_usuario_recusa_no_lote_o_que_passa_com_motivo()
    {
        var (_, _, account) = await AccountAsync();
        var (approverId, approver, _) = await UserAsync(false, "finance.view", "finance.edit", "finance.approve");
        var lines = await LinesAsync(account, StatementSource.Ofx, approverId, new L(40m, -6), new L(41m, -5), new L(42m, -4));
        await OriginTxAsync(account, 40m, -6);
        await OriginTxAsync(account, 41m, -5);
        await OriginTxAsync(account, 42m, -4);
        try
        {
            await SelfConfirmAsync(SelfApprovalMode.AnyApprover, dailyCap: 100m);
            var view = await ViewAsync(approver, account);
            var batch = await OkAsync(await approver.PostAsJsonAsync(Account(account) + "/reconciliations/accept-high", new { from = Today.AddDays(-20), to = Today, pairs = Pairs(view) }));
            batch.GetProperty("reconciled").GetInt32().Should().Be(2);
            // Quaisquer dois pares cabem em R$ 100,00 e o terceiro passa: só ele volta recusado, com o motivo.
            var refused = batch.GetProperty("refused").EnumerateArray().Single();
            var reason = refused.GetProperty("reason").GetString();
            reason.Should().StartWith("Hoje você já confirmou R$").And.Contain("o limite do dia é R$ 100,00");

            // A tela mostra o mesmo motivo na linha que sobrou.
            view = await ViewAsync(approver, account);
            PairOf(view, refused.GetProperty("lineId").GetGuid()).GetProperty("line").GetProperty("blockedReason").GetString().Should().Be(reason);
        }
        finally
        {
            await SelfConfirmAsync(SelfApprovalMode.Never);
        }
    }

    [Fact]
    public async Task Lote_grande_avisa_por_bloco_gravado()
    {
        var (_, _, account) = await AccountAsync();
        var (approverId, approver, _) = await UserAsync(false, "finance.view", "finance.edit", "finance.approve");
        var amounts = Enumerable.Range(1, ReconciliationService.SelfConfirmBlock + 1).Select(i => 1m + (i / 100m)).ToArray();
        await LinesAsync(account, StatementSource.Ofx, approverId, amounts.Select(a => new L(a, -2)).ToArray());
        foreach (var a in amounts)
        {
            await OriginTxAsync(account, a, -2);
        }

        try
        {
            await SelfConfirmAsync(SelfApprovalMode.AnyApprover);
            var view = await ViewAsync(approver, account);
            var batch = await OkAsync(await approver.PostAsJsonAsync(Account(account) + "/reconciliations/accept-high", new { from = Today.AddDays(-20), to = Today, pairs = Pairs(view) }));
            batch.GetProperty("reconciled").GetInt32().Should().Be(amounts.Length);

            // B3: um aviso por bloco gravado (50 e depois 1); B2: o bloco novo relê o modo (mesmo ponto do código).
            var link = ReconciliationService.Link(account);
            var titles = await DbAsync(db => db.Notifications.Where(n => n.Link == link && n.Title.Contains("do extrato que importou")).Select(n => n.Title).Distinct().ToListAsync());
            titles.Should().Contain(t => t.EndsWith($"confirmou {ReconciliationService.SelfConfirmBlock} conciliações do extrato que importou."))
                .And.Contain(t => t.EndsWith("confirmou 1 conciliação do extrato que importou."));
            ReconciliationService.NewSelfConfirmBlock(0).Should().BeFalse();
            ReconciliationService.NewSelfConfirmBlock(ReconciliationService.SelfConfirmBlock - 1).Should().BeFalse();
            ReconciliationService.NewSelfConfirmBlock(ReconciliationService.SelfConfirmBlock).Should().BeTrue();
            ReconciliationService.NewSelfConfirmBlock(2 * ReconciliationService.SelfConfirmBlock).Should().BeTrue();
        }
        finally
        {
            await SelfConfirmAsync(SelfApprovalMode.Never);
        }
    }

    private static object[] Pairs(JsonElement view) => view.GetProperty("pairs").EnumerateArray().Select(p => (object)new
    {
        lineId = p.GetProperty("line").GetProperty("id").GetGuid(), lineVersion = p.GetProperty("line").GetProperty("version").GetUInt32(),
        transactionId = p.GetProperty("transaction").GetProperty("id").GetGuid(), transactionVersion = p.GetProperty("transaction").GetProperty("version").GetUInt32(),
    }).ToArray();
}
