using BemAqui.BuildingBlocks.Integration;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.PartnerHealth;

/// <summary>
/// Parte do Financeiro na evidência do checklist de homologação (INT-17, itens 4, 5 e 6): títulos enviados e alterados (o cancelamento vem da idempotência); lotes enviados, substituídos
/// e com <c>ajuste</c>; fechamentos recusados e aceitos. Só leitura, pelo <c>client_id</c> do aplicativo; nenhum valor sai daqui.
/// </summary>
public sealed class PartnerFinanceEvidence(IFinanceDb db) : IPartnerEvidenceSource
{
    public const string ReceivablesRoute = "PUT /api/v1/integration/receivables/{externalId}";
    public const string BatchesRoute = "POST /api/v1/integration/settlement-batches";
    public const string ClosingsRoute = "POST /api/v1/integration/period-closings";

    public async Task<IReadOnlyList<PartnerEvidence>> CollectAsync(string clientId, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        var facts = new List<PartnerEvidence>();
        void Add(string code, DateTimeOffset? at, string detail)
        {
            if (at is { } value)
            {
                facts.Add(new PartnerEvidence(code, value, detail));
            }
        }

        var titles = db.PartnerReceivables.AsNoTracking().Where(p => p.ClientId == clientId);
        Add(PartnerEvidenceCodes.ReceivableSent, await titles.Where(p => p.CreatedAt >= since).MaxAsync(p => (DateTimeOffset?)p.CreatedAt, cancellationToken), ReceivablesRoute);
        Add(PartnerEvidenceCodes.ReceivableAltered, await titles.Where(p => p.Revision > 1 && p.UpdatedAt >= since).MaxAsync(p => (DateTimeOffset?)p.UpdatedAt, cancellationToken),
            ReceivablesRoute + " (versão 2 ou mais)");
        Add(PartnerEvidenceCodes.ReceivablePendingApproval, await db.PartnerPendingOperations.AsNoTracking().Where(o => o.ClientId == clientId && o.RequestedAt >= since)
            .MaxAsync(o => (DateTimeOffset?)o.RequestedAt, cancellationToken), ReceivablesRoute + " (acima do teto, aguardando aprovação)");
        // O cancelamento (item 4) não sai daqui: título cancelado por pessoa no Financeiro não prova a chamada do aplicativo (B2 da revisão). A evidência é o
        // registro de idempotência da rota de cancelamento do aplicativo (SharedPartnerEvidenceSource).

        var batches = db.SettlementBatches.AsNoTracking().Where(b => b.ClientId == clientId);
        Add(PartnerEvidenceCodes.BatchSent, await batches.Where(b => b.ReceivedAt >= since).MaxAsync(b => (DateTimeOffset?)b.ReceivedAt, cancellationToken), BatchesRoute);
        Add(PartnerEvidenceCodes.BatchReplaced, await batches.Where(b => b.ReplacedAt != null && b.ReplacedAt >= since).MaxAsync(b => b.ReplacedAt, cancellationToken),
            BatchesRoute + " (lote substituído)");
        Add(PartnerEvidenceCodes.BatchAdjustment, await (from l in db.SettlementBatchLines.AsNoTracking()
                                                         join b in batches on l.BatchId equals b.Id
                                                         where l.Type == SettlementBatchRules.Adjustment && l.CreatedAt >= since
                                                         select (DateTimeOffset?)l.CreatedAt).MaxAsync(cancellationToken), BatchesRoute + " (linha ajuste)");

        var closings = db.PartnerPeriodClosings.AsNoTracking().Where(c => c.ClientId == clientId);
        var rejected = await closings.Where(c => c.Status == PartnerClosingStatus.Rejected && c.ReceivedAt >= since)
            .MaxAsync(c => (DateTimeOffset?)(c.DecidedAt ?? c.ReceivedAt), cancellationToken);
        var refusedOnArrival = await db.PartnerClosingRefusals.AsNoTracking().Where(r => r.ClientId == clientId && r.ReceivedAt >= since)
            .MaxAsync(r => (DateTimeOffset?)r.ReceivedAt, cancellationToken);
        Add(PartnerEvidenceCodes.ClosingRefused, Latest(rejected, refusedOnArrival), ClosingsRoute + " (fechamento recusado)");
        Add(PartnerEvidenceCodes.ClosingAccepted, await closings.Where(c => c.Status == PartnerClosingStatus.Accepted && c.ReceivedAt >= since)
            .MaxAsync(c => (DateTimeOffset?)(c.DecidedAt ?? c.ReceivedAt), cancellationToken), ClosingsRoute + " (fechamento aceito)");
        return facts;
    }

    private static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset? b) => a is null ? b : b is null ? a : a > b ? a : b;
}
