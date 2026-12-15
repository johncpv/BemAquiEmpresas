using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

public sealed partial class BankMovementService
{
    /// <summary>
    /// Transferir (CA 5 a 8): duas transações ligadas, na mesma transação; conta de destino com menos de 30 dias só com
    /// <c>finance.approve</c>; valor acima de <c>finance.transfer_notify_amount</c> avisa o Proprietário.
    /// </summary>
    public async Task<Result<BankTransferDetail>> TransferAsync(TransferInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.FromAccountId == input.ToAccountId)
        {
            return ReceivableService.Invalid("toAccountId", "Escolha uma conta de destino diferente da origem.");
        }

        if (input.Amount <= 0)
        {
            return ReceivableService.Invalid("amount", "Informe um valor maior que zero.");
        }

        var accounts = await db.BankAccounts.Where(a => (a.Id == input.FromAccountId || a.Id == input.ToAccountId) && a.IsActive).ToListAsync(cancellationToken);
        var from = accounts.FirstOrDefault(a => a.Id == input.FromAccountId);
        var to = accounts.FirstOrDefault(a => a.Id == input.ToAccountId);
        if (from is null || to is null)
        {
            return ReceivableService.Invalid(from is null ? "fromAccountId" : "toAccountId", "Escolha uma conta ativa.");
        }

        if (await DateErrorAsync(input.Date, input.BackdateReason, accounts, cancellationToken) is { } dateError)
        {
            return dateError;
        }

        // BNK-03b CA 11: data no período de conciliação fechado de qualquer das contas.
        var closed = false;
        foreach (var side in accounts)
        {
            if (await period.IsClosedAsync(side.Id, input.Date, cancellationToken))
            {
                closed = true;
                if (await period.CheckAsync(side.Id, input.Date, input.BackdateReason, "backdateReason", "transferir", cancellationToken) is { } closedError)
                {
                    return closedError;
                }
            }
        }

        var age = (clock.GetUtcNow() - to.CreatedAt).TotalDays;
        if (age < 30 && !await permissions.HasPermissionAsync("finance", "approve", cancellationToken))
        {
            return Error.Forbidden("transfer_to_new_account", $"A conta {to.Name} foi criada há {(int)age} dias: só quem aprova em Caixa e pagamentos pode transferir para ela.");
        }

        var backdated = await BackdatedAsync(input.Date, cancellationToken);
        var description = Trim(input.Description) ?? $"Transferência de {from.Name} para {to.Name}";
        var transfer = new BankTransfer
        {
            FromAccountId = from.Id, ToAccountId = to.Id, Amount = input.Amount, Date = input.Date, Description = Cut(description, 200),
            BackdateReason = backdated || closed ? Trim(input.BackdateReason) : null, CreatedAt = clock.GetUtcNow(), CreatedBy = currentUser.UserId,
        };
        db.BankTransfers.Add(transfer);
        db.FinancialTransactions.AddRange(TransferLine(transfer, from.Id, -input.Amount, null), TransferLine(transfer, to.Id, input.Amount, null));
        var limits = await parameters.LimitsAsync(cancellationToken);
        var link = $"/app/financeiro/contas/{from.Id}/extrato";
        if (input.Amount > limits.TransferNotifyAmount)
        {
            await NotifyOwnersAsync($"Transferência de {ReceivableService.Money(input.Amount)} de {from.Name} para {to.Name}, por {await WhoAsync(cancellationToken)}.", link, cancellationToken);
        }

        if (backdated)
        {
            await NotifyOwnersAsync($"Transferência com data de {input.Date:dd/MM/yyyy}, lançada por {await WhoAsync(cancellationToken)}.", link, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        return Detail(transfer);
    }

    /// <summary>Estornar a transferência (CA 10): as duas inversas, a transferência marcada e o Proprietário avisado.</summary>
    public async Task<Result<BankTransferDetail>> ReverseTransferAsync(Guid id, ReasonInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 200)
        {
            return ReceivableService.Invalid("reason", "Informe o motivo, com até 200 caracteres.");
        }

        var transfer = await db.BankTransfers.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (transfer is null)
        {
            return Error.NotFound("transfer_not_found", "Transferência não encontrada.");
        }

        if (transfer.ReversedAt is not null || transfer.Version != input.Version)
        {
            return AlreadyReversed();
        }

        // INT-14a: a transferência do lote de liquidação do aplicativo só muda pelo reenvio do lote.
        if (await PartnerSettlement.SettlementBatchService.GuardManagedAsync(db, null, transfer.Id, cancellationToken) is { } managed)
        {
            return managed;
        }

        foreach (var side in new[] { transfer.FromAccountId, transfer.ToAccountId })
        {
            if (await period.CheckAsync(side, Today, input.Reason, "reason", "estornar uma transferência", cancellationToken) is { } closedError)
            {
                return closedError;
            }
        }

        db.Entry(transfer).Property(t => t.Version).OriginalValue = input.Version;
        var originals = await db.FinancialTransactions.Where(t => t.TransferId == transfer.Id && t.ReversesTransactionId == null).ToListAsync(cancellationToken);
        db.FinancialTransactions.AddRange(originals.Select(o => TransferLine(transfer, o.BankAccountId, -o.Amount, o.Id)));
        transfer.ReversedAt = clock.GetUtcNow();
        transfer.ReversedBy = currentUser.UserId;
        transfer.ReversalReason = input.Reason.Trim();
        await NotifyOwnersAsync($"Transferência de {ReceivableService.Money(transfer.Amount)} estornada por {await WhoAsync(cancellationToken)}: {Cut(transfer.ReversalReason, 100)}",
            $"/app/financeiro/contas/{transfer.FromAccountId}/extrato", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Detail(transfer);
    }

    /// <summary>
    /// Transferência Cofre ⇄ Caixa do PDV vinda do consumidor do caixa (CX-01 CA 9): as duas pernas ligadas, sem usuário (o fato já aconteceu na
    /// gaveta). Fica aqui para só o extrato criar transferência (FIN-04 CA 15); quem chama já validou contas, valor e período.
    /// </summary>
    public static void AddPosCashTransfer(IFinanceDb db, BankTransfer transfer)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(transfer);
        db.BankTransfers.Add(transfer);
        db.FinancialTransactions.AddRange(PosLine(transfer, transfer.FromAccountId, -transfer.Amount), PosLine(transfer, transfer.ToAccountId, transfer.Amount));
    }

    /// <summary>
    /// Estorno da transferência do caixa do PDV na reabertura da sessão (CX-03 CA 7): as pernas inversas com a data de hoje, sem usuário (quem
    /// reabriu fica no <c>Pos</c>, auditado). Quem chama já conferiu que a transferência não foi estornada.
    /// </summary>
    public static async Task ReversePosCashTransferAsync(IFinanceDb db, BankTransfer transfer, DateOnly today, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(transfer);
        var legs = await db.FinancialTransactions.Where(t => t.TransferId == transfer.Id && t.ReversesTransactionId == null).ToListAsync(cancellationToken);
        foreach (var leg in legs)
        {
            db.FinancialTransactions.Add(new FinancialTransaction
            {
                BankAccountId = leg.BankAccountId, Date = today, Amount = -leg.Amount, Type = TransactionType.Transfer, Description = "Estorno: " + Cut(transfer.Description, 180),
                TransferId = transfer.Id, ReversesTransactionId = leg.Id, CreatedAt = now,
            });
        }

        transfer.ReversedAt = now;
        transfer.ReversalReason = reason;
    }

    /// <summary>
    /// Transferência do lote de liquidação do aplicativo parceiro (INT-14a CA 4): as duas pernas ligadas, fora da DRE. Fica aqui para só o extrato criar
    /// transferência (FIN-04 CA 15); quem chama já validou contas, valor e período.
    /// </summary>
    public static void AddSettlementTransfer(IFinanceDb db, BankTransfer transfer)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(transfer);
        db.BankTransfers.Add(transfer);
        db.FinancialTransactions.AddRange(
            SettlementLeg(transfer, transfer.FromAccountId, -transfer.Amount, null, transfer.Date, transfer.CreatedAt, transfer.CreatedBy),
            SettlementLeg(transfer, transfer.ToAccountId, transfer.Amount, null, transfer.Date, transfer.CreatedAt, transfer.CreatedBy));
    }

    /// <summary>
    /// Estorno da transferência do lote quando o aplicativo reenvia o dia sem a linha (INT-14a CA 5): as pernas inversas na data do lote. Quem chama já
    /// conferiu que a transferência não foi estornada e passa as pernas originais.
    /// </summary>
    public static void ReverseSettlementTransfer(IFinanceDb db, BankTransfer transfer, IEnumerable<FinancialTransaction> legs, string reason, DateTimeOffset now, Guid? userId)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(transfer);
        ArgumentNullException.ThrowIfNull(legs);
        foreach (var leg in legs)
        {
            db.FinancialTransactions.Add(SettlementLeg(transfer, leg.BankAccountId, -leg.Amount, leg.Id, transfer.Date, now, userId));
        }

        transfer.ReversedAt = now;
        transfer.ReversedBy = userId;
        transfer.ReversalReason = reason;
    }

    private static FinancialTransaction SettlementLeg(BankTransfer transfer, Guid account, decimal amount, Guid? reverses, DateOnly date, DateTimeOffset now, Guid? userId) => new()
    {
        BankAccountId = account, Date = date, Amount = amount, Type = TransactionType.Transfer,
        Description = reverses is null ? transfer.Description : Cut("Estorno: " + transfer.Description, 200), TransferId = transfer.Id, ReversesTransactionId = reverses,
        CreatedAt = now, CreatedBy = userId,
    };

    private static FinancialTransaction PosLine(BankTransfer transfer, Guid account, decimal amount) => new()
    {
        BankAccountId = account, Date = transfer.Date, Amount = amount, Type = TransactionType.Transfer, Description = transfer.Description,
        TransferId = transfer.Id, CreatedAt = transfer.CreatedAt,
    };

    private FinancialTransaction TransferLine(BankTransfer transfer, Guid account, decimal amount, Guid? reverses) => new()
    {
        BankAccountId = account, Date = reverses is null ? transfer.Date : Today, Amount = amount, Type = TransactionType.Transfer,
        Description = reverses is null ? transfer.Description : "Estorno: " + Cut(transfer.Description, 180), TransferId = transfer.Id, ReversesTransactionId = reverses,
        CreatedAt = clock.GetUtcNow(), CreatedBy = currentUser.UserId,
    };

    private static BankTransferDetail Detail(BankTransfer t) =>
        new(t.Id, t.FromAccountId, t.ToAccountId, t.Amount, t.Date, t.Description, t.ReversedAt != null, t.ReversalReason, t.Version);
}
