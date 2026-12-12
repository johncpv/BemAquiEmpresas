using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary><see cref="IChannelPayoutReads"/> (MKT-00m1): leituras para a conferência do repasse. Nada é gravado aqui.</summary>
public sealed class ChannelPayoutReads(IFinanceDb db) : IChannelPayoutReads
{
    public async Task<IReadOnlyList<PayoutAccountOption>> AccountsAsync(CancellationToken cancellationToken = default) =>
        await db.BankAccounts.AsNoTracking().Where(a => a.IsActive).OrderBy(a => a.Name)
            .Select(a => new PayoutAccountOption(a.Id, a.Name, a.IsActive)).ToListAsync(cancellationToken);

    public Task<PayoutAccountOption?> FindAccountAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.BankAccounts.AsNoTracking().Where(a => a.Id == id).Select(a => new PayoutAccountOption(a.Id, a.Name, a.IsActive)).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, ChannelReceivableState>> ReceivablesAsync(IReadOnlyCollection<Guid> receivableIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receivableIds);
        if (receivableIds.Count == 0)
        {
            return new Dictionary<Guid, ChannelReceivableState>();
        }

        var rows = await db.Receivables.AsNoTracking().Where(r => r.Origin == DocumentOrigin.MarketplaceOrder && receivableIds.Contains(r.Id))
            .Select(r => new { r.Id, Net = r.NetAmount ?? r.Amount, r.Balance, r.Status }).ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.Id).ToList();
        var settled = (await db.ReceivableSettlements.AsNoTracking().Where(s => ids.Contains(s.ReceivableId) && s.ReversedAt == null)
            .Select(s => s.ReceivableId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        return rows.ToDictionary(r => r.Id, r => new ChannelReceivableState(r.Id, r.Net, r.Balance, settled.Contains(r.Id) || r.Status == ReceivableStatus.Paid));
    }

    public Task<PayoutStatementLine?> StatementLineAsync(Guid bankAccountId, DateOnly from, DateOnly to, decimal amount, CancellationToken cancellationToken = default) =>
        db.BankStatementLines.AsNoTracking()
            .Where(l => l.BankAccountId == bankAccountId && l.Date >= from && l.Date <= to && l.Amount == amount && l.Status != StatementLineStatus.Undone)
            .OrderBy(l => l.Date).ThenBy(l => l.Sequence)
            .Select(l => new PayoutStatementLine(l.Id, l.Date, l.Amount, l.Status == StatementLineStatus.Reconciled)).FirstOrDefaultAsync(cancellationToken);
}
