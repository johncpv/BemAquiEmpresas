using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// Fluxo de caixa por centro de custo (FIN-11 CA 3). A transação não tem centro: ele vem do documento de origem, conferido no banco
/// (<c>EXISTS</c> por id, sem carregar documento): o título a receber, o título a pagar (pagamento de OP) ou o lançamento bancário; sem
/// documento, a transação é "Sem centro de custo". Transferência entre contas não é de nenhum centro e sai com o filtro. O saldo de partida
/// das contas também não é de centro: com o filtro, a série parte de zero e o saldo é o acumulado do que entrou e saiu no centro.
/// </summary>
public sealed partial class CashFlowService
{
    /// <summary>As transações das contas; com filtro, só as do centro (e nunca as transferências).</summary>
    internal IQueryable<FinancialTransaction> TransactionsOf(IReadOnlyCollection<Guid> accountIds, CostCenterFilter? filter)
    {
        var ids = accountIds.ToList();
        var query = db.FinancialTransactions.AsNoTracking().Where(t => ids.Contains(t.BankAccountId));
        if (filter is null)
        {
            return query;
        }

        var centers = filter.Ids.ToList();
        var none = filter.IncludesNone;
        return query.Where(t => t.TransferId == null && (
            (t.ReceivableId != null && db.Receivables.Any(r => r.Id == t.ReceivableId && ((r.CostCenterId == null && none) || (r.CostCenterId != null && centers.Contains(r.CostCenterId.Value)))))
            || (t.ReceivableId == null && t.PayableId != null
                && db.Payables.Any(p => p.Id == t.PayableId && ((p.CostCenterId == null && none) || (p.CostCenterId != null && centers.Contains(p.CostCenterId.Value)))))
            || (t.ReceivableId == null && t.PayableId == null && t.BankEntryId != null
                && db.BankEntries.Any(e => e.Id == t.BankEntryId && ((e.CostCenterId == null && none) || (e.CostCenterId != null && centers.Contains(e.CostCenterId.Value)))))
            || (t.ReceivableId == null && t.PayableId == null && t.BankEntryId == null && none)));
    }
}
