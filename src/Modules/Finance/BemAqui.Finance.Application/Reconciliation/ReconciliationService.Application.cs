using BemAqui.BuildingBlocks.Authorization;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.Reconciliation;

public sealed partial class ReconciliationService
{
    /// <summary>
    /// "Aplicação" a partir da linha de SAÍDA (BNK-05c), o espelho do resgate: o valor da linha sai desta conta como transferência para a conta de
    /// aplicação (<see cref="BankMovementService.TransferAsync"/>, fora da DRE, sem receita nem despesa) e a linha fica conciliada com a perna desta conta.
    /// A conta de aplicação pode nascer aqui (<c>finance.create</c>, pelo <see cref="BankAccountService"/>, saldo inicial zero por padrão). Tudo na
    /// mesma transação do banco: se algo falhar, nada fica e a linha continua pendente. Valem a segregação de quem importou o OFX, o teto do OFX e o
    /// período fechado, como no resgate. A permissão <c>finance.pay</c> (a mesma da transferência) fica no endpoint, sem o 2FA de novo, como no resgate
    /// (a transferência entre contas da empresa não pede a prova recente).
    /// </summary>
    public async Task<Result<ReconcileResult>> ApplicationAsync(Guid accountId, Guid lineId, LineApplicationInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await PendingLineAsync(accountId, lineId, input.LineVersion, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var line = loaded.Value!;
        if (line.Amount >= 0)
        {
            return ReceivableService.Invalid("amount", "Só uma saída do banco é aplicação financeira.");
        }

        var value = -line.Amount;
        if (ApplicationAmountError(input.Amount, value) is { } amountError)
        {
            return amountError;
        }

        var newName = input.NewAccountName?.Trim();
        if ((input.ToAccountId is null) == string.IsNullOrEmpty(newName))
        {
            return ReceivableService.Invalid("toAccountId", "Escolha a conta de aplicação para onde o dinheiro foi, ou crie uma.");
        }

        if (input.ToAccountId is { } toId && !await db.BankAccounts.AnyAsync(a => a.Id == toId && a.Id != accountId && a.IsActive && a.Kind == BankAccountKind.Investment, cancellationToken))
        {
            return ReceivableService.Invalid("toAccountId", "Escolha uma conta de aplicação ativa, diferente desta conta.");
        }

        // A conta nova nasce com saldo inicial zero (padrão) ou o que já estava aplicado antes, na data da linha; a transferência soma o valor da linha.
        var opening = input.OpeningBalance ?? 0m;
        if (newName is { Length: > 0 } && (opening < 0 || opening > MaxAmount || decimal.Round(opening, 2) != opening))
        {
            return ReceivableService.Invalid("openingBalance", "Informe quanto já estava aplicado antes desta aplicação, zero ou mais, com no máximo 2 casas decimais.");
        }

        if (newName is { Length: > 0 } && !await CanAsync(StandardActions.Create, cancellationToken))
        {
            return Error.Forbidden("forbidden", "Criar a conta de aplicação exige poder cadastrar no financeiro. Peça a quem cadastra contas ou escolha uma que já existe.");
        }

        if (await SegregationAsync([line], cancellationToken) is { } segregation)
        {
            return segregation;
        }

        var cap = (await parameters.LimitsAsync(cancellationToken)).OfxBankEntryCap;
        if (line.Source == StatementSource.Ofx && value > cap && !await CanAsync(StandardActions.Approve, cancellationToken))
        {
            return Error.Forbidden(OfxCapCode, $"Aplicação acima de {ReceivableService.Money(cap)} a partir de linha de OFX: só quem aprova em Caixa e pagamentos pode confirmar.");
        }

        if (await DuplicateAsync(accountId, line.Amount, line.Date, input.ConfirmDuplicate, "aplicar", cancellationToken) is { } duplicate)
        {
            return duplicate;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var to = input.ToAccountId;
        if (to is null)
        {
            var created = await bankAccounts.CreateAsync(new BankAccountInput(newName!, BankAccountKind.Investment, null, null, null, opening, line.Date), cancellationToken);
            if (created.IsFailure)
            {
                return created.Error!;
            }

            to = created.Value!.Id;
        }

        var description = Cut("Aplicação financeira: " + line.Description, 200);
        var transfer = await movements.TransferAsync(new TransferInput(accountId, to.Value, value, line.Date, description, input.BackdateReason), cancellationToken);
        if (transfer.IsFailure)
        {
            return transfer.Error!;
        }

        var leg = await db.FinancialTransactions.FirstAsync(t => t.TransferId == transfer.Value!.Id && t.BankAccountId == accountId && t.ReversesTransactionId == null, cancellationToken);
        var closedReason = await period.IsClosedAsync(accountId, line.Date, cancellationToken) ? input.BackdateReason?.Trim() : null;
        // Revisão de segurança M6: a aplicação é saída de dinheiro como qualquer lançamento; acima da alçada de quem aplicou (e com fracionamento) vai para "a revisar".
        var review = await ReviewRequiredAsync(line, value, true, null, null, cancellationToken);
        var reconciliation = Record(accountId, ReconciliationKind.Application, null, $"Aplicação financeira: {ReceivableService.Money(value)} de transferência para a conta de aplicação", closedReason, [line], [leg], reviewRequired: review);
        if (review)
        {
            await NotifyReviewAsync(accountId, "a aplicação financeira", value, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result(reconciliation, [line], [leg]) with { ReviewRequired = review };
    }

    /// <summary>O valor da aplicação (BNK-05c), a mesma regra da tela: maior que zero, centavos, dentro do teto e igual ao valor da linha. Nulo quando bate.</summary>
    public static Error? ApplicationAmountError(decimal amount, decimal lineValue)
    {
        if (amount <= 0)
        {
            return ReceivableService.Invalid("amount", "Informe o valor aplicado, maior que zero.");
        }

        if (amount > MaxAmount)
        {
            return ReceivableService.Invalid("amount", "Valor acima do limite.");
        }

        if (decimal.Round(amount, 2) != amount)
        {
            return ReceivableService.Invalid("amount", "Informe o valor aplicado com no máximo 2 casas decimais.");
        }

        return amount == lineValue
            ? null
            : ReceivableService.Invalid("amount", $"O valor aplicado ({ReceivableService.Money(amount)}) precisa ser o valor da linha ({ReceivableService.Money(lineValue)}).");
    }
}
