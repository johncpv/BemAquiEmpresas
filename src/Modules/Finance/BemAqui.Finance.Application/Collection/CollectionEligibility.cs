using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// Quem pode receber lembrete (FIN-09 CA 3, 5 e 6), conferido ao montar a lista e de novo no envio (<see cref="CollectionReminderGuard"/>):
/// título <c>Open</c>/<c>PartiallyPaid</c> com saldo, de origem <c>Manual</c> ou <c>Contract</c> (implantação fora); nunca com boleto
/// <c>Paid</c> ou <c>PaidPendingReview</c>, com baixa registrada desde as 00:00 do dia, nem com a cobrança pausada (do título ou do cliente). Mensalidade de assinatura (REC-01b) só com boleto <c>Issued</c>, com a cobrança
/// <c>Billed</c> ou com o "Enviar sem boleto" já feito: a régua nunca cobra o que o cliente ainda não recebeu.
/// </summary>
public sealed class CollectionEligibility(IFinanceDb db, TimeProvider clock)
{
    public const string PaidReason = "Título já pago";
    public const string CancelledReason = "Título cancelado";
    public const string NotOpenReason = "Título fora da cobrança";
    public const string OpeningReason = "Título de implantação: fora da régua";
    public const string SlipPaidReason = "Boleto pago aguardando conferência";
    public const string SettledTodayReason = "Baixa registrada hoje";
    public const string PausedReason = "Cobrança pausada";
    public const string NoSlipReason = "Sem boleto";
    public const string ManualCollectionReason = "Mensalidade migrada: cobrança manual";
    public const string AppCollectsReason = "Cobrança feita pelo aplicativo";
    public const string ReissuingReason = "Boleto do aplicativo em reemissão";

    /// <summary>INT-18 CA 27 (P1): o aplicativo informou o recebimento (ou outra operação) acima do teto; até a decisão, a régua não lembra o cliente.</summary>
    public const string AwaitingAppReason = "Recebimento informado pelo aplicativo aguardando aprovação";

    /// <summary>O mesmo código de <c>PartnerReceivableService.PendingRefused</c> (o serviço fica em outro namespace do módulo).</summary>
    private const string RefusedPending = PartnerReceivables.PartnerReceivableService.PendingRefused;

    /// <summary>O que barra o lembrete de vários títulos (uma consulta por regra).</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> BlockedAsync(IReadOnlyCollection<Receivable> receivables, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receivables);
        var result = new Dictionary<Guid, string>();
        if (receivables.Count == 0)
        {
            return result;
        }

        var today = BusinessTime.Today(clock);
        var since = BusinessTime.StartOfDayUtc(today);
        var ids = receivables.Select(r => r.Id).ToList();
        var parties = receivables.Select(r => r.PartyId).Distinct().ToList();
        var slipPaid = (await db.BillingSlips.AsNoTracking()
            .Where(s => ids.Contains(s.ReceivableId) && (s.Status == BillingSlipStatus.Paid || s.Status == BillingSlipStatus.PaidPendingReview))
            .Select(s => new { s.ReceivableId, s.Status }).ToListAsync(cancellationToken)).ToLookup(s => s.ReceivableId);
        var settledToday = (await db.ReceivableSettlements.AsNoTracking().Where(s => ids.Contains(s.ReceivableId) && s.ReversedAt == null && s.CreatedAt >= since)
            .Select(s => s.ReceivableId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        var pauses = await db.CollectionPauses.AsNoTracking()
            .Where(p => p.ResumedAt == null && p.From <= today && (p.Until == null || p.Until >= today)
                && ((p.ReceivableId != null && ids.Contains(p.ReceivableId.Value)) || (p.PartyId != null && parties.Contains(p.PartyId.Value))))
            .Select(p => new { p.ReceivableId, p.PartyId }).ToListAsync(cancellationToken);
        var pausedReceivables = pauses.Where(p => p.ReceivableId != null).Select(p => p.ReceivableId!.Value).ToHashSet();
        var pausedParties = pauses.Where(p => p.PartyId != null).Select(p => p.PartyId!.Value).ToHashSet();
        var subscriptionIds = receivables.Where(r => r.Origin == DocumentOrigin.Subscription).Select(r => r.Id).ToList();
        var withoutSlip = await WithoutSlipAsync(subscriptionIds, cancellationToken);
        // INT-08a: título do aplicativo só entra na régua com a cobrança do ERP (collection: erp) e o boleto emitido; com collection: none, quem cobra é o aplicativo.
        var partnerIds = receivables.Where(r => r.Origin == DocumentOrigin.PartnerApp).Select(r => r.Id).ToList();
        var partnerRows = partnerIds.Count == 0 ? [] : await db.PartnerReceivables.AsNoTracking().Where(p => partnerIds.Contains(p.ReceivableId))
            .Select(p => new { p.ReceivableId, p.Collection, p.ReissuePending, p.CollectionPending }).ToListAsync(cancellationToken);
        var appCollects = partnerRows.Where(p => p.Collection != PartnerReceivable.CollectionErp).Select(p => p.ReceivableId).ToHashSet();
        var awaitingApp = partnerIds.Count == 0 ? [] : (await db.PartnerPendingOperations.AsNoTracking()
            .Where(o => partnerIds.Contains(o.ReceivableId) && o.Status == PartnerOperationStatuses.Pending).Select(o => o.ReceivableId).Distinct()
            .ToListAsync(cancellationToken)).ToHashSet();
        // Revisão de segurança (M1): título erp com o boleto sendo reemitido, ou com a reemissão recusada e o boleto de valor ou vencimento antigo, fica fora da régua.
        var erpRows = partnerRows.Where(p => p.Collection == PartnerReceivable.CollectionErp).ToList();
        var reissuing = erpRows.Where(p => p.ReissuePending).Select(p => p.ReceivableId).ToHashSet();
        var refusedIds = erpRows.Where(p => !p.ReissuePending && p.CollectionPending == RefusedPending).Select(p => p.ReceivableId).ToList();
        if (refusedIds.Count > 0)
        {
            var byId = receivables.DistinctBy(r => r.Id).ToDictionary(r => r.Id);
            var refusedSlips = await db.BillingSlips.AsNoTracking().Where(s => refusedIds.Contains(s.ReceivableId) && s.Status == BillingSlipStatus.Issued).ToListAsync(cancellationToken);
            reissuing.UnionWith(refusedSlips.Where(s => PartnerReceivables.PartnerReceivableRules.SlipOutdated(byId[s.ReceivableId], s)).Select(s => s.ReceivableId));
        }

        withoutSlip.UnionWith(await WithoutIssuedSlipAsync(partnerIds.Where(id => !appCollects.Contains(id)).ToList(), cancellationToken));
        // REC-01c CA 5: competência migrada com "Manter e não enviar nada": a régua não lembra o cliente deste título.
        var manual = (await db.SubscriptionInvoices.AsNoTracking()
            .Where(i => i.ReceivableId != null && ids.Contains(i.ReceivableId.Value) && i.Status == SubscriptionInvoiceStatus.Migrated && i.CollectManually)
            .Select(i => i.ReceivableId!.Value).ToListAsync(cancellationToken)).ToHashSet();

        foreach (var r in receivables)
        {
            var reason = StateReason(r)
                ?? (slipPaid[r.Id].Any(s => s.Status == BillingSlipStatus.PaidPendingReview) ? SlipPaidReason : slipPaid[r.Id].Any() ? PaidReason : null)
                ?? (settledToday.Contains(r.Id) ? SettledTodayReason : null)
                ?? (pausedReceivables.Contains(r.Id) || pausedParties.Contains(r.PartyId) ? PausedReason : null)
                ?? (awaitingApp.Contains(r.Id) ? AwaitingAppReason : null)
                ?? (appCollects.Contains(r.Id) ? AppCollectsReason : null)
                ?? (reissuing.Contains(r.Id) ? ReissuingReason : null)
                ?? (withoutSlip.Contains(r.Id) ? NoSlipReason : null)
                ?? (manual.Contains(r.Id) ? ManualCollectionReason : null);
            if (reason is not null)
            {
                result[r.Id] = reason;
            }
        }

        return result;
    }

    /// <summary>
    /// Mensalidades sem boleto (revisão da REC-01b): nem boleto <c>Issued</c>, nem a cobrança <c>Billed</c>, nem o envio manual sem boleto (<c>NoticeSentAt</c>).
    /// </summary>
    private async Task<HashSet<Guid>> WithoutSlipAsync(List<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var issued = await db.BillingSlips.AsNoTracking().Where(s => ids.Contains(s.ReceivableId) && s.Status == BillingSlipStatus.Issued)
            .Select(s => s.ReceivableId).Distinct().ToListAsync(ct);
        var released = await db.SubscriptionInvoices.AsNoTracking()
            .Where(i => i.ReceivableId != null && ids.Contains(i.ReceivableId.Value) && (i.Status == SubscriptionInvoiceStatus.Billed || i.NoticeSentAt != null))
            .Select(i => i.ReceivableId!.Value).ToListAsync(ct);
        var result = ids.ToHashSet();
        result.ExceptWith(issued);
        result.ExceptWith(released);
        return result;
    }

    /// <summary>Títulos sem boleto <c>Issued</c> (INT-08a): a régua nunca cobra o que o cliente ainda não recebeu.</summary>
    private async Task<HashSet<Guid>> WithoutIssuedSlipAsync(List<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var issued = await db.BillingSlips.AsNoTracking().Where(s => ids.Contains(s.ReceivableId) && s.Status == BillingSlipStatus.Issued).Select(s => s.ReceivableId).Distinct().ToListAsync(ct);
        var result = ids.ToHashSet();
        result.ExceptWith(issued);
        return result;
    }

    /// <summary>O que barra o lembrete de um título, relido do banco agora (a guarda do envio); título sumido: fora da cobrança.</summary>
    public async Task<string?> ReasonAsync(Guid receivableId, CancellationToken cancellationToken = default)
    {
        var receivable = await db.Receivables.AsNoTracking().FirstOrDefaultAsync(r => r.Id == receivableId, cancellationToken);
        if (receivable is null)
        {
            return NotOpenReason;
        }

        return (await BlockedAsync([receivable], cancellationToken)).GetValueOrDefault(receivable.Id);
    }

    /// <summary>Situação do próprio título (sem consulta).</summary>
    public static string? StateReason(Receivable receivable)
    {
        ArgumentNullException.ThrowIfNull(receivable);
        return receivable.Status switch
        {
            ReceivableStatus.Paid => PaidReason,
            ReceivableStatus.Cancelled => CancelledReason,
            ReceivableStatus.Open or ReceivableStatus.PartiallyPaid when receivable.Balance <= 0 => PaidReason,
            ReceivableStatus.Open or ReceivableStatus.PartiallyPaid when receivable.DueDate is null => NotOpenReason,
            ReceivableStatus.Open or ReceivableStatus.PartiallyPaid => CollectionRules.OriginCovered(receivable.Origin) ? null : OpeningReason,
            _ => NotOpenReason,
        };
    }
}
