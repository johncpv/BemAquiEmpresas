using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.Reconciliation;

/// <summary>
/// O par que quem importou o OFX quer confirmar (FIN-10b): quantas linhas e transações, o valor da linha, se é a sugestão de confiança Alta
/// vigente, se é único na janela, se a transação tem origem autorizada (saída: pagamento de OP, lançamento sem OP ou transferência; entrada:
/// título, boleto ou liquidação; nunca um estorno), se quem confirma criou, baixou ou pagou a transação (segunda pessoa) e se a linha já
/// teve uma autoconfirmação desfeita.
/// </summary>
public sealed record SelfConfirmPair(
    int Lines, int Transactions, decimal Amount, bool HighSuggestion, bool Unique, bool OriginAllowed, bool AuthoredByMe = false, bool UndoneBefore = false);

/// <summary>
/// Autoconfirmação da conciliação (FIN-10b), pura: quem importou o OFX só confirma a conciliação dele quando o parâmetro permite, tem
/// <c>finance.approve</c>, não é o autor da transação e o par passa em todos os limites. Nunca nos caminhos que criam lançamento ou baixa a
/// partir da linha (<paramref name="pair"/> nulo).
/// </summary>
public static class SelfConfirmRules
{
    public const string CreateMessage = "Quem importou o extrato não lança nem baixa a partir dele. Lance pelo Financeiro e concilie a linha com a transação, ou peça a outra pessoa.";
    public const string OwnerOnlyMessage = "Só o Proprietário confirma a conciliação do extrato que ele mesmo importou. Peça a outra pessoa do Financeiro.";
    public const string ApproveMessage = "Para confirmar o extrato que você importou, é preciso aprovar em Caixa e pagamentos. Peça a outra pessoa do Financeiro.";
    public const string OnePairMessage = "Quem importou o extrato só confirma uma linha com uma transação. Peça a outra pessoa do Financeiro.";
    public const string ExactMessage = "Quem importou o extrato só confirma o par exato e único (sugestão de confiança alta, sem outra transação ou linha do mesmo valor perto da data). Peça a outra pessoa do Financeiro.";
    public const string OutflowMessage = "Uma saída só é confirmada por quem importou o extrato quando casa com o pagamento de uma OP, um lançamento sem OP ou uma transferência. Peça a outra pessoa do Financeiro.";
    public const string InflowMessage = "Uma entrada só é confirmada por quem importou o extrato quando casa com o recebimento de um título, de um boleto ou de uma liquidação. Peça a outra pessoa do Financeiro.";
    public const string SecondPersonMessage = "Você lançou, baixou ou pagou esta transação e também importou o extrato. Para conferir, outra pessoa do Financeiro confirma a conciliação.";
    public const string UndoneMessage = "A conciliação desta linha confirmada por quem importou o extrato foi desfeita. Agora, só outra pessoa do Financeiro confirma.";

    /// <summary>Valor máximo por par que o Proprietário pode configurar (achado B1 da revisão de segurança).</summary>
    public const decimal MaxCap = 10_000m;

    /// <summary>Valor máximo por dia e por usuário que o Proprietário pode configurar (5 vezes o máximo por par).</summary>
    public const decimal MaxDailyCap = 5 * MaxCap;

    /// <summary>Nulo quando pode confirmar; senão, o motivo em português.</summary>
    public static string? Refusal(SelfApprovalMode mode, bool isOwner, bool canApprove, decimal cap, SelfConfirmPair? pair)
    {
        if (mode is not (SelfApprovalMode.OwnerOnly or SelfApprovalMode.AnyApprover))
        {
            return ReconciliationService.SegregationMessage;
        }

        if (mode == SelfApprovalMode.OwnerOnly && !isOwner)
        {
            return OwnerOnlyMessage;
        }

        if (!canApprove)
        {
            return ApproveMessage;
        }

        if (pair is null)
        {
            return CreateMessage;
        }

        if (pair.Lines != 1 || pair.Transactions != 1)
        {
            return OnePairMessage;
        }

        if (pair.AuthoredByMe)
        {
            return SecondPersonMessage;
        }

        if (pair.UndoneBefore)
        {
            return UndoneMessage;
        }

        if (Math.Abs(pair.Amount) > cap)
        {
            return $"Acima de {ReceivableService.Money(cap)}, quem importou o extrato não confirma a conciliação dele. Peça a outra pessoa do Financeiro.";
        }

        if (!pair.HighSuggestion || !pair.Unique)
        {
            return ExactMessage;
        }

        if (pair.OriginAllowed)
        {
            return null;
        }

        return pair.Amount < 0 ? OutflowMessage : InflowMessage;
    }

    /// <summary>
    /// Teto do dia por usuário (achado A2): o que ele já autoconfirmou hoje (inclusive o que foi desfeito) mais este par não passa do teto.
    /// </summary>
    public static string? DailyRefusal(decimal usedToday, decimal amount, decimal dailyCap) =>
        usedToday + Math.Abs(amount) > dailyCap
            ? $"Hoje você já confirmou {ReceivableService.Money(usedToday)} do extrato que importou e o limite do dia é {ReceivableService.Money(dailyCap)}. Peça a outra pessoa do Financeiro."
            : null;

    /// <summary>
    /// Origem autorizada, nunca um estorno. Saída (R-FIN-5): pagamento de OP, lançamento sem OP já feito ou transferência. Entrada (achado
    /// M2): recebimento de título, de boleto ou de uma liquidação.
    /// </summary>
    public static bool OriginAllowed(FinancialTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (transaction.ReversesTransactionId is not null)
        {
            return false;
        }

        return transaction.Amount < 0
            ? transaction.PayableId is not null || transaction.BankEntryId is not null || transaction.TransferId is not null
            : transaction.ReceivableId is not null || transaction.BillingSlipId is not null || transaction.SettlementId is not null;
    }
}

public sealed partial class ReconciliationService
{
    public const string SelfConfirmedLabel = "Confirmada por quem importou o extrato";

    /// <summary>No lote, o modo e os limites são relidos a cada tantos pares (achado B2), e o aviso sai por bloco gravado (B3).</summary>
    public const int SelfConfirmBlock = 50;

    /// <summary>O par de índice <paramref name="index"/> (a partir de 0) abre um bloco novo do lote: avisa o bloco anterior e relê o modo.</summary>
    public static bool NewSelfConfirmBlock(int index) => index > 0 && index % SelfConfirmBlock == 0;

    private SelfConfirmContext? selfContext;

    /// <summary>Quem está confirmando: o modo, os valores máximos (par e dia), se é do Proprietário e se aprova.</summary>
    private sealed record SelfConfirmContext(SelfApprovalMode Mode, decimal Cap, decimal DailyCap, bool IsOwner, bool CanApprove);

    private async Task<SelfConfirmContext> SelfContextAsync(CancellationToken ct)
    {
        if (selfContext is null)
        {
            var limits = await parameters.LimitsAsync(ct);
            var owner = currentUser.UserId is { } me && (await users.OwnerIdsAsync(ct)).Contains(me);
            selfContext = new SelfConfirmContext(limits.ReconciliationSelfConfirm, limits.ReconciliationSelfConfirmCap, limits.ReconciliationSelfConfirmDailyCap, owner,
                await CanAsync(StandardActions.Approve, ct));
        }

        return selfContext;
    }

    /// <summary>Alguma linha de OFX foi importada por quem está confirmando (D13, CA 5)?</summary>
    private async Task<bool> ImportedByMeAsync(IReadOnlyCollection<BankStatementLine> lines, CancellationToken ct)
    {
        var batches = lines.Where(l => l.Source == StatementSource.Ofx).Select(l => l.BatchId).Distinct().ToList();
        if (batches.Count == 0 || currentUser.UserId is not { } me)
        {
            return false;
        }

        return await db.BankStatementBatches.AsNoTracking().AnyAsync(b => batches.Contains(b.Id) && b.ImportedBy == me, ct);
    }

    /// <summary>
    /// Segregação nos caminhos que só vinculam (conciliar e aceitar em lote, FIN-10b CA 4 a 8): quem não importou passa sem selo; quem
    /// importou passa com o selo e o modo só se a regra e o teto do dia deixam; senão 403 <c>segregation_required</c> com o motivo.
    /// <paramref name="high"/> é a sugestão Alta já conferida pelo lote (nula: confere aqui).
    /// </summary>
    private async Task<(Error? Error, SelfApprovalMode? Mode)> SelfConfirmAsync(
        List<BankStatementLine> lines, List<FinancialTransaction> transactions, bool? high, CancellationToken ct)
    {
        if (!await ImportedByMeAsync(lines, ct))
        {
            return (null, null);
        }

        var context = await SelfContextAsync(ct);
        SelfConfirmPair? pair = null;
        if (context.Mode != SelfApprovalMode.Never)
        {
            pair = await PairAsync(lines, transactions, high, ct);
        }

        var refusal = SelfConfirmRules.Refusal(context.Mode, context.IsOwner, context.CanApprove, context.Cap, pair ?? new SelfConfirmPair(lines.Count, transactions.Count, 0, false, false, false))
            ?? SelfConfirmRules.DailyRefusal(await SelfConfirmedTodayAsync(ct), pair!.Amount, context.DailyCap);
        return refusal is null ? (null, context.Mode) : (Error.Forbidden(SegregationCode, refusal), null);
    }

    private async Task<SelfConfirmPair> PairAsync(List<BankStatementLine> lines, List<FinancialTransaction> transactions, bool? high, CancellationToken ct)
    {
        if (lines.Count != 1 || transactions.Count != 1)
        {
            return new SelfConfirmPair(lines.Count, transactions.Count, lines.Sum(l => l.Amount), false, false, false);
        }

        var line = lines[0];
        var transaction = transactions[0];
        var isHigh = high ?? (await SuggestionForAsync(line, ct) is { } s && s.TransactionId == transaction.Id && s.Confidence == ReconciliationConfidence.High);
        var window = ReconciliationSuggester.WindowDays;
        var (lineFrom, lineTo) = (line.Date.AddDays(-window), line.Date.AddDays(window));
        var (txFrom, txTo) = (transaction.Date.AddDays(-window), transaction.Date.AddDays(window));
        var sameTransactions = await db.FinancialTransactions.AsNoTracking()
            .CountAsync(t => t.BankAccountId == line.BankAccountId && !t.Reconciled && t.Amount == line.Amount && t.Date >= lineFrom && t.Date <= lineTo, ct);
        var sameLines = await db.BankStatementLines.AsNoTracking()
            .CountAsync(l => l.BankAccountId == line.BankAccountId && l.Status == StatementLineStatus.Pending && l.Amount == transaction.Amount && l.Date >= txFrom && l.Date <= txTo, ct);
        var authored = await AuthoredByMeAsync(transactions, ct);
        var undone = await UndoneSelfConfirmedAsync([line.Id], ct);
        return new SelfConfirmPair(1, 1, line.Amount, isHigh, sameTransactions == 1 && sameLines == 1, SelfConfirmRules.OriginAllowed(transaction),
            authored.Contains(transaction.Id), undone.Contains(line.Id));
    }

    /// <summary>
    /// Segunda pessoa (achado A1): as transações que quem confirma criou, ou cuja baixa do título, lançamento sem OP, transferência ou
    /// pagamento da OP ele registrou. Usa os autores já gravados (<c>created_by</c> da transação, da baixa, do lançamento e da transferência;
    /// <c>paid_by</c> da OP).
    /// </summary>
    private async Task<HashSet<Guid>> AuthoredByMeAsync(IReadOnlyCollection<FinancialTransaction> transactions, CancellationToken ct)
    {
        if (currentUser.UserId is not { } me || transactions.Count == 0)
        {
            return [];
        }

        var mine = transactions.Where(t => t.CreatedBy == me).Select(t => t.Id).ToHashSet();
        var ids = transactions.Select(t => t.Id).ToList();
        var settlements = transactions.Where(t => t.SettlementId is not null).Select(t => t.SettlementId!.Value).ToList();
        var entries = transactions.Where(t => t.BankEntryId is not null).Select(t => t.BankEntryId!.Value).ToList();
        var transfers = transactions.Where(t => t.TransferId is not null).Select(t => t.TransferId!.Value).ToList();

        var settledByMe = settlements.Count == 0 ? [] : await db.ReceivableSettlements.AsNoTracking()
            .Where(s => settlements.Contains(s.Id) && s.CreatedBy == me).Select(s => s.Id).ToListAsync(ct);
        var paidByMe = await db.PayableSettlements.AsNoTracking().Where(s => s.TransactionId != null && ids.Contains(s.TransactionId.Value))
            .Join(db.PaymentOrders.Where(o => o.PaidBy == me), s => s.PaymentOrderId, o => o.Id, (s, _) => s.TransactionId!.Value).ToListAsync(ct);
        var enteredByMe = entries.Count == 0 ? [] : await db.BankEntries.AsNoTracking().Where(e => entries.Contains(e.Id) && e.CreatedBy == me).Select(e => e.Id).ToListAsync(ct);
        var transferredByMe = transfers.Count == 0 ? [] : await db.BankTransfers.AsNoTracking().Where(t => transfers.Contains(t.Id) && t.CreatedBy == me).Select(t => t.Id).ToListAsync(ct);

        foreach (var t in transactions)
        {
            if ((t.SettlementId is { } s && settledByMe.Contains(s)) || paidByMe.Contains(t.Id) || (t.BankEntryId is { } e && enteredByMe.Contains(e))
                || (t.TransferId is { } x && transferredByMe.Contains(x)))
            {
                mine.Add(t.Id);
            }
        }

        return mine;
    }

    /// <summary>Linhas que já tiveram uma autoconfirmação desfeita (achado M1): só outra pessoa as confirma.</summary>
    private async Task<HashSet<Guid>> UndoneSelfConfirmedAsync(IReadOnlyCollection<Guid> lineIds, CancellationToken ct)
    {
        if (lineIds.Count == 0)
        {
            return [];
        }

        var ids = lineIds.ToList();
        return (await db.BankReconciliationLinks.AsNoTracking().Where(l => ids.Contains(l.StatementLineId))
            .Join(db.BankReconciliations.Where(r => r.SelfConfirmed && r.UndoneAt != null), l => l.ReconciliationId, r => r.Id, (l, _) => l.StatementLineId)
            .Distinct().ToListAsync(ct)).ToHashSet();
    }

    /// <summary>
    /// Quanto quem confirma já autoconfirmou hoje (dia de São Paulo), somando o valor de cada par, inclusive os desfeitos: desfazer e
    /// confirmar de novo não abre espaço no teto do dia (achado A2).
    /// </summary>
    private async Task<decimal> SelfConfirmedTodayAsync(CancellationToken ct)
    {
        if (currentUser.UserId is not { } me)
        {
            return 0;
        }

        var since = BusinessTime.StartOfDayUtc(Today);
        var amounts = await db.BankReconciliationLinks.AsNoTracking()
            .Join(db.BankReconciliations.Where(r => r.SelfConfirmed && r.CreatedBy == me && r.CreatedAt >= since), l => l.ReconciliationId, r => r.Id, (l, _) => l.Amount)
            .ToListAsync(ct);
        return amounts.Sum(Math.Abs);
    }

    /// <summary>Segregação nos caminhos que criam lançamento ou baixa a partir da linha: quem importou nunca passa (FIN-10b CA 7a).</summary>
    private async Task<Error?> SegregationAsync(IReadOnlyCollection<BankStatementLine> lines, CancellationToken ct)
    {
        if (!await ImportedByMeAsync(lines, ct))
        {
            return null;
        }

        var context = await SelfContextAsync(ct);
        return Error.Forbidden(SegregationCode, SelfConfirmRules.Refusal(context.Mode, context.IsOwner, context.CanApprove, context.Cap, null) ?? SegregationMessage);
    }

    /// <summary>
    /// Os outros Proprietários ficam sabendo de cada autoconfirmação (FIN-10b CA 8 e 9); nenhum aviso quando sou o único (aí só a auditoria
    /// registra). O aviso entra no próximo <c>SaveChanges</c> de quem chama.
    /// </summary>
    private async Task NotifySelfConfirmedAsync(Guid accountId, int count, CancellationToken ct)
    {
        if (count == 0)
        {
            return;
        }

        var me = currentUser.UserId;
        var who = me is { } id ? await users.DisplayNameAsync(id, ct) ?? "Um usuário" : "Um usuário";
        var title = count == 1 ? $"{who} confirmou 1 conciliação do extrato que importou." : $"{who} confirmou {count} conciliações do extrato que importou.";
        foreach (var owner in (await users.OwnerIdsAsync(ct)).Where(o => o != me))
        {
            notifications.Notify(owner, NotificationType, title, Link(accountId));
        }
    }

    /// <summary>O que a tela precisa para mostrar o par autoconfirmável: as transações que são minhas, as linhas com autoconfirmação desfeita e o usado hoje.</summary>
    private sealed record SelfConfirmFacts(HashSet<Guid> Authored, HashSet<Guid> Undone, decimal UsedToday);

    private async Task<SelfConfirmFacts> SelfConfirmFactsAsync(IReadOnlyCollection<FinancialTransaction> transactions, IReadOnlyCollection<Guid> lineIds, CancellationToken ct) =>
        new(await AuthoredByMeAsync(transactions, ct), await UndoneSelfConfirmedAsync(lineIds, ct), await SelfConfirmedTodayAsync(ct));

    /// <summary>
    /// O par da tela pode ser confirmado por mim agora (FIN-10b CA 11)? A mesma regra do servidor, com as listas já carregadas pela tela
    /// (o servidor confere de novo ao gravar). Devolve também o motivo para a linha bloqueada.
    /// </summary>
    private static (bool Allowed, string? Reason) SelfConfirmView(
        SelfConfirmContext context, SelfConfirmFacts facts, BankStatementLine line, FinancialTransaction transaction, ReconciliationConfidence confidence,
        List<BankStatementLine> pending, List<FinancialTransaction> open)
    {
        var window = ReconciliationSuggester.WindowDays;
        var unique = open.Count(t => t.Amount == line.Amount && Math.Abs(t.Date.DayNumber - line.Date.DayNumber) <= window) == 1
            && pending.Count(l => l.Amount == transaction.Amount && Math.Abs(l.Date.DayNumber - transaction.Date.DayNumber) <= window) == 1;
        var refusal = SelfConfirmRules.Refusal(context.Mode, context.IsOwner, context.CanApprove, context.Cap,
                new SelfConfirmPair(1, 1, line.Amount, confidence == ReconciliationConfidence.High, unique, SelfConfirmRules.OriginAllowed(transaction),
                    facts.Authored.Contains(transaction.Id), facts.Undone.Contains(line.Id)))
            ?? SelfConfirmRules.DailyRefusal(facts.UsedToday, line.Amount, context.DailyCap);
        return (refusal is null, refusal);
    }
}
