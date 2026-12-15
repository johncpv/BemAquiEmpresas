using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>"Lançar despesa" a partir da linha do extrato (BNK-05a): o fornecedor, a categoria e o valor da linha; a data é a da linha.</summary>
public sealed record StatementPaymentInput(Guid PartyId, string Description, Guid AccountId, Guid? CostCenterId, decimal Amount, DateOnly Date, Guid BankAccountId);

/// <summary>O título já pago, o número dele e a transação de saída que a conciliação vincula à linha.</summary>
public sealed record StatementPaymentResult(Guid PayableId, string Number, Guid TransactionId);

public sealed partial class PayableService
{
    public const string StatementPaymentOrigin = "lançado a partir do extrato";

    /// <summary>
    /// Pagamento sem OP a partir do extrato (BNK-05a, decisão do PO de 15/12/2026, ADR 0064): o dinheiro já saiu do banco, então o título nasce e já fica pago na data da
    /// linha, com a transação de saída, sem OP nem aprovação. Chamado só pela conciliação (que confere <c>finance.pay</c>, o 2FA, a alçada e o período); nunca por rota
    /// própria. Valem as validações do título manual (fornecedor, conta do plano, centro de custo e valor). Usa a transação de quem chama.
    /// </summary>
    internal async Task<Result<StatementPaymentResult>> PayFromStatementAsync(StatementPaymentInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var created = await CreateAsync(new PayableInput(input.PartyId, input.Description, input.AccountId, input.CostCenterId, input.Amount, input.Date, input.Date, 0, 0, 0, 0, null), cancellationToken);
        if (created.IsFailure)
        {
            return created.Error!;
        }

        var payable = await db.Payables.FirstAsync(p => p.Id == created.Value.Items[0].Id, cancellationToken);
        var transaction = new FinancialTransaction
        {
            BankAccountId = input.BankAccountId, Date = input.Date, Amount = -payable.NetAmount, Type = TransactionType.Payment, Description = $"Pagamento {payable.Number} ({StatementPaymentOrigin})",
            PayableId = payable.Id, CreatedAt = clock.GetUtcNow(), CreatedBy = currentUser.UserId,
        };
        db.FinancialTransactions.Add(transaction);
        payable.PaidAmount = payable.NetAmount;
        payable.Status = PayableStatus.Paid;
        return new StatementPaymentResult(payable.Id, payable.Number, transaction.Id);
    }

    /// <summary>
    /// Estorna o pagamento lançado a partir do extrato (BNK-05a): a transação inversa e o título cancelado com o motivo, juntos. Só vale para título pago sem OP
    /// (nunca passou por ordem de pagamento).
    /// </summary>
    public async Task<Result<bool>> ReverseStatementPaymentAsync(Guid payableId, string reason, CancellationToken cancellationToken = default)
    {
        var payable = await db.Payables.FirstOrDefaultAsync(p => p.Id == payableId, cancellationToken);
        if (payable is null)
        {
            return NotFound();
        }

        var payment = await db.FinancialTransactions.FirstOrDefaultAsync(t => t.PayableId == payableId && t.Type == TransactionType.Payment && t.ReversesTransactionId == null, cancellationToken);
        var reversed = payment is not null && await db.FinancialTransactions.AnyAsync(t => t.ReversesTransactionId == payment.Id, cancellationToken);
        var inOrder = await db.PaymentOrderItems.AnyAsync(i => i.PayableId == payableId, cancellationToken);
        if (payable.Status != PayableStatus.Paid || payment is null || reversed || inOrder)
        {
            return Error.Conflict("statement_payment_not_reversible", "Este título não é um pagamento lançado a partir do extrato, ou já foi estornado.");
        }

        // Revisão de segurança (15/12): o estorno de pagamento sem OP tem o mesmo limite de cancelamento do título e avisa o Proprietário.
        var limits = await parameters.LimitsAsync(cancellationToken);
        if (payable.NetAmount > limits.CancelApprovalAmount && !await permissions.HasPermissionAsync("finance", "approve", cancellationToken))
        {
            return Error.Forbidden("cancel_requires_approval", $"Valor acima de {ReceivableService.Money(limits.CancelApprovalAmount)}: só quem aprova em Caixa e pagamentos pode estornar.");
        }

        db.FinancialTransactions.Add(new FinancialTransaction
        {
            BankAccountId = payment.BankAccountId, Date = Today, Amount = -payment.Amount, Type = TransactionType.Payment, Description = $"Estorno do pagamento {payable.Number} ({StatementPaymentOrigin})",
            PayableId = payable.Id, ReversesTransactionId = payment.Id, CreatedAt = clock.GetUtcNow(), CreatedBy = currentUser.UserId,
        });
        payable.PaidAmount = 0;
        payable.Status = PayableStatus.Cancelled;
        payable.CancelReason = reason.Length > 200 ? reason[..200] : reason;
        payable.CancelledAt = clock.GetUtcNow();
        payable.CancelledBy = currentUser.UserId;
        var who = currentUser.UserId is { } me ? await users.DisplayNameAsync(me, cancellationToken) ?? "um usuário" : "o sistema";
        foreach (var owner in await users.OwnerIdsAsync(cancellationToken))
        {
            notifications.Notify(owner, NotificationType, $"Pagamento {payable.Number} de {ReceivableService.Money(payable.NetAmount)} lançado a partir do extrato foi estornado por {who}: {payable.CancelReason}", "/app/financeiro/pagar/" + payable.Id);
        }

        return true;
    }
}
