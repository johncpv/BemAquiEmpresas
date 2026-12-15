using BemAqui.BuildingBlocks.Authorization;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.Reconciliation;

public sealed partial class ReconciliationService
{
    public const string LaunchOrigin = "lançado a partir do extrato";

    /// <summary>
    /// "Lançar despesa" (linha de saída) ou "Lançar receita" (linha de entrada) a partir da linha sem par (BNK-05a, decisão do PO de 15/12/2026, ADR 0064): numa transação só
    /// nascem o título já pago (ou já recebido) na data do extrato, a transação e a conciliação da linha. Despesa: sem OP, sem aprovação e sem forma de pagamento
    /// (<see cref="PayableService.PayFromStatementAsync"/>); receita: o título a receber e a baixa de sempre (<see cref="ReceivableService"/>). O fornecedor (ou cliente)
    /// é opcional: sem ele, o nome da contraparte do extrato; cadastro novo só com <c>parties.create</c>. Valem a segregação do OFX, o teto do OFX, a data antiga e o
    /// período fechado. Acima da alçada de quem lançou, lança mesmo assim e marca "a revisar" para o aprovador. A permissão <c>finance.pay</c> e o 2FA de novo na
    /// saída ficam no endpoint. A caixa "Lembrar" cria a regra do extrato (<c>finance.edit</c>).
    /// </summary>
    public async Task<Result<ReconcileResult>> LaunchAsync(Guid accountId, Guid lineId, LineLaunchInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await PendingLineAsync(accountId, lineId, input.LineVersion, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var line = loaded.Value!;
        var expense = line.Amount < 0;
        var amount = Math.Abs(line.Amount);
        if (line.Amount == 0)
        {
            return ReceivableService.Invalid("amount", "A linha sem valor não vira lançamento.");
        }

        if (await db.BankAccounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.Kind).FirstAsync(cancellationToken) == BankAccountKind.Investment)
        {
            return ReceivableService.Invalid("accountId", FinanceValidation.InvestmentNoPaymentMessage);
        }

        if (await SegregationAsync([line], cancellationToken) is { } segregation)
        {
            return segregation;
        }

        var limits = await parameters.LimitsAsync(cancellationToken);
        if (line.Source == StatementSource.Ofx && amount > limits.OfxBankEntryCap && !await CanAsync(StandardActions.Approve, cancellationToken))
        {
            return Error.Forbidden(OfxCapCode, $"Lançamento acima de {ReceivableService.Money(limits.OfxBankEntryCap)} a partir de linha de OFX: só quem aprova em Caixa e pagamentos pode confirmar.");
        }

        if (line.Date < Today.AddDays(-limits.BackdateDays) && string.IsNullOrWhiteSpace(input.BackdateReason))
        {
            return ReceivableService.Invalid("backdateReason", $"Data com mais de {limits.BackdateDays} dias para trás: informe o motivo.");
        }

        if (await period.CheckAsync(accountId, line.Date, input.BackdateReason, "backdateReason", "lançar", cancellationToken) is { } closed)
        {
            return closed;
        }

        var rule = input.RememberRule ? RuleError(input, line) : null;
        if (rule is not null)
        {
            return rule;
        }

        if (input.RememberRule && !await CanAsync(StandardActions.Edit, cancellationToken))
        {
            return Error.Forbidden("forbidden", "Guardar a regra do extrato exige poder editar o financeiro. Desmarque \"Lembrar\" ou peça a quem edita.");
        }

        if (input.PartyId is null && !await CanPartiesCreateAsync(cancellationToken) && string.IsNullOrWhiteSpace(input.PartyName) == false)
        {
            return Error.Forbidden("forbidden", "Cadastrar o fornecedor ou cliente novo exige poder criar terceiros. Escolha um que já existe.");
        }

        var role = expense ? PartyRoleKind.Supplier : PartyRoleKind.Customer;
        var review = await ReviewRequiredAsync(amount, input.AccountId, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var party = await PartyForLaunchAsync(input, line, role, cancellationToken);
        if (party.IsFailure)
        {
            return party.Error!;
        }

        var description = Cut(string.IsNullOrWhiteSpace(input.Note) ? line.Description : input.Note.Trim(), 200);
        FinancialTransaction movement;
        string number;
        if (expense)
        {
            var paid = await payables.PayFromStatementAsync(new StatementPaymentInput(party.Value, description, input.AccountId, input.CostCenterId, amount, line.Date, accountId), cancellationToken);
            if (paid.IsFailure)
            {
                return paid.Error!;
            }

            movement = db.FinancialTransactions.Local.Single(t => t.Id == paid.Value!.TransactionId);
            number = paid.Value!.Number;
        }
        else
        {
            var created = await receivables.CreateAsync(new ReceivableInput(party.Value, description, input.AccountId, input.CostCenterId, null, amount, line.Date, line.Date), cancellationToken);
            if (created.IsFailure)
            {
                return created.Error!;
            }

            var title = created.Value!.Items[0];
            var known = db.FinancialTransactions.Local.Select(t => t.Id).ToHashSet();
            var settled = await receivables.SettleAsync(title.Id, new SettlementInput(accountId, line.Date, amount, 0, 0, 0, input.BackdateReason, title.Version), cancellationToken);
            if (settled.IsFailure)
            {
                return settled.Error!;
            }

            movement = db.FinancialTransactions.Local.Single(t => !known.Contains(t.Id) && t.ReceivableId == title.Id && t.ReversesTransactionId == null);
            number = title.Number;
        }

        if (input.RememberRule)
        {
            await RememberRuleAsync(input, line, expense, cancellationToken);
        }

        var closedReason = await period.IsClosedAsync(accountId, line.Date, cancellationToken) ? input.BackdateReason?.Trim() : null;
        var text = $"Lançamento a partir do extrato: {(expense ? "despesa" : "receita")} {number} já {(expense ? "paga" : "recebida")} em {line.Date:dd/MM/yyyy}";
        var reconciliation = Record(accountId, ReconciliationKind.Launch, null, text, closedReason, [line], [movement], reviewRequired: review);
        if (review)
        {
            await NotifyReviewAsync(accountId, number, amount, expense, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result(reconciliation, [line], [movement]) with { ReviewRequired = review };
    }

    private async Task<bool> CanPartiesCreateAsync(CancellationToken ct) => await permissions.HasPermissionAsync("parties", StandardActions.Create, ct);

    /// <summary>O fornecedor (ou cliente) escolhido, ou o criado só com o nome: o digitado, senão a contraparte do extrato, senão a descrição da linha.</summary>
    private async Task<Result<Guid>> PartyForLaunchAsync(LineLaunchInput input, BankStatementLine line, PartyRoleKind role, CancellationToken ct)
    {
        if (input.PartyId is { } id)
        {
            return await parties.FindAsync(id, ct) is { IsActive: true, IsDeleted: false }
                ? id
                : ReceivableService.Invalid("partyId", role == PartyRoleKind.Supplier ? "Escolha um fornecedor ativo da lista." : "Escolha um cliente ativo da lista.");
        }

        var name = !string.IsNullOrWhiteSpace(input.PartyName) ? input.PartyName.Trim() : !string.IsNullOrWhiteSpace(line.CounterpartyName) ? line.CounterpartyName.Trim() : line.Description.Trim();
        if (!await CanPartiesCreateAsync(ct))
        {
            return Error.Forbidden("forbidden", "Cadastrar o fornecedor ou cliente novo exige poder criar terceiros. Escolha um que já existe.");
        }

        return await quickParties.EnsureByNameAsync(name.Length > 100 ? name[..100] : name, role, ct);
    }

    private static Error? RuleError(LineLaunchInput input, BankStatementLine line)
    {
        var keyword = RuleKeywordOf(input, line);
        return keyword is { Length: >= 3 and <= 60 } ? null : ReceivableService.Invalid("ruleKeyword", "Para lembrar, informe uma palavra de 3 a 60 caracteres.");
    }

    private static string? RuleKeywordOf(LineLaunchInput input, BankStatementLine line) =>
        (!string.IsNullOrWhiteSpace(input.RuleKeyword) ? input.RuleKeyword : !string.IsNullOrWhiteSpace(input.PartyName) ? input.PartyName : line.CounterpartyName ?? line.Description)?.Trim();

    /// <summary>A regra "Lembrar" (Outra saída ou Outra entrada → categoria): atualiza a que tem a mesma palavra e o mesmo sentido; senão cria.</summary>
    private async Task RememberRuleAsync(LineLaunchInput input, BankStatementLine line, bool expense, CancellationToken ct)
    {
        var keyword = RuleKeywordOf(input, line)!;
        var kind = expense ? BankEntryKind.OtherOut : BankEntryKind.OtherIn;
        var existing = (await db.BankStatementRules.Where(r => r.EntryKind == kind && r.LineKind == null && r.Keyword != null).ToListAsync(ct))
            .FirstOrDefault(r => string.Equals(r.Keyword, keyword, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.AccountId = input.AccountId;
            existing.IsActive = true;
            return;
        }

        db.BankStatementRules.Add(new BankStatementRule { Keyword = keyword, LineKind = null, EntryKind = kind, AccountId = input.AccountId, CreatedAt = clock.GetUtcNow(), CreatedBy = currentUser.UserId });
    }

    /// <summary>
    /// Alçada (BNK-05a): quem lançou consegue aprovar este valor? Pelas regras de alçada da OP: se alguma faixa que vale para o valor e para a conta tem aprovador que não
    /// é quem lançou, o lançamento fica "a revisar". Sem regra que cubra o valor, também.
    /// </summary>
    private async Task<bool> ReviewRequiredAsync(decimal amount, Guid accountId, CancellationToken ct)
    {
        if (currentUser.UserId is not { } me)
        {
            return true;
        }

        var resolved = await approvals.ResolveRulesAsync(ApprovalDocumentTypes.PaymentOrder, amount, amount, accountId, null, ct);
        return resolved.IsFailure || !resolved.Value!.Levels.All(l => l.Eligible.Contains(me));
    }

    private async Task NotifyReviewAsync(Guid accountId, string number, decimal amount, bool expense, CancellationToken ct)
    {
        var who = currentUser.UserId is { } me ? await users.DisplayNameAsync(me, ct) ?? "um usuário" : "o sistema";
        foreach (var owner in await users.OwnerIdsAsync(ct))
        {
            notifications.Notify(owner, NotificationType, $"{who} lançou a {(expense ? "despesa" : "receita")} {number} de {ReceivableService.Money(amount)} a partir do extrato, acima da alçada dele: revise.", Link(accountId));
        }
    }

    /// <summary>"Revisado" (BNK-05a): o aprovador marca o lançamento a partir do extrato como visto. Só com <c>finance.approve</c> (no endpoint).</summary>
    public async Task<Result<ReconcileResult>> MarkReviewedAsync(Guid reconciliationId, CancellationToken cancellationToken = default)
    {
        var reconciliation = await db.BankReconciliations.FirstOrDefaultAsync(r => r.Id == reconciliationId && r.Kind == ReconciliationKind.Launch && r.ReviewRequired, cancellationToken);
        if (reconciliation is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Lançamento a revisar não encontrado.");
        }

        if (reconciliation.ReviewedAt is not null)
        {
            return Error.Conflict("already_reviewed", "Este lançamento já foi revisado.");
        }

        reconciliation.MarkReviewed(currentUser.UserId, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return new ReconcileResult(reconciliation.Id, reconciliation.Kind, 1, 1, 0, false);
    }

    /// <summary>A fila do aprovador (BNK-05a): lançamentos a partir do extrato, acima da alçada de quem lançou, ainda sem "Revisado" (e não desfeitos).</summary>
    public async Task<IReadOnlyList<LaunchReviewItem>> ToReviewAsync(CancellationToken cancellationToken = default)
    {
        var rows = await db.BankReconciliations.AsNoTracking().Where(r => r.Kind == ReconciliationKind.Launch && r.ReviewRequired && r.ReviewedAt == null && r.UndoneAt == null)
            .OrderBy(r => r.CreatedAt).Take(100).ToListAsync(cancellationToken);
        var names = new Dictionary<Guid, string>();
        foreach (var id in rows.Select(r => r.CreatedBy).OfType<Guid>().Distinct())
        {
            names[id] = await users.DisplayNameAsync(id, cancellationToken) ?? "um usuário";
        }

        var accounts = (await db.BankAccounts.AsNoTracking().Where(a => rows.Select(r => r.BankAccountId).Contains(a.Id)).Select(a => new { a.Id, a.Name }).ToListAsync(cancellationToken)).ToDictionary(a => a.Id, a => a.Name);
        var sums = await db.BankReconciliationLinks.AsNoTracking().Where(k => rows.Select(r => r.Id).Contains(k.ReconciliationId)).GroupBy(k => k.ReconciliationId).Select(g => new { Id = g.Key, Total = g.Sum(k => k.Amount) }).ToListAsync(cancellationToken);
        return rows.Select(r => new LaunchReviewItem(r.Id, r.BankAccountId, accounts.GetValueOrDefault(r.BankAccountId, string.Empty), r.Reason ?? string.Empty, sums.FirstOrDefault(s => s.Id == r.Id)?.Total ?? 0,
            r.CreatedBy is { } by ? names.GetValueOrDefault(by) : null, r.CreatedAt)).ToList();
    }

    /// <summary>Desfazer com "estornar": o título e a transação saem juntos (despesa: estorno do pagamento e título cancelado; receita: estorno da baixa e título cancelado).</summary>
    private async Task<Error?> ReverseLaunchAsync(List<FinancialTransaction> transactions, string reason, CancellationToken ct)
    {
        foreach (var transaction in transactions)
        {
            if (transaction.PayableId is { } payableId)
            {
                var reversed = await payables.ReverseStatementPaymentAsync(payableId, reason, ct);
                if (reversed.IsFailure)
                {
                    return reversed.Error!;
                }
            }
            else if (transaction.ReceivableId is { } receivableId && transaction.SettlementId is { } settlementId)
            {
                var reversed = await receivables.ReverseStatementReceiptAsync(receivableId, settlementId, reason, ct);
                if (reversed.IsFailure)
                {
                    return reversed.Error!;
                }
            }
        }

        return null;
    }
}
