using BemAqui.BuildingBlocks.Authorization;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.Reconciliation;

/// <summary>
/// O par que quem importou o OFX quer confirmar (FIN-10b): quantas linhas e transações, o valor da linha, se é a sugestão de confiança Alta
/// vigente, se é único na janela e, na saída, se a transação tem origem autorizada (pagamento de OP, lançamento sem OP ou transferência).
/// </summary>
public sealed record SelfConfirmPair(int Lines, int Transactions, decimal Amount, bool HighSuggestion, bool Unique, bool OutflowOriginAllowed);

/// <summary>
/// Autoconfirmação da conciliação (FIN-10b), pura: quem importou o OFX só confirma a conciliação dele quando o parâmetro permite, tem
/// <c>finance.approve</c> e o par passa em todos os limites. Nunca nos caminhos que criam lançamento ou baixa a partir da linha
/// (<paramref name="pair"/> nulo).
/// </summary>
public static class SelfConfirmRules
{
    public const string CreateMessage = "Quem importou o extrato não lança nem baixa a partir dele. Lance pelo Financeiro e concilie a linha com a transação, ou peça a outra pessoa.";
    public const string OwnerOnlyMessage = "Só o Proprietário confirma a conciliação do extrato que ele mesmo importou. Peça a outra pessoa do Financeiro.";
    public const string ApproveMessage = "Para confirmar o extrato que você importou, é preciso aprovar em Caixa e pagamentos. Peça a outra pessoa do Financeiro.";
    public const string OnePairMessage = "Quem importou o extrato só confirma uma linha com uma transação. Peça a outra pessoa do Financeiro.";
    public const string ExactMessage = "Quem importou o extrato só confirma o par exato e único (sugestão de confiança alta, sem outra transação ou linha do mesmo valor perto da data). Peça a outra pessoa do Financeiro.";
    public const string OutflowMessage = "Uma saída só é confirmada por quem importou o extrato quando casa com o pagamento de uma OP, um lançamento sem OP ou uma transferência. Peça a outra pessoa do Financeiro.";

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

        if (Math.Abs(pair.Amount) > cap)
        {
            return $"Acima de {ReceivableService.Money(cap)}, quem importou o extrato não confirma a conciliação dele. Peça a outra pessoa do Financeiro.";
        }

        if (!pair.HighSuggestion || !pair.Unique)
        {
            return ExactMessage;
        }

        return pair.Amount < 0 && !pair.OutflowOriginAllowed ? OutflowMessage : null;
    }

    /// <summary>Saída com origem autorizada (R-FIN-5): pagamento de OP, lançamento sem OP já feito ou transferência; nunca um estorno.</summary>
    public static bool OutflowOriginAllowed(FinancialTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.ReversesTransactionId is null && (transaction.PayableId is not null || transaction.BankEntryId is not null || transaction.TransferId is not null);
    }
}

public sealed partial class ReconciliationService
{
    public const string SelfConfirmedLabel = "Confirmada por quem importou o extrato";

    private SelfConfirmContext? selfContext;

    /// <summary>Quem está confirmando: o modo, o valor máximo, se é do Proprietário e se aprova (lido uma vez por requisição).</summary>
    private sealed record SelfConfirmContext(SelfApprovalMode Mode, decimal Cap, bool IsOwner, bool CanApprove);

    private async Task<SelfConfirmContext> SelfContextAsync(CancellationToken ct)
    {
        if (selfContext is null)
        {
            var limits = await parameters.LimitsAsync(ct);
            var owner = currentUser.UserId is { } me && (await users.OwnerIdsAsync(ct)).Contains(me);
            selfContext = new SelfConfirmContext(limits.ReconciliationSelfConfirm, limits.ReconciliationSelfConfirmCap, owner, await CanAsync(StandardActions.Approve, ct));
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
    /// importou passa com o selo e o modo só se a regra deixa; senão 403 <c>segregation_required</c> com o motivo. <paramref name="high"/>
    /// é a sugestão Alta já conferida pelo lote (nula: confere aqui).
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

        var refusal = SelfConfirmRules.Refusal(context.Mode, context.IsOwner, context.CanApprove, context.Cap, pair ?? new SelfConfirmPair(lines.Count, transactions.Count, 0, false, false, false));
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
        return new SelfConfirmPair(1, 1, line.Amount, isHigh, sameTransactions == 1 && sameLines == 1, SelfConfirmRules.OutflowOriginAllowed(transaction));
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

    /// <summary>Os outros Proprietários ficam sabendo de cada autoconfirmação (FIN-10b CA 8 e 9); nenhum aviso quando sou o único.</summary>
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

    /// <summary>
    /// O par da tela pode ser confirmado por mim agora (FIN-10b CA 11)? A mesma regra do servidor, com as listas já carregadas pela tela
    /// (o servidor confere de novo ao gravar). Devolve também o motivo para a linha bloqueada.
    /// </summary>
    private static (bool Allowed, string? Reason) SelfConfirmView(
        SelfConfirmContext context, BankStatementLine line, FinancialTransaction transaction, ReconciliationConfidence confidence, List<BankStatementLine> pending,
        List<FinancialTransaction> open)
    {
        var window = ReconciliationSuggester.WindowDays;
        var unique = open.Count(t => t.Amount == line.Amount && Math.Abs(t.Date.DayNumber - line.Date.DayNumber) <= window) == 1
            && pending.Count(l => l.Amount == transaction.Amount && Math.Abs(l.Date.DayNumber - transaction.Date.DayNumber) <= window) == 1;
        var refusal = SelfConfirmRules.Refusal(context.Mode, context.IsOwner, context.CanApprove, context.Cap,
            new SelfConfirmPair(1, 1, line.Amount, confidence == ReconciliationConfidence.High, unique, SelfConfirmRules.OutflowOriginAllowed(transaction)));
        return (refusal is null, refusal);
    }
}
