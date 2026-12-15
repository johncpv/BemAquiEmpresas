using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

public sealed partial class ReceivableService
{
    /// <summary>
    /// Baixa do título já liquidado pelo aplicativo parceiro (INT-08b, origem <see cref="SettlementSource.PartnerApp"/>): o saldo inteiro na conta da <c>accountKey</c>,
    /// na data paga, pelo mesmo caminho da FIN-01 (invariante <c>paid_amount = Σ baixas</c>, transação de entrada pendente de conciliação e <c>ReceivableSettled</c>),
    /// sem gravar: quem chama grava junto com o título, na mesma transação, e já conferiu valor, data e período. Sem juros, multa nem desconto. O estorno pede
    /// <c>finance.approve</c> e o 2FA de novo, como a baixa do banco (CA 4).
    /// </summary>
    public async Task<Result<ReceivableSettlement>> SettleFromPartnerAppAsync(Receivable receivable, Guid bankAccountId, DateOnly date, string appName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receivable);
        if (!receivable.IsOpen || receivable.PaidAmount > 0)
        {
            return NotOpen(receivable);
        }

        var account = await db.BankAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == bankAccountId, cancellationToken);
        if (account is null || !account.IsActive)
        {
            return Invalid("settlement.accountKey", "A conta financeira da chave está inativa no ERP.");
        }

        if (date > Today)
        {
            return Invalid("settlement.paidOn", "A data do recebimento não pode ser futura.");
        }

        if (account.OpeningDate is { } opening && date < opening)
        {
            return Invalid("settlement.paidOn", $"A data do recebimento é anterior ao saldo inicial da conta ({opening:dd/MM/yyyy}).");
        }

        var now = clock.GetUtcNow();
        var amount = receivable.Balance;
        var settlement = new ReceivableSettlement
        {
            ReceivableId = receivable.Id, BankAccountId = account.Id, Date = date, Principal = amount, Total = amount, BalanceBefore = amount, Kind = SettlementKind.Settlement,
            Source = SettlementSource.PartnerApp, CreatedAt = now, CreatedBy = currentUser.UserId,
        };
        var label = "Recebimento " + receivable.Number + " (" + appName + ")";
        var transaction = new FinancialTransaction
        {
            BankAccountId = account.Id, Date = date, Amount = amount, Type = TransactionType.Receipt, Description = label.Length <= 200 ? label : label[..200],
            ReceivableId = receivable.Id, SettlementId = settlement.Id, CreatedAt = now, CreatedBy = currentUser.UserId,
        };
        settlement.TransactionId = transaction.Id;
        db.FinancialTransactions.Add(transaction);
        db.ReceivableSettlements.Add(settlement);
        await RecalculateAsync(receivable, settlement, cancellationToken);

        // Revisão de segurança (M2): data retroativa além do limite da FIN-01 avisa o Proprietário, como a baixa retroativa manual (o aviso entra na mesma gravação).
        if (date < Today.AddDays(-(await parameters.LimitsAsync(cancellationToken)).BackdateDays))
        {
            await NotifyOwnersAsync($"Baixa de {receivable.Number} com data de {date:dd/MM/yyyy}, informada pelo aplicativo {appName}.", receivable.Id, cancellationToken);
        }

        await PublishAsync(receivable, settlement, false, cancellationToken);
        return settlement;
    }
}
