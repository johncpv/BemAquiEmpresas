using BemAqui.BuildingBlocks.Paging;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.PartnerSettlement;

/// <summary>
/// Financeiro → Liquidações do aplicativo (INT-14a CA 8), com <c>finance.view</c>: os lotes por conta e data, as linhas vigentes com a conta do plano e o centro de custo, a
/// situação pela conciliação (INT-14b: grupo parcial e "Conferido sem extrato") e o aviso de substituição. A correção do conteúdo é o reenvio do lote pelo aplicativo.
/// </summary>
public sealed class SettlementBatchQueries(IFinanceDb db)
{
    public async Task<PagedList<SettlementBatchRow>> ListAsync(Guid? bankAccountId, DateOnly? from, DateOnly? to, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var query = db.SettlementBatches.AsNoTracking().AsQueryable();
        if (bankAccountId is { } account)
        {
            query = query.Where(b => b.BankAccountId == account);
        }

        if (from is { } start)
        {
            query = query.Where(b => b.Date >= start);
        }

        if (to is { } end)
        {
            query = query.Where(b => b.Date <= end);
        }

        var paged = await query.OrderByDescending(b => b.Date).ThenBy(b => b.AppName).ToPagedListAsync(page, cancellationToken);
        var rows = new List<SettlementBatchRow>(paged.Items.Count);
        var accounts = await AccountsAsync(paged.Items.Select(b => b.BankAccountId), cancellationToken);
        foreach (var batch in paged.Items)
        {
            var lines = await CurrentLinesAsync(batch, cancellationToken);
            var (status, _, _) = await StatusAsync(batch, lines, cancellationToken);
            rows.Add(await RowAsync(batch, accounts, status, cancellationToken));
        }

        return new PagedList<SettlementBatchRow>(rows, paged.Page, paged.PageSize, paged.Total);
    }

    public async Task<Result<SettlementBatchDetail>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var batch = await db.SettlementBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
        if (batch is null)
        {
            return Error.NotFound("settlement_batch_not_found", "Lote de liquidação não encontrado.");
        }

        var lines = await CurrentLinesAsync(batch, cancellationToken);
        var (status, reconciled, partial) = await StatusAsync(batch, lines, cancellationToken);

        // CA 5: a linha que entrou na última substituição com lançamento novo "voltou a pendente".
        var earlier = batch.Revision <= 1
            ? new HashSet<Guid>()
            : (await db.SettlementBatchLines.AsNoTracking().Where(l => l.BatchId == batch.Id && l.Revision < batch.Revision).Select(l => l.BankEntryId ?? l.TransferId).ToListAsync(cancellationToken))
                .Where(x => x is not null).Select(x => x!.Value).ToHashSet();
        var accountIds = lines.Where(l => l.AccountId is not null).Select(l => l.AccountId!.Value).Distinct().ToList();
        var centerIds = lines.Where(l => l.CostCenterId is not null).Select(l => l.CostCenterId!.Value).Distinct().ToList();
        var plan = await db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Code + " " + a.Name, cancellationToken);
        var centers = await db.CostCenters.AsNoTracking().Where(c => centerIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var accounts = await AccountsAsync(lines.Where(l => l.CounterBankAccountId is not null).Select(l => l.CounterBankAccountId!.Value).Append(batch.BankAccountId), cancellationToken);
        var rows = lines.Select(l => new SettlementBatchLineRow(
            l.Id, l.Sequence, l.Type, SettlementBatchRules.Labels.GetValueOrDefault(l.Type, l.Type), l.Amount, l.Effect, l.Count, l.ContractExternalId, l.Category, l.Memo,
            l.AccountId is { } a ? plan.GetValueOrDefault(a) : null, l.CostCenterId is { } c ? centers.GetValueOrDefault(c) : null,
            l.CounterBankAccountId is { } k ? accounts.GetValueOrDefault(k).Name : null, reconciled.Contains(l),
            batch.Revision > 1 && (l.BankEntryId ?? l.TransferId) is { } movement && !earlier.Contains(movement), partial.Contains(l))).ToList();
        return new SettlementBatchDetail(await RowAsync(batch, accounts, status, cancellationToken), rows);
    }

    /// <summary>Situação do lote (INT-14b): conciliadas, grupos parciais e a conferência sem extrato.</summary>
    internal async Task<(SettlementBatchStatus Status, HashSet<SettlementBatchLine> Reconciled, HashSet<SettlementBatchLine> Partial)> StatusAsync(
        SettlementBatch batch, List<SettlementBatchLine> lines, CancellationToken ct)
    {
        var reconciled = await SettlementBatchService.ReconciledAsync(db, batch.BankAccountId, lines, ct);
        var partial = await SettlementBatchService.PartialAsync(db, batch.BankAccountId, lines, ct);
        // A conferência sem extrato só vale enquanto a conta de gateway não tiver extrato no dia: chegou o extrato, o lote volta a "Recebido" (concilie pelo
        // extrato), para a conferência não esconder uma divergência.
        var checkedWithout = batch.IsCheckedWithoutStatement && await GatewayWithoutStatementAsync(batch, await KindAsync(batch.BankAccountId, ct), ct);
        return (SettlementBatchRules.StatusOf(lines.Count, reconciled.Count, partial.Count, checkedWithout), reconciled, partial);
    }

    private Task<BankAccountKind> KindAsync(Guid bankAccountId, CancellationToken ct) =>
        db.BankAccounts.AsNoTracking().IgnoreQueryFilters().Where(a => a.Id == bankAccountId).Select(a => a.Kind).FirstOrDefaultAsync(ct);

    internal Task<List<SettlementBatchLine>> CurrentLinesAsync(SettlementBatch batch, CancellationToken ct) =>
        db.SettlementBatchLines.AsNoTracking().Where(l => l.BatchId == batch.Id && l.Revision == batch.Revision).OrderBy(l => l.Sequence).ToListAsync(ct);

    /// <summary>INT-14b CA 6: a conta é de gateway e não tem nenhuma linha de extrato no dia do lote.</summary>
    internal async Task<bool> GatewayWithoutStatementAsync(SettlementBatch batch, BankAccountKind kind, CancellationToken ct) =>
        kind == BankAccountKind.Gateway
        && !await db.BankStatementLines.AnyAsync(l => l.BankAccountId == batch.BankAccountId && l.Date == batch.Date && l.Status != StatementLineStatus.Undone, ct);

    private async Task<Dictionary<Guid, (string Name, BankAccountKind Kind)>> AccountsAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return (await db.BankAccounts.AsNoTracking().IgnoreQueryFilters().Where(a => list.Contains(a.Id)).Select(a => new { a.Id, a.Name, a.Kind }).ToListAsync(ct))
            .ToDictionary(a => a.Id, a => (a.Name, a.Kind));
    }

    private async Task<SettlementBatchRow> RowAsync(SettlementBatch b, Dictionary<Guid, (string Name, BankAccountKind Kind)> accounts, SettlementBatchStatus status, CancellationToken ct)
    {
        var account = accounts.TryGetValue(b.BankAccountId, out var found) ? found : (Name: string.Empty, Kind: BankAccountKind.Bank);
        return new(b.Id, b.AppName, b.ExternalId, b.BankAccountId, account.Name, b.Date, b.TotalIn, b.TotalOut, b.Net, b.LineCount, status, b.Revision, b.ReceivedAt, b.ReplacedAt,
            b.CheckedWithoutStatementAt, b.CheckedWithoutStatementReason, await GatewayWithoutStatementAsync(b, account.Kind, ct), b.Version);
    }
}
