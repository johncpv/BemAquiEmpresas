using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.PartnerSettlement;

/// <summary>
/// Somas dos lotes de liquidação (INT-14a) para o fechamento de competência (INT-09a, CA 5b e 6). Só as linhas vigentes (sem <c>superseded_at</c>: o reenvio do lote
/// substitui as anteriores) dos lotes do próprio aplicativo; somado no banco. Sem lote do aplicativo no período, devolve null ("Sem lotes para conferir").
/// </summary>
public sealed class SettlementLedgerTotals(IFinanceDb db) : IPartnerSettlementTotals
{
    public async Task<PartnerMonthCashTotals?> MonthCashTotalsAsync(Guid appId, DateOnly competence, CancellationToken cancellationToken = default)
    {
        var (start, end) = Month(competence);
        var batches = db.SettlementBatches.AsNoTracking().Where(b => b.AppId == appId && b.Date >= start && b.Date < end);
        if (!await batches.AnyAsync(cancellationToken))
        {
            return null;
        }

        string[] types = [SettlementBatchRules.Receipt, SettlementBatchRules.ThirdPartyPayout, SettlementBatchRules.GatewayFee];
        var sums = await (from line in db.SettlementBatchLines.AsNoTracking()
                          join batch in batches on line.BatchId equals batch.Id
                          where line.SupersededAt == null && types.Contains(line.Type)
                          group line by line.Type into g
                          select new { Type = g.Key, Total = g.Sum(l => l.Amount) }).ToDictionaryAsync(g => g.Type, g => g.Total, StringComparer.Ordinal, cancellationToken);
        return new PartnerMonthCashTotals(
            sums.GetValueOrDefault(SettlementBatchRules.Receipt), sums.GetValueOrDefault(SettlementBatchRules.ThirdPartyPayout), sums.GetValueOrDefault(SettlementBatchRules.GatewayFee));
    }

    public async Task<IReadOnlyDictionary<string, decimal>?> AdvanceTopupsUntilAsync(Guid appId, IReadOnlyCollection<string> contractExternalIds, DateOnly competence,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contractExternalIds);
        var (_, end) = Month(competence);
        var batches = db.SettlementBatches.AsNoTracking().Where(b => b.AppId == appId && b.Date < end);
        if (!await batches.AnyAsync(cancellationToken))
        {
            return null;
        }

        var ids = contractExternalIds.Distinct(StringComparer.Ordinal).ToList();
        var sums = await (from line in db.SettlementBatchLines.AsNoTracking()
                          join batch in batches on line.BatchId equals batch.Id
                          where line.SupersededAt == null && line.Type == SettlementBatchRules.CustomerAdvance && line.ContractExternalId != null
                              && ids.Contains(line.ContractExternalId)
                          group line by line.ContractExternalId into g
                          select new { ContractExternalId = g.Key!, Total = g.Sum(l => l.Amount) }).ToListAsync(cancellationToken);

        // O banco compara pela colação; aqui vale a comparação exata (Ordinal) do externalId.
        var result = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var row in sums.Where(r => ids.Contains(r.ContractExternalId, StringComparer.Ordinal)))
        {
            result[row.ContractExternalId] = result.GetValueOrDefault(row.ContractExternalId) + row.Total;
        }

        return result;
    }

    private static (DateOnly Start, DateOnly End) Month(DateOnly competence)
    {
        var start = new DateOnly(competence.Year, competence.Month, 1);
        return (start, start.AddMonths(1));
    }
}
