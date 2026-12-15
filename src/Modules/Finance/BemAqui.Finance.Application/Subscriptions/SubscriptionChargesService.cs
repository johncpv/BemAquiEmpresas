using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// Os títulos da assinatura para o ciclo de vida (REC-01e), atrás do <see cref="ISubscriptionCharges"/> e do <see cref="IOverdueReader"/>: o Commercial pede,
/// o Finance lê e grava as suas tabelas na transação de quem chama (sem <c>SaveChanges</c> aqui). O cancelamento de título segue a FIN-01 (sem baixa ativa,
/// motivo, quem e quando) e pede o cancelamento do boleto ao job da BNK-01b; o Inter nunca é chamado aqui.
/// </summary>
public sealed class SubscriptionChargesService(
    IFinanceDb db, SubscriptionSettingsService settings, BillingSlipReactions slips, INumberSequence numbers, IEventPublisher events, ICurrentUser currentUser,
    TimeProvider clock) : ISubscriptionCharges, IOverdueReader, ISubscriptionTitles
{
    public const string HasSettlementMessage = "Tem baixa: não é cancelado. Fale com o financeiro.";
    public const string SlipPaidMessage = "O boleto foi pago: não é cancelado. Fale com o financeiro.";

    private static readonly SubscriptionInvoiceKind[] MonthlyKinds = [SubscriptionInvoiceKind.Regular, SubscriptionInvoiceKind.Prorated];

    public async Task<IReadOnlyList<SubscriptionChargeInfo>> ChargesAfterAsync(Guid subscriptionId, DateOnly afterCompetence, CancellationToken cancellationToken = default) =>
        (await InfoAsync(db.SubscriptionInvoices.Where(i => i.SubscriptionId == subscriptionId && i.Competence > afterCompetence && MonthlyKinds.Contains(i.Kind)
            && i.ReceivableId != null), cancellationToken)).Where(c => c.Status != ReceivableStatus.Cancelled).ToList();

    public async Task<IReadOnlyList<SubscriptionChargeInfo>> OpenChargesAsync(Guid subscriptionId, CancellationToken cancellationToken = default) =>
        (await InfoAsync(db.SubscriptionInvoices.Where(i => i.SubscriptionId == subscriptionId && MonthlyKinds.Contains(i.Kind) && i.ReceivableId != null), cancellationToken))
        .Where(c => c.Status is ReceivableStatus.Open or ReceivableStatus.PartiallyPaid).ToList();

    public async Task<IReadOnlyList<SubscriptionChargeInfo>> CancelAfterAsync(Guid subscriptionId, DateOnly afterCompetence, string reason, CancellationToken cancellationToken = default)
    {
        var charges = await ChargesAfterAsync(subscriptionId, afterCompetence, cancellationToken);
        var cancellable = charges.Where(c => c.Blocker is null).ToList();
        if (cancellable.Count == 0)
        {
            return [];
        }

        var ids = cancellable.Select(c => c.ReceivableId).ToList();
        var receivables = await db.Receivables.Where(r => ids.Contains(r.Id)).ToListAsync(cancellationToken);
        foreach (var receivable in receivables)
        {
            await CancelAsync(receivable, reason, cancellationToken);
        }

        return cancellable;
    }

    public Task<Guid?> RevenueAccountAsync(CancellationToken cancellationToken = default) => settings.RevenueAccountAsync(cancellationToken);

    public Task<bool> HasExtraAsync(Guid subscriptionId, DateOnly competence, bool isFee, CancellationToken cancellationToken = default)
    {
        var kind = isFee ? SubscriptionInvoiceKind.Fee : SubscriptionInvoiceKind.Difference;
        var month = SubscriptionSchedule.CompetenceOf(competence);
        return db.SubscriptionInvoices.AnyAsync(i => i.SubscriptionId == subscriptionId && i.Competence == month && i.Kind == kind, cancellationToken);
    }

    public async Task<Result<Guid>> IssueExtraAsync(SubscriptionExtraCharge charge, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(charge);
        if (charge.Amount <= 0)
        {
            return Error.Validation("subscription_extra_amount", "O valor do título precisa ser maior que zero.");
        }

        var month = SubscriptionSchedule.CompetenceOf(charge.Competence);
        if (await HasExtraAsync(charge.SubscriptionId, month, charge.IsFee, cancellationToken))
        {
            return Error.Conflict("subscription_extra_exists", charge.IsFee
                ? "A multa desta competência já foi gerada antes. Para cobrar de novo, lance o título pelo Financeiro."
                : "A diferença desta competência já foi gerada.");
        }

        var now = clock.GetUtcNow();
        var amount = Math.Round(charge.Amount, 2, MidpointRounding.AwayFromZero);
        var invoice = SubscriptionInvoice.Extra(charge.SubscriptionId, charge.PartyId, month, charge.IsFee, amount, charge.DueDate, now);
        var description = charge.Description.Trim();
        var receivable = new Receivable
        {
            Number = await numbers.NextAsync(ReceivableService.DocType, cancellationToken), PartyId = charge.PartyId,
            Description = description.Length > 200 ? description[..200] : description, AccountId = charge.RevenueAccountId, Amount = amount,
            IssueDate = BemAqui.BuildingBlocks.Time.BusinessTime.Today(clock), DueDate = charge.DueDate, Status = ReceivableStatus.Open, Origin = DocumentOrigin.Subscription,
            OriginId = invoice.Id, CreatedAt = now,
        };
        invoice.ReceivableId = receivable.Id;
        db.SubscriptionInvoices.Add(invoice);
        db.Receivables.Add(receivable);
        // O boleto com Pix e o e-mail saem como na mensalidade (REC-01b), pelo consumidor do evento, depois do commit.
        events.Publish(new SubscriptionInvoiceIssued(invoice.Id, charge.SubscriptionId, receivable.Id));
        return receivable.Id;
    }

    public async Task<IReadOnlyList<DateOnly>> BilledMonthsAsync(Guid subscriptionId, DateOnly from, DateOnly until, CancellationToken cancellationToken = default)
    {
        var start = SubscriptionSchedule.CompetenceOf(from);
        var end = SubscriptionSchedule.CompetenceOf(until);
        return await db.SubscriptionInvoices.AsNoTracking()
            .Where(i => i.SubscriptionId == subscriptionId && i.Competence >= start && i.Competence < end && MonthlyKinds.Contains(i.Kind) && i.ReceivableId != null)
            .Join(db.Receivables.AsNoTracking().Where(r => r.Status != ReceivableStatus.Cancelled), i => i.ReceivableId, r => r.Id, (i, r) => i.Competence)
            .Distinct().OrderBy(c => c).ToListAsync(cancellationToken);
    }

    public async Task<Result> CancelFeeAsync(Guid subscriptionId, DateOnly competence, string reason, CancellationToken cancellationToken = default)
    {
        var month = SubscriptionSchedule.CompetenceOf(competence);
        var receivableId = await db.SubscriptionInvoices.AsNoTracking()
            .Where(i => i.SubscriptionId == subscriptionId && i.Competence == month && i.Kind == SubscriptionInvoiceKind.Fee).Select(i => i.ReceivableId).FirstOrDefaultAsync(cancellationToken);
        if (receivableId is not { } id)
        {
            return Result.Success();
        }

        var found = await InfoAsync(db.SubscriptionInvoices.Where(i => i.ReceivableId == id), cancellationToken);
        var info = found.Count > 0 ? found[0] : null;
        if (info is null || info.Status == ReceivableStatus.Cancelled)
        {
            return Result.Success();
        }

        if (info.Blocker is { } blocker)
        {
            return Error.Conflict("subscription_fee_settled", $"O título da multa {info.Number} — {blocker}");
        }

        var receivable = await db.Receivables.FirstAsync(r => r.Id == id, cancellationToken);
        await CancelAsync(receivable, reason, cancellationToken);
        return Result.Success();
    }

    public async Task<IReadOnlyList<SubscriptionOverdue>> OverdueAsync(IReadOnlyCollection<Guid> subscriptionIds, DateOnly dueBefore, CancellationToken cancellationToken = default)
    {
        if (subscriptionIds.Count == 0)
        {
            return [];
        }

        // Um parâmetro só (array): com milhares de assinaturas (painel da REC-01f), a lista expandida em parâmetros pesa no SQL e no plano.
        var ids = subscriptionIds.Distinct().ToArray();
        var rows = await db.SubscriptionInvoices.AsNoTracking().Where(i => EF.Parameter(ids).Contains(i.SubscriptionId) && MonthlyKinds.Contains(i.Kind) && i.ReceivableId != null)
            .Join(db.Receivables.AsNoTracking().Where(r => (r.Status == ReceivableStatus.Open || r.Status == ReceivableStatus.PartiallyPaid) && r.DueDate != null && r.DueDate < dueBefore),
                i => i.ReceivableId, r => r.Id, (i, r) => new { i.SubscriptionId, Due = r.DueDate!.Value, Balance = r.Amount - r.PaidAmount })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.SubscriptionId).Select(g => new SubscriptionOverdue(g.Key, g.Min(r => r.Due), g.Count(), g.Sum(r => r.Balance))).ToList();
    }

    public async Task<IReadOnlyList<SubscriptionTitle>> TitlesAsync(Guid partyId, IReadOnlyCollection<Guid> subscriptionIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subscriptionIds);
        if (subscriptionIds.Count == 0)
        {
            return [];
        }

        var ids = subscriptionIds.Distinct().Take(5_000).ToArray();
        var rows = await db.SubscriptionInvoices.AsNoTracking().Where(i => i.PartyId == partyId && EF.Parameter(ids).Contains(i.SubscriptionId) && i.ReceivableId != null)
            .Join(db.Receivables.AsNoTracking(), i => i.ReceivableId, r => r.Id, (i, r) => new { r.Id, i.SubscriptionId, i.Competence, i.Kind, r.Status, r.DueDate, r.Amount, r.PaidAmount })
            .OrderBy(x => x.Competence).ThenBy(x => x.Id).Take(5_000).ToListAsync(cancellationToken);
        return rows.Select(r => new SubscriptionTitle(r.Id, r.SubscriptionId, r.Competence, r.Kind.ToString(), r.Status, r.DueDate, r.Amount, r.PaidAmount)).ToList();
    }

    /// <summary>FIN-01: o título vira cancelado com motivo, quem e quando; o boleto aberto ganha o pedido de cancelamento (BNK-01b, job).</summary>
    private async Task CancelAsync(Receivable receivable, string reason, CancellationToken ct)
    {
        receivable.Status = ReceivableStatus.Cancelled;
        receivable.CancelReason = reason.Length > 500 ? reason[..500] : reason;
        receivable.CancelledAt = clock.GetUtcNow();
        receivable.CancelledBy = currentUser.UserId;
        await slips.RequestCancelAsync(receivable, BillingSlipCancelReason.ReceivableCancelled, ct);
    }

    /// <summary>Os títulos das cobranças, com o motivo de não poder cancelar: baixa ativa, boleto pago, já cancelado.</summary>
    private async Task<IReadOnlyList<SubscriptionChargeInfo>> InfoAsync(IQueryable<SubscriptionInvoice> invoices, CancellationToken ct)
    {
        var rows = await invoices.AsNoTracking().Join(db.Receivables.AsNoTracking(), i => i.ReceivableId, r => r.Id, (i, r) => new
            {
                r.Id, r.Number, i.Competence, r.Amount, r.PaidAmount, r.DueDate, r.Status, r.BillingSlipId,
            })
            .OrderBy(x => x.Competence).ThenBy(x => x.Number).ToListAsync(ct);
        if (rows.Count == 0)
        {
            return [];
        }

        var ids = rows.Select(r => r.Id).ToList();
        var settled = (await db.ReceivableSettlements.AsNoTracking().Where(s => ids.Contains(s.ReceivableId) && s.ReversedAt == null).Select(s => s.ReceivableId).ToListAsync(ct))
            .ToHashSet();
        var slipIds = rows.Where(r => r.BillingSlipId != null).Select(r => r.BillingSlipId!.Value).ToList();
        var paidSlips = (await db.BillingSlips.AsNoTracking()
                .Where(s => slipIds.Contains(s.Id) && (s.Status == BillingSlipStatus.Paid || s.Status == BillingSlipStatus.PaidPendingReview)).Select(s => s.Id).ToListAsync(ct))
            .ToHashSet();
        return rows.Select(r =>
        {
            string? blocker = r.Status switch
            {
                ReceivableStatus.Cancelled => "Já cancelado.",
                _ when r.Status == ReceivableStatus.Paid || r.PaidAmount > 0 || settled.Contains(r.Id) => HasSettlementMessage,
                _ when r.BillingSlipId is { } slip && paidSlips.Contains(slip) => SlipPaidMessage,
                _ => null,
            };
            return new SubscriptionChargeInfo(r.Id, r.Number, r.Competence, r.Amount, r.Amount - r.PaidAmount, r.DueDate, r.Status, r.BillingSlipId is not null, blocker);
        }).ToList();
    }
}
