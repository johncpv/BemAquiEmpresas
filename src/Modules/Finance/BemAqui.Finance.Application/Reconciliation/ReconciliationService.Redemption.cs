using BemAqui.BuildingBlocks.Authorization;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.Reconciliation;

public sealed partial class ReconciliationService
{
    /// <summary>Teto de um valor do resgate: cabe em <c>numeric(18,2)</c> e a soma dos dois não estoura o decimal (vira 422, nunca 500).</summary>
    private const decimal MaxAmount = 9_999_999_999_999_999.99m;

    public const string RedemptionSumMessage = "O valor aplicado mais o rendimento precisa ser o valor da linha";

    /// <summary>
    /// "Resgate de aplicação" a partir da linha de entrada (BNK-05b): o principal volta como transferência da conta de aplicação para esta conta
    /// (<see cref="BankMovementService.TransferAsync"/>, fora da DRE) e o rendimento, se houver, entra como lançamento sem OP do tipo Rendimento
    /// (<see cref="BankMovementService.CreateEntryAsync"/>); a linha fica conciliada com as duas transações, tudo na mesma transação do banco.
    /// Principal + rendimento precisa ser o valor da linha. A conta de aplicação pode nascer aqui (<c>finance.create</c>, pelo
    /// <see cref="BankAccountService"/>). Valem a segregação de quem importou o OFX, o teto do OFX e o período fechado, como no lançamento sem OP.
    /// A permissão <c>finance.pay</c> (a mesma da transferência e do lançamento sem OP) fica no endpoint.
    /// </summary>
    public async Task<Result<ReconcileResult>> RedemptionAsync(Guid accountId, Guid lineId, LineRedemptionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await PendingLineAsync(accountId, lineId, input.LineVersion, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var line = loaded.Value!;
        if (line.Amount <= 0)
        {
            return ReceivableService.Invalid("principal", "Só uma entrada do banco é resgate de aplicação.");
        }

        if (RedemptionAmountError(input.Principal, input.Yield, line.Amount) is { } amountError)
        {
            return amountError;
        }

        var newName = input.NewAccountName?.Trim();
        if ((input.FromAccountId is null) == string.IsNullOrEmpty(newName))
        {
            return ReceivableService.Invalid("fromAccountId", "Escolha a conta de aplicação de onde o dinheiro voltou, ou crie uma.");
        }

        if (input.FromAccountId is { } fromId && !await db.BankAccounts.AnyAsync(a => a.Id == fromId && a.Id != accountId && a.IsActive && a.Kind == BankAccountKind.Investment, cancellationToken))
        {
            return ReceivableService.Invalid("fromAccountId", "Escolha uma conta de aplicação ativa.");
        }

        // M1 da revisão: a conta nova nasce com o que estava aplicado antes do resgate (padrão: o principal, e ela fica em zero), pelo saldo inicial do cadastro.
        var opening = input.OpeningBalance ?? input.Principal;
        if (newName is { Length: > 0 } && (opening < 0 || opening > MaxAmount || decimal.Round(opening, 2) != opening))
        {
            return ReceivableService.Invalid("openingBalance", "Informe quanto estava aplicado antes do resgate, zero ou mais, com no máximo 2 casas decimais.");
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
        if (line.Source == StatementSource.Ofx && line.Amount > cap && !await CanAsync(StandardActions.Approve, cancellationToken))
        {
            return Error.Forbidden(OfxCapCode, $"Resgate acima de {ReceivableService.Money(cap)} a partir de linha de OFX: só quem aprova em Caixa e pagamentos pode confirmar.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var from = input.FromAccountId;
        if (from is null)
        {
            var created = await bankAccounts.CreateAsync(new BankAccountInput(newName!, BankAccountKind.Investment, null, null, null, opening, line.Date), cancellationToken);
            if (created.IsFailure)
            {
                return created.Error!;
            }

            from = created.Value!.Id;
        }

        var description = Cut("Resgate de aplicação: " + line.Description, 200);
        var transfer = await movements.TransferAsync(new TransferInput(from.Value, accountId, input.Principal, line.Date, description, input.BackdateReason), cancellationToken);
        if (transfer.IsFailure)
        {
            return transfer.Error!;
        }

        var legs = new List<FinancialTransaction>
        {
            await db.FinancialTransactions.FirstAsync(t => t.TransferId == transfer.Value!.Id && t.BankAccountId == accountId && t.ReversesTransactionId == null, cancellationToken),
        };
        if (input.Yield > 0)
        {
            var reason = string.IsNullOrWhiteSpace(input.Reason) ? Cut("Rendimento do resgate: " + line.Description, 200) : input.Reason;
            var entry = await movements.CreateEntryAsync(new BankEntryInput(accountId, BankEntryKind.Yield, line.Date, input.Yield, input.YieldAccountId ?? (await MostUsedAccountAsync(BankEntryKind.Yield, cancellationToken)).Id,
                null, reason, input.BackdateReason), cancellationToken);
            if (entry.IsFailure)
            {
                return entry.Error!;
            }

            var entryTransactionId = await db.BankEntries.Where(e => e.Id == entry.Value!.Id).Select(e => e.TransactionId).FirstAsync(cancellationToken);
            legs.Add(await db.FinancialTransactions.FirstAsync(t => t.Id == entryTransactionId, cancellationToken));
        }

        var closedReason = await period.IsClosedAsync(accountId, line.Date, cancellationToken) ? input.BackdateReason?.Trim() : null;
        var text = input.Yield > 0
            ? $"Resgate de aplicação: {ReceivableService.Money(input.Principal)} de transferência e {ReceivableService.Money(input.Yield)} de rendimento"
            : $"Resgate de aplicação: {ReceivableService.Money(input.Principal)} de transferência";
        var reconciliation = Record(accountId, ReconciliationKind.Redemption, null, text, closedReason, [line], legs);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result(reconciliation, [line], legs);
    }

    /// <summary>A soma do resgate (BNK-05b), a mesma regra da tela: principal maior que zero, rendimento não negativo, centavos e a soma igual à linha.</summary>
    public static Error? RedemptionAmountError(decimal principal, decimal yield, decimal lineAmount)
    {
        if (principal <= 0)
        {
            return ReceivableService.Invalid("principal", "Informe o valor aplicado que voltou, maior que zero.");
        }

        if (yield < 0)
        {
            return ReceivableService.Invalid("yield", "O rendimento não pode ser negativo.");
        }

        if (principal > MaxAmount || yield > MaxAmount)
        {
            return ReceivableService.Invalid(principal > MaxAmount ? "principal" : "yield", "Valor acima do limite.");
        }

        if (decimal.Round(principal, 2) != principal)
        {
            return ReceivableService.Invalid("principal", "Informe o valor aplicado com no máximo 2 casas decimais.");
        }

        if (decimal.Round(yield, 2) != yield)
        {
            return ReceivableService.Invalid("yield", "Informe o rendimento com no máximo 2 casas decimais.");
        }

        var total = principal + yield;
        return total == lineAmount
            ? null
            : ReceivableService.Invalid("principal", $"{RedemptionSumMessage} ({ReceivableService.Money(lineAmount)}); a soma está em {ReceivableService.Money(total)}.");
    }
}
