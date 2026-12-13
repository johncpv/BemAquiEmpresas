using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.Reconciliation;

public sealed partial class ReconciliationService
{
    /// <summary>Teto de títulos por confirmação de repasse (premissa da MKT-00m2: acima dele, a tela recusa e o repasse fica para o Financeiro).</summary>
    public const int MaxChannelTitles = 500;

    public const string ChannelConfirmedCode = "channel_payout_confirmed";
    public const string ChannelLineMismatchCode = "channel_line_mismatch";
    public const string ChannelUndoOrderCode = "channel_payout_undo_order";
    public const string ChannelReconciliationCode = "reconciliation_from_channel_payout";
    public const string ChannelFileSegregationMessage = "Este repasse veio de arquivo enviado por pessoa: quem importou o extrato da conta não confirma. Peça a outra pessoa.";

    /// <summary>
    /// Confirmação do repasse do canal (MKT-00m2 CA 3, 12, 16, 17 e 19): a mesma baixa de vários títulos por uma linha do extrato do depósito da adquirente
    /// (<see cref="SettleCardsAsync"/>), com as mesmas conferências (linha pendente da conta, segregação de quem importou o extrato, títulos em aberto de um terceiro só,
    /// versão, depósito igual ao baixado, período), só para os títulos contra o canal (os de cartão não entram). Antes da baixa, a tarifa de cada título passa a ser a
    /// final (o líquido vira bruto − tarifa; nada disso entra no DRE, porque o título do canal não é receita). O recebimento já lançado à mão de um título do repasse é
    /// ligado à mesma linha (um recebimento entra por um caminho só). As despesas entram pelo <see cref="ChannelExpenseService"/>, tudo numa transação: a de quem chama,
    /// se houver. Período fechado recusa (sem a exceção com motivo da conciliação comum).
    /// </summary>
    internal async Task<Result<ChannelSettlementResult>> SettleChannelAsync(ChannelSettlementRequest request, ChannelExpenseService expenses, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (expenses.UserRefusal() is { } refused)
        {
            return refused;
        }

        var items = request.Items ?? [];
        var link = (request.LinkReceiptsOf ?? []).Distinct().ToList();
        var itemIds = items.Select(i => i.ReceivableId).ToList();
        if (items.Count + link.Count is 0 or > MaxChannelTitles || itemIds.Distinct().Count() != itemIds.Count || link.Any(itemIds.Contains))
        {
            return ReceivableService.Invalid("items", $"Escolha de 1 a {MaxChannelTitles} títulos contra o canal, sem repetir.");
        }

        if (items.Any(i => i.Cash < 0 || i.ExpectedFee < 0 || decimal.Round(i.Cash, 2) != i.Cash || decimal.Round(i.ExpectedFee, 2) != i.ExpectedFee))
        {
            return ReceivableService.Invalid("items", "Valores do repasse fora dos centavos ou negativos.");
        }

        if (await db.ChannelSettlements.AsNoTracking().AnyAsync(s => s.SourceId == request.SourceId && s.UndoneAt == null, ct))
        {
            return Error.Conflict(ChannelConfirmedCode, "Este repasse já foi confirmado.");
        }

        var line = await db.BankStatementLines.FirstOrDefaultAsync(l => l.Id == request.StatementLineId && l.BankAccountId == request.BankAccountId && l.Status != StatementLineStatus.Undone, ct);
        if (line is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Linha do extrato não encontrada nesta conta.");
        }

        if (line.Status != StatementLineStatus.Pending || line.Amount <= 0)
        {
            return Error.Conflict("bank_statement_line_not_pending", "A linha do extrato já foi conciliada ou não é uma entrada. Recarregue.");
        }

        if (await period.IsClosedAsync(request.BankAccountId, line.Date, ct))
        {
            return ChannelExpenseService.ClosedPeriod(await period.ClosedUntilAsync(request.BankAccountId, ct));
        }

        var ids = itemIds.Concat(link).ToList();
        var titles = await db.Receivables.Where(r => ids.Contains(r.Id)).ToListAsync(ct);
        if (titles.Count != ids.Count || titles.Any(r => ReceivableOriginTraits.For(r.Origin).ManualEdit != ManualEditRule.ByChannel))
        {
            // CA 3: títulos de cartão e de canal não se misturam no mesmo lançamento.
            return ReceivableService.Invalid("items", "Escolha só títulos contra o canal.");
        }

        if (titles.Select(r => r.PartyId).Distinct().Count() > 1)
        {
            return ReceivableService.Invalid("items", "Escolha títulos de um canal só: o repasse vem de um canal.");
        }

        var byId = titles.ToDictionary(r => r.Id);
        foreach (var item in items)
        {
            var title = byId[item.ReceivableId];
            if (title.Version != item.Version)
            {
                return Error.Conflict("concurrency_conflict", $"O título {title.Number} mudou desde a conferência. Recarregue.");
            }

            if (title.Status is ReceivableStatus.Cancelled or ReceivableStatus.Planned)
            {
                return Error.Conflict("receivable_not_open", $"O título {title.Number} está cancelado. Recarregue.");
            }

            var net = (title.GrossAmount ?? title.Amount) - item.ExpectedFee;
            if (net <= 0 || net < title.PaidAmount + item.Cash || (item.Cash > 0 && !title.IsOpen && net == title.PaidAmount))
            {
                return ReceivableService.Invalid("items", $"O título {title.Number} não comporta a tarifa e o valor do repasse. Recarregue.");
            }
        }

        var linked = link.Count == 0 ? [] : await LinkableQuery(request.BankAccountId, link).ToListAsync(ct);
        if (link.Any(id => linked.All(t => t.ReceivableId != id)))
        {
            return Error.Validation(ChannelLineMismatchCode, "Um título já baixado à mão foi recebido em outra conta ou já está conciliado. Concilie pelo Financeiro.",
                new Dictionary<string, string[]> { ["items"] = ["Recebimento à mão fora desta conta."] });
        }

        var total = items.Sum(i => i.Cash) + linked.Sum(t => t.Amount);
        if (total != line.Amount)
        {
            var message = $"A linha do extrato ({ReceivableService.Money(line.Amount)}) não fecha com o repasse ({ReceivableService.Money(total)}). Confira no canal.";
            return Error.Validation(ChannelLineMismatchCode, message, new Dictionary<string, string[]> { ["items"] = [message] });
        }

        var self = await ChannelSelfConfirmAsync(line, request.AllowSelfConfirm, linked, ct);
        if (self.Error is { } segregation)
        {
            return segregation;
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var known = db.FinancialTransactions.Local.Select(t => t.Id).ToHashSet();
        var reason = $"Confirmação do repasse {request.SourceNumber}";
        var records = new List<ChannelSettlementItem>();
        var settlement = new ChannelSettlement
        {
            SourceId = request.SourceId, SourceNumber = request.SourceNumber, BankAccountId = request.BankAccountId, StatementLineId = line.Id, Date = line.Date, Cash = line.Amount,
            Expenses = (request.Expenses ?? []).Sum(e => e.Amount), SelfConfirmed = self.Mode is not null, CreatedAt = clock.GetUtcNow(), CreatedBy = currentUser.UserId,
        };
        foreach (var item in items)
        {
            var title = byId[item.ReceivableId];
            records.Add(new ChannelSettlementItem
            {
                ChannelSettlementId = settlement.Id, ReceivableId = title.Id, PreviousExpectedFee = title.ExpectedFee, PreviousNet = title.NetAmount, PreviousAmount = title.Amount,
                ExpectedFee = item.ExpectedFee, Cash = item.Cash,
            });
            var net = (title.GrossAmount ?? title.Amount) - item.ExpectedFee;
            var feeChanged = title.ExpectedFee != item.ExpectedFee || title.Amount != net;
            if (feeChanged)
            {
                title.ExpectedFee = item.ExpectedFee;
                title.NetAmount = net;
                title.Amount = net;
                title.Recalculate(await db.ReceivableSettlements.Where(s => s.ReceivableId == title.Id).ToListAsync(ct));
            }

            if (item.Cash > 0)
            {
                var settled = await receivables.SettleAsync(title.Id, new SettlementInput(request.BankAccountId, line.Date, item.Cash, 0m, 0m, 0m, reason, item.Version),
                    SettlementSource.Channel, ct);
                if (settled.IsFailure)
                {
                    return settled.Error!;
                }
            }
            else if (feeChanged)
            {
                db.Entry(title).Property(r => r.Version).OriginalValue = item.Version;
            }
        }

        var receipts = db.FinancialTransactions.Local
            .Where(t => !known.Contains(t.Id) && t.ReceivableId != null && itemIds.Contains(t.ReceivableId.Value) && t.ReversesTransactionId == null).ToList();
        foreach (var record in records)
        {
            record.SettlementId = receipts.FirstOrDefault(t => t.ReceivableId == record.ReceivableId)?.SettlementId;
        }

        records.AddRange(linked.Select(t => new ChannelSettlementItem
        {
            ChannelSettlementId = settlement.Id, ReceivableId = t.ReceivableId!.Value, PreviousExpectedFee = byId[t.ReceivableId.Value].ExpectedFee,
            PreviousNet = byId[t.ReceivableId.Value].NetAmount, PreviousAmount = byId[t.ReceivableId.Value].Amount, ExpectedFee = byId[t.ReceivableId.Value].ExpectedFee ?? 0m,
            Cash = t.Amount, LinkedOnly = true,
        }).DistinctBy(r => r.ReceivableId));

        var reconciliation = Record(request.BankAccountId, ReconciliationKind.Settlement, null, $"Repasse do canal {request.SourceNumber}: {ids.Count} título(s)", null, [line],
            [.. receipts, .. linked], self.Mode);
        settlement.ReconciliationId = reconciliation.Id;
        if ((request.Expenses ?? []).Count > 0)
        {
            var posted = await expenses.AddAsync(new ChannelExpensePost(request.SourceId, request.SourceNumber, line.Date, request.BankAccountId, request.Expenses!), ct);
            if (posted.IsFailure)
            {
                return posted.Error!;
            }
        }

        db.ChannelSettlements.Add(settlement);
        db.ChannelSettlementItems.AddRange(records);
        if (self.Mode is not null)
        {
            await NotifySelfConfirmedAsync(request.BankAccountId, 1, ct);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Revisão B2: título ou linha mudou entre a leitura e a gravação; vira resultado (no "confirmar vários", o do item).
            return Error.Conflict("concurrency_conflict", "Um título ou a linha do extrato mudou agora. Recarregue.");
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ChannelSettlement.ActiveIndex) || DbErrors.IsUniqueViolation(ex, ChannelExpense.ActiveIndex))
        {
            return Error.Conflict("concurrency_conflict", "Outra pessoa confirmou este repasse agora. Recarregue.");
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return new ChannelSettlementResult(settlement.Id, reconciliation.Id, line.Date, ids.Count, line.Amount, settlement.Expenses, settlement.SelfConfirmed);
    }

    /// <summary>
    /// "Desfazer a confirmação" (MKT-00m2 CA 18): desfaz a conciliação (nunca apaga), estorna as baixas do repasse, volta a tarifa e o líquido de cada título e estorna
    /// as despesas, numa transação. Período de conciliação fechado na data do repasse: recusa com a mensagem do Financeiro.
    /// </summary>
    internal async Task<Result<ChannelUndoResult>> UndoChannelAsync(Guid sourceId, string reason, ChannelExpenseService expenses, CancellationToken ct)
    {
        if (expenses.UserRefusal() is { } refused)
        {
            return refused;
        }

        var text = reason?.Trim() ?? string.Empty;
        if (text.Length is 0 or > 200)
        {
            return ReceivableService.Invalid("reason", "Informe o motivo (até 200 caracteres).");
        }

        var settlement = await db.ChannelSettlements.FirstOrDefaultAsync(s => s.SourceId == sourceId && s.UndoneAt == null, ct);
        if (settlement is null)
        {
            return Error.NotFound("channel_settlement_not_found", "Este repasse não tem confirmação ativa no Financeiro.");
        }

        if (await period.IsClosedAsync(settlement.BankAccountId, settlement.Date, ct))
        {
            return ChannelExpenseService.ClosedPeriod(await period.ClosedUntilAsync(settlement.BankAccountId, ct));
        }

        // Revisão M2: uma confirmação posterior que mexeu num dos mesmos títulos guardou o estado depois desta; desfazer esta primeiro restauraria tarifa e saldo
        // errados. Desfaz em ordem inversa.
        var mine = db.ChannelSettlementItems.Where(i => i.ChannelSettlementId == settlement.Id).Select(i => i.ReceivableId);
        // Ordem pela hora da confirmação; no mesmo instante, pelo id (Guid v7, crescente no tempo).
        var later = (await db.ChannelSettlementItems.AsNoTracking()
                .Where(i => i.ChannelSettlementId != settlement.Id && mine.Contains(i.ReceivableId))
                .Join(db.ChannelSettlements.Where(s => s.UndoneAt == null && s.CreatedAt >= settlement.CreatedAt), i => i.ChannelSettlementId, s => s.Id, (_, s) => new { s.Id, s.CreatedAt, s.SourceNumber })
                .Distinct().ToListAsync(ct))
            .Where(s => s.CreatedAt > settlement.CreatedAt || s.Id.CompareTo(settlement.Id) > 0)
            .Select(s => s.SourceNumber).Distinct().ToList();
        if (later.Count > 0)
        {
            return Error.Conflict(ChannelUndoOrderCode,
                $"O repasse {string.Join(", ", later.Order(StringComparer.Ordinal))}, confirmado depois, também baixou um título deste. Desfaça antes a confirmação dele.");
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var reconciliation = await db.BankReconciliations.AsNoTracking().FirstOrDefaultAsync(r => r.Id == settlement.ReconciliationId, ct);
        if (reconciliation is { IsUndone: false })
        {
            var undone = await UndoCoreAsync(settlement.BankAccountId, reconciliation.Id, new UndoReconciliationInput(text, reconciliation.Version), fromChannel: true, ct);
            if (undone.IsFailure)
            {
                return undone.Error!;
            }
        }

        var items = await db.ChannelSettlementItems.AsNoTracking().Where(i => i.ChannelSettlementId == settlement.Id && !i.LinkedOnly).ToListAsync(ct);
        foreach (var item in items.Where(i => i.SettlementId is not null))
        {
            var reversed = await receivables.ReverseFromChannelAsync(item.ReceivableId, item.SettlementId!.Value, text, ct);
            if (reversed.IsFailure)
            {
                return reversed.Error!;
            }
        }

        foreach (var item in items)
        {
            var title = await db.Receivables.FirstAsync(r => r.Id == item.ReceivableId, ct);
            if (title.ExpectedFee == item.PreviousExpectedFee && title.Amount == item.PreviousAmount)
            {
                continue;
            }

            var all = await db.ReceivableSettlements.Where(s => s.ReceivableId == title.Id).ToListAsync(ct);
            if (all.Where(s => s.ReversedAt == null).Sum(s => s.Principal) > item.PreviousAmount)
            {
                return Error.Conflict("receivable_settled_after_confirmation", $"O título {title.Number} recebeu outra baixa depois da confirmação. Estorne essa baixa antes de desfazer.");
            }

            title.ExpectedFee = item.PreviousExpectedFee;
            title.NetAmount = item.PreviousNet;
            title.Amount = item.PreviousAmount;
            title.Recalculate(all);
        }

        var expenseCount = await expenses.ReverseCoreAsync(sourceId, text, ct);
        if (expenseCount.IsFailure)
        {
            return expenseCount.Error!;
        }

        settlement.UndoneAt = clock.GetUtcNow();
        settlement.UndoneBy = currentUser.UserId;
        settlement.UndoReason = text;
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return new ChannelUndoResult(settlement.Id, items.Count(i => i.SettlementId is not null), expenseCount.Value);
    }

    /// <summary>Recebimentos à mão, ativos e não conciliados, de títulos do canal na conta (o estorno e a transação inversa ficam de fora).</summary>
    internal IQueryable<FinancialTransaction> LinkableQuery(Guid bankAccountId, IReadOnlyCollection<Guid> receivableIds) =>
        db.FinancialTransactions.Where(t => t.BankAccountId == bankAccountId && t.ReceivableId != null && receivableIds.Contains(t.ReceivableId.Value) && !t.Reconciled
            && t.ReversesTransactionId == null && t.Amount > 0
            && db.ReceivableSettlements.Any(s => s.Id == t.SettlementId && s.ReversedAt == null && s.Source != SettlementSource.Channel));

    /// <summary>
    /// Segregação da confirmação (CA 16 e 17): quem importou o extrato da linha só confirma o repasse lido pelo sistema, e só dentro do parâmetro de autoconfirmação
    /// da conciliação (FIN-10b: modo, Proprietário, aprovação, teto por par e por dia, linha sem autoconfirmação desfeita); o de arquivo enviado por pessoa, nunca.
    /// </summary>
    private async Task<(Error? Error, SelfApprovalMode? Mode)> ChannelSelfConfirmAsync(BankStatementLine line, bool allowSelf, IReadOnlyCollection<FinancialTransaction> linked,
        CancellationToken ct)
    {
        if (!await ImportedByMeAsync([line], ct))
        {
            return (null, null);
        }

        if (!allowSelf)
        {
            return (Error.Forbidden(SegregationCode, ChannelFileSegregationMessage), null);
        }

        var context = await SelfContextAsync(ct);
        if (context.Mode == SelfApprovalMode.Never)
        {
            return (Error.Forbidden(SegregationCode, SelfConfirmRules.Refusal(context.Mode, context.IsOwner, context.CanApprove, context.Cap, null) ?? SegregationMessage), null);
        }

        // Revisão M3, na dúvida não autoconfirma: segunda pessoa (quem lançou à mão um recebimento ligado não confirma) e par único (nenhuma outra linha pendente
        // do mesmo valor perto da data; com outra, a escolha da linha precisa de outra pessoa).
        var authored = await AuthoredByMeAsync(linked, ct);
        var window = ReconciliationSuggester.WindowDays;
        var (from, to) = (line.Date.AddDays(-window), line.Date.AddDays(window));
        var sameLines = await db.BankStatementLines.AsNoTracking()
            .CountAsync(l => l.BankAccountId == line.BankAccountId && l.Status == StatementLineStatus.Pending && l.Amount == line.Amount && l.Date >= from && l.Date <= to, ct);
        var unique = sameLines == 1;
        var undone = await UndoneSelfConfirmedAsync([line.Id], ct);
        var pair = new SelfConfirmPair(1, 1, line.Amount, HighSuggestion: unique, Unique: unique, OriginAllowed: true, AuthoredByMe: authored.Count > 0,
            UndoneBefore: undone.Contains(line.Id));
        var refusal = SelfConfirmRules.Refusal(context.Mode, context.IsOwner, context.CanApprove, context.Cap, pair)
            ?? SelfConfirmRules.DailyRefusal(await SelfConfirmedTodayAsync(ct), line.Amount, context.DailyCap);
        return refusal is null ? (null, context.Mode) : (Error.Forbidden(SegregationCode, refusal), null);
    }
}

/// <summary><see cref="IChannelSettlements"/> (MKT-00m2): leituras e a porta do serviço da conciliação para a confirmação do repasse.</summary>
public sealed class ChannelSettlements(IFinanceDb db, ReconciliationService reconciliation, ChannelExpenseService expenses, ReconciliationPeriodGuard period) : IChannelSettlements
{
    /// <summary>Origens do título contra o canal (as que mudam só pelo pedido do canal), pela tabela de características.</summary>
    private static readonly DocumentOrigin[] ChannelOrigins = ReceivableOriginTraits.OriginsWhere(t => t.ManualEdit == ManualEditRule.ByChannel);

    public async Task<IReadOnlyDictionary<Guid, ChannelTitleState>> TitlesAsync(IReadOnlyCollection<Guid> receivableIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receivableIds);
        if (receivableIds.Count == 0)
        {
            return new Dictionary<Guid, ChannelTitleState>();
        }

        var ids = receivableIds.ToList();
        var rows = await db.Receivables.AsNoTracking().Where(r => ChannelOrigins.Contains(r.Origin) && ids.Contains(r.Id)).ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.Id, r => new ChannelTitleState(r.Id, r.PartyId, r.GrossAmount ?? r.Amount, r.ExpectedFee ?? 0m, r.Amount, r.PaidAmount, r.Balance,
            r.IsOpen, r.Version));
    }

    public async Task<IReadOnlyDictionary<Guid, decimal>> LinkableReceiptsAsync(Guid bankAccountId, IReadOnlyCollection<Guid> receivableIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receivableIds);
        if (receivableIds.Count == 0)
        {
            return new Dictionary<Guid, decimal>();
        }

        var rows = await reconciliation.LinkableQuery(bankAccountId, receivableIds.ToList()).AsNoTracking().Select(t => new { t.ReceivableId, t.Amount }).ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.ReceivableId!.Value).ToDictionary(g => g.Key, g => g.Sum(r => r.Amount));
    }

    public async Task<IReadOnlyList<ChannelLineState>> PendingLinesAsync(Guid bankAccountId, DateOnly from, DateOnly to, decimal amount, DateOnly preferred,
        CancellationToken cancellationToken = default)
    {
        var rows = await db.BankStatementLines.AsNoTracking()
            .Where(l => l.BankAccountId == bankAccountId && l.Date >= from && l.Date <= to && l.Amount == amount && amount > 0 && l.Status == StatementLineStatus.Pending)
            .OrderBy(l => l.Date).ThenBy(l => l.Sequence).Take(50).Select(l => new { l.Id, l.Date, l.Amount, l.Sequence }).ToListAsync(cancellationToken);
        return rows.OrderBy(l => Math.Abs(l.Date.DayNumber - preferred.DayNumber)).ThenBy(l => l.Date).ThenBy(l => l.Sequence).Take(10)
            .Select(l => new ChannelLineState(l.Id, l.Date, l.Amount)).ToList();
    }

    public Task<bool> IsClosedAsync(Guid bankAccountId, DateOnly date, CancellationToken cancellationToken = default) => period.IsClosedAsync(bankAccountId, date, cancellationToken);

    public Task<Result<ChannelSettlementResult>> SettleAsync(ChannelSettlementRequest request, CancellationToken cancellationToken = default) =>
        reconciliation.SettleChannelAsync(request, expenses, cancellationToken);

    public Task<Result<ChannelUndoResult>> UndoAsync(Guid sourceId, string reason, CancellationToken cancellationToken = default) =>
        reconciliation.UndoChannelAsync(sourceId, reason, expenses, cancellationToken);
}
