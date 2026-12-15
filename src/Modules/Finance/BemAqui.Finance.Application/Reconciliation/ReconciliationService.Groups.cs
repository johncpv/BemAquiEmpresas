using BemAqui.Finance.Application.PartnerSettlement;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.Reconciliation;

/// <summary>
/// Conciliação do lote de liquidação com o extrato (INT-14b): várias linhas do extrato com um lançamento resumido do lote (INT-14a). O sistema sugere o grupo (mesmo
/// dia e sentido, soma igual ao que falta), a pessoa tira as linhas que não são da operação e confirma; soma menor só como "parcial" (o lançamento continua aberto e o
/// lote fica "Parcialmente conciliado"); soma maior é recusada. Desfazer é o da BNK-03b (todas as linhas do grupo voltam a pendentes). Segregação da BNK-03b: quem
/// importou o OFX de alguma linha não confirma o grupo (a autoconfirmação da FIN-10b vale só para o par 1×1). Nunca concilia sozinho.
/// </summary>
public sealed partial class ReconciliationService
{
    public const string NotSettlementEntryCode = "not_settlement_entry";
    public const string GroupExceedsCode = "group_exceeds_entry";
    public const string GroupSignCode = "group_sign_mismatch";
    public const string GroupDateCode = "group_date_out_of_window";
    public const string PartiallyReconciledCode = "transaction_partially_reconciled";

    /// <summary>Até 500 linhas num grupo (o lote aceita 500 linhas; um dia de gateway cabe aqui).</summary>
    public const int MaxGroupLines = 500;

    /// <summary>O lote e a linha de onde veio o lançamento resumido.</summary>
    private sealed record SettlementEntryInfo(Guid BatchId, string ExternalId, string AppName, string Type, int Count);

    /// <summary>Lançamentos (originais, não estornos) que vieram de uma linha vigente de lote de liquidação, com o lote e quantos movimentos a linha resume.</summary>
    private async Task<Dictionary<Guid, SettlementEntryInfo>> SettlementEntriesAsync(IReadOnlyCollection<FinancialTransaction> transactions, CancellationToken ct)
    {
        var originals = transactions.Where(t => t.ReversesTransactionId == null).ToList();
        var entryIds = originals.Where(t => t.BankEntryId != null).Select(t => t.BankEntryId!.Value).Distinct().ToList();
        var transferIds = originals.Where(t => t.TransferId != null).Select(t => t.TransferId!.Value).Distinct().ToList();
        if (entryIds.Count == 0 && transferIds.Count == 0)
        {
            return [];
        }

        var rows = await db.SettlementBatchLines.AsNoTracking()
            .Where(l => l.SupersededAt == null && ((l.BankEntryId != null && entryIds.Contains(l.BankEntryId.Value)) || (l.TransferId != null && transferIds.Contains(l.TransferId.Value))))
            .Join(db.SettlementBatches.AsNoTracking(), l => l.BatchId, b => b.Id, (l, b) => new { l.BankEntryId, l.TransferId, l.Count, l.Type, b.Id, b.ExternalId, b.AppName })
            .ToListAsync(ct);
        var result = new Dictionary<Guid, SettlementEntryInfo>();
        foreach (var t in originals)
        {
            var row = rows.FirstOrDefault(r => (t.BankEntryId is { } e && r.BankEntryId == e) || (t.TransferId is { } x && r.TransferId == x));
            if (row is not null)
            {
                result[t.Id] = new SettlementEntryInfo(row.Id, row.ExternalId, row.AppName, row.Type, row.Count);
            }
        }

        return result;
    }

    /// <summary>Quanto de cada transação (não conciliada) já está ligado a linhas do extrato por grupos parciais ativos.</summary>
    private async Task<Dictionary<Guid, decimal>> LinkedAsync(IReadOnlyCollection<FinancialTransaction> transactions, CancellationToken ct)
    {
        var ids = transactions.Where(t => !t.Reconciled).Select(t => t.Id).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var links = await db.BankReconciliationLinks.AsNoTracking().Where(k => ids.Contains(k.TransactionId))
            .Join(db.BankReconciliations.AsNoTracking().Where(r => r.UndoneAt == null), k => k.ReconciliationId, r => r.Id, (k, _) => new { k.TransactionId, k.Amount })
            .ToListAsync(ct);
        return links.GroupBy(k => k.TransactionId).ToDictionary(g => g.Key, g => g.Sum(k => k.Amount));
    }

    /// <summary>
    /// Grupos sugeridos da tela (CA 1, 3 e 5): lançamentos resumidos do período que resumem mais de um movimento (ou já têm grupo parcial) e que o par 1×1 não pegou,
    /// com as linhas pendentes que o par 1×1 não pegou.
    /// </summary>
    private async Task<List<ReconGroup>> GroupsAsync(
        DateOnly start, DateOnly end, List<FinancialTransaction> open, List<BankStatementLine> pending, HashSet<Guid> pairedLines, HashSet<Guid> pairedTransactions,
        Dictionary<Guid, decimal> linked, Dictionary<Guid, ReconLine> lineViews, TransactionContext context, CancellationToken ct)
    {
        var inPeriod = open.Where(t => t.Date >= start && t.Date <= end && !pairedTransactions.Contains(t.Id)).ToList();
        var settlement = await SettlementEntriesAsync(inPeriod, ct);
        var entries = inPeriod.Where(t => settlement.TryGetValue(t.Id, out var info) && (info.Count > 1 || linked.ContainsKey(t.Id)))
            .Select(t => new GroupEntry(t.Id, t.Date, t.Amount - linked.GetValueOrDefault(t.Id), settlement[t.Id].Count)).ToList();
        if (entries.Count == 0)
        {
            return [];
        }

        var free = pending.Where(l => !pairedLines.Contains(l.Id)).Select(l => new GroupLine(l.Id, l.Date, l.Amount, l.Sequence)).ToList();
        var suggestions = SettlementGroupSuggester.Suggest(entries, free);
        var byId = open.ToDictionary(t => t.Id);
        var blockedMessage = lineViews.Values.Any(l => l.Blocked) ? await GroupSegregationMessageAsync(2, ct) : SegregationMessage;
        return suggestions.Select(s =>
        {
            var t = byId[s.TransactionId];
            var info = settlement[t.Id];
            var candidates = s.Candidates.Select(id => lineViews[id]).ToList();
            var blocked = candidates.Where(c => s.Selected.Contains(c.Id)).Any(c => c.Blocked);
            var already = linked.GetValueOrDefault(t.Id);
            return new ReconGroup(context.View(t), info.Count, info.BatchId, info.ExternalId, info.AppName, SettlementBatchRules.Labels.GetValueOrDefault(info.Type, info.Type), t.Amount,
                already, t.Amount - already, candidates, s.Selected, s.Sum, s.Selected.Count, s.Difference, s.Exact, blocked, blocked ? blockedMessage : null);
        }).ToList();
    }

    /// <summary>
    /// Confirmar o grupo (CA 2, 3 e 5): o lançamento resumido e as linhas escolhidas, com a versão que a tela abriu. Soma igual ao que falta: tudo conciliado; menor: só
    /// com "parcial"; maior: 422. Transação de outra conta: 422 (IDOR); que não é de lote: 422; linha de outra conta: 404; quem importou o OFX de alguma linha: 403
    /// <c>segregation_required</c>; duas confirmações ao mesmo tempo: o <c>xmin</c> das linhas e do lançamento deixa passar só uma (409).
    /// </summary>
    public async Task<Result<ReconcileGroupResult>> ReconcileGroupAsync(Guid accountId, ReconcileGroupInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var refs = input.Lines ?? [];
        if (refs.Count is 0 or > MaxGroupLines)
        {
            return ReceivableService.Invalid("lines", $"Escolha de 1 a {MaxGroupLines} linhas do extrato.");
        }

        if (!await db.BankAccounts.AnyAsync(a => a.Id == accountId, cancellationToken))
        {
            return NotFound();
        }

        var transaction = await db.FinancialTransactions.FirstOrDefaultAsync(t => t.Id == input.TransactionId, cancellationToken);
        if (transaction is null || transaction.BankAccountId != accountId)
        {
            return ReceivableService.Invalid("transactionId", "Escolha um lançamento desta conta.");
        }

        if (!(await SettlementEntriesAsync([transaction], cancellationToken)).ContainsKey(transaction.Id))
        {
            return Error.Validation(NotSettlementEntryCode, "Escolha um lançamento resumido de um lote de liquidação (vigente).",
                new Dictionary<string, string[]> { ["transactionId"] = ["Escolha um lançamento resumido de um lote de liquidação (vigente)."] });
        }

        db.Entry(transaction).Property(t => t.Version).OriginalValue = input.TransactionVersion;
        if (transaction.Reconciled)
        {
            return Error.Conflict("transaction_reconciled", "O lançamento já está conciliado. Recarregue.");
        }

        var lineIds = refs.Select(r => r.Id).Distinct().ToList();
        var lines = await db.BankStatementLines.Where(l => lineIds.Contains(l.Id) && l.BankAccountId == accountId && l.Status != StatementLineStatus.Undone).ToListAsync(cancellationToken);
        if (lines.Count != lineIds.Count)
        {
            return Error.NotFound(Error.Codes.NotFound, "Linha do extrato não encontrada nesta conta.");
        }

        foreach (var line in lines)
        {
            db.Entry(line).Property(l => l.Version).OriginalValue = refs.First(r => r.Id == line.Id).Version;
        }

        if (lines.Any(l => l.Status != StatementLineStatus.Pending))
        {
            return Error.Conflict("bank_statement_line_not_pending", "Uma das linhas já foi conciliada ou ignorada. Recarregue.");
        }

        if (lines.Any(l => l.Amount == 0 || l.Amount < 0 != transaction.Amount < 0))
        {
            return ReceivableService.Invalid("lines", "Escolha linhas do mesmo sentido do lançamento (todas saídas ou todas entradas).");
        }

        if (lines.Any(l => Math.Abs(l.Date.DayNumber - transaction.Date.DayNumber) > ReconciliationSuggester.WindowDays))
        {
            return Error.Validation(GroupDateCode, $"Escolha linhas com até {ReconciliationSuggester.WindowDays} dias de diferença da data do lançamento.",
                new Dictionary<string, string[]> { ["lines"] = [$"Escolha linhas com até {ReconciliationSuggester.WindowDays} dias de diferença da data do lançamento."] });
        }

        if (await ImportedByMeAsync(lines, cancellationToken))
        {
            return Error.Forbidden(SegregationCode, await GroupSegregationMessageAsync(lines.Count, cancellationToken));
        }

        var already = (await LinkedAsync([transaction], cancellationToken)).GetValueOrDefault(transaction.Id);
        var sum = lines.Sum(l => l.Amount);
        var remaining = transaction.Amount - already - sum;
        if (remaining != 0 && Math.Sign(remaining) != Math.Sign(transaction.Amount))
        {
            // Corrida: outra confirmação ligou linhas ao lançamento depois que ele foi lido (o xmin mudou). É conflito (409), não erro do usuário.
            var current = await db.FinancialTransactions.AsNoTracking().Where(t => t.Id == transaction.Id).Select(t => t.Version).FirstOrDefaultAsync(cancellationToken);
            if (current != input.TransactionVersion)
            {
                return Error.Conflict("concurrency_conflict", "O lançamento mudou enquanto você confirmava. Recarregue.");
            }

            var message = $"As linhas somam {ReceivableService.Money(sum)}, mais que o que falta no lançamento resumido ({ReceivableService.Money(transaction.Amount - already)}). Tire do grupo as linhas que não são da operação.";
            return Error.Validation(GroupExceedsCode, message, new Dictionary<string, string[]> { ["lines"] = [message] });
        }

        if (remaining != 0 && !input.Partial)
        {
            var message = $"A soma das linhas ({ReceivableService.Money(sum)}) não bate com o lançamento resumido ({ReceivableService.Money(transaction.Amount - already)}): diferença de {ReceivableService.Money(remaining)}. Tire as linhas que não são da operação ou confirme parcial.";
            return Error.Validation("reconciliation_sum_mismatch", message, new Dictionary<string, string[]> { ["lines"] = [message] });
        }

        var complete = remaining == 0;
        var ordered = lineIds.Select(id => lines.First(l => l.Id == id)).ToList();
        var reconciliation = new BankReconciliation
        {
            BankAccountId = accountId, Kind = ReconciliationKind.SettlementGroup,
            Reason = Cut($"Grupo do lançamento resumido: {ordered.Count} {(ordered.Count == 1 ? "linha" : "linhas")}{(complete ? string.Empty : " (parcial)")}", 200),
            CreatedAt = clock.GetUtcNow(), CreatedBy = currentUser.UserId,
        };
        reconciliation.SetGroupState(!complete, remaining);
        db.BankReconciliations.Add(reconciliation);
        db.BankReconciliationLinks.AddRange(ordered.Select(l => new BankReconciliationLink { ReconciliationId = reconciliation.Id, StatementLineId = l.Id, TransactionId = transaction.Id, Amount = l.Amount }));
        foreach (var line in ordered)
        {
            line.Reconcile(transaction.Id);
        }

        if (complete)
        {
            transaction.MarkReconciled(ordered[0].Id);
        }
        else
        {
            // O lançamento continua aberto, mas o xmin dele precisa barrar outra confirmação ao mesmo tempo (CA 14 da BNK-03b): grava sem mudar nada.
            db.Entry(transaction).Property(t => t.Reconciled).IsModified = true;
        }

        await db.SaveChangesAsync(cancellationToken);
        return new ReconcileGroupResult(reconciliation.Id, ordered.Count, sum, remaining, complete);
    }

    /// <summary>
    /// Depois de desfazer uma conciliação: os grupos que continuam ativos no mesmo lançamento voltam a parcial com o que falta agora (o grupo que completou a soma
    /// deixa de estar completo quando um grupo anterior é desfeito). Grava no mesmo <c>SaveChanges</c> de quem chama.
    /// </summary>
    private async Task RecalculateGroupsAsync(Guid undoneId, IReadOnlyCollection<FinancialTransaction> transactions, CancellationToken ct)
    {
        var ids = transactions.Select(t => t.Id).ToList();
        var links = await db.BankReconciliationLinks.AsNoTracking().Where(k => ids.Contains(k.TransactionId) && k.ReconciliationId != undoneId).ToListAsync(ct);
        if (links.Count == 0)
        {
            return;
        }

        var reconciliationIds = links.Select(k => k.ReconciliationId).Distinct().ToList();
        var groups = await db.BankReconciliations
            .Where(r => reconciliationIds.Contains(r.Id) && r.UndoneAt == null && r.Kind == ReconciliationKind.SettlementGroup).ToListAsync(ct);
        foreach (var transaction in transactions)
        {
            var own = groups.Where(g => links.Any(k => k.ReconciliationId == g.Id && k.TransactionId == transaction.Id)).ToList();
            var linked = links.Where(k => k.TransactionId == transaction.Id && own.Any(g => g.Id == k.ReconciliationId)).Sum(k => k.Amount);
            var remaining = transaction.Amount - linked;
            foreach (var group in own)
            {
                group.SetGroupState(remaining != 0, remaining);
            }
        }
    }

    /// <summary>
    /// O motivo da segregação no grupo: com a regra da FIN-10b desligada, o de sempre; ligada, o de "só o par 1×1" (ou o de Proprietário ou aprovação, que vem antes).
    /// </summary>
    private async Task<string> GroupSegregationMessageAsync(int lines, CancellationToken ct)
    {
        var context = await SelfContextAsync(ct);
        return SelfConfirmRules.Refusal(context.Mode, context.IsOwner, context.CanApprove, context.Cap, new SelfConfirmPair(Math.Max(lines, 2), 1, 0, false, false, false))
            ?? SegregationMessage;
    }
}
