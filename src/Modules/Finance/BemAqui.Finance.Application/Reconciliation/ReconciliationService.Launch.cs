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

        var full = await CanAsync(StandardActions.Edit, cancellationToken);
        var rule = input.RememberRule ? RuleError(input, line, full) : null;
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

        if (await DuplicateAsync(accountId, line.Amount, line.Date, input.ConfirmDuplicate, "lançar", cancellationToken) is { } duplicate)
        {
            return duplicate;
        }

        var role = expense ? PartyRoleKind.Supplier : PartyRoleKind.Customer;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var party = await PartyForLaunchAsync(input, line, role, full, cancellationToken);
        if (party.IsFailure)
        {
            return party.Error!;
        }

        var review = await ReviewRequiredAsync(line, amount, expense, input.AccountId, expense ? party.Value : null, cancellationToken);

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
            await RememberRuleAsync(input, line, expense, full, cancellationToken);
        }

        var closedReason = await period.IsClosedAsync(accountId, line.Date, cancellationToken) ? input.BackdateReason?.Trim() : null;
        var text = $"Lançamento a partir do extrato: {(expense ? "despesa" : "receita")} {number} já {(expense ? "paga" : "recebida")} em {line.Date:dd/MM/yyyy}";
        var reconciliation = Record(accountId, ReconciliationKind.Launch, null, text, closedReason, [line], [movement], reviewRequired: review);
        if (review)
        {
            await NotifyReviewAsync(accountId, $"{(expense ? "a despesa" : "a receita")} {number}", amount, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result(reconciliation, [line], [movement]) with { ReviewRequired = review };
    }

    private async Task<bool> CanPartiesCreateAsync(CancellationToken ct) => await permissions.HasPermissionAsync("parties", StandardActions.Create, ct);

    /// <summary>O fornecedor (ou cliente) escolhido, ou o criado só com o nome: o digitado, senão a contraparte do extrato, senão a descrição da linha.</summary>
    private async Task<Result<Guid>> PartyForLaunchAsync(LineLaunchInput input, BankStatementLine line, PartyRoleKind role, bool full, CancellationToken ct)
    {
        if (input.PartyId is { } id)
        {
            return await parties.FindAsync(id, ct) is { IsActive: true, IsDeleted: false }
                ? id
                : ReceivableService.Invalid("partyId", role == PartyRoleKind.Supplier ? "Escolha um fornecedor ativo da lista." : "Escolha um cliente ativo da lista.");
        }

        // Revisão de segurança M5 (LGPD): quem não vê a contraparte inteira (sem finance.edit) nunca a usa para cadastrar; precisa escolher o terceiro ou digitar o nome.
        if (string.IsNullOrWhiteSpace(input.PartyName) && !full)
        {
            return ReceivableService.Invalid("partyName", "Você vê a contraparte mascarada: escolha o fornecedor ou cliente da lista ou digite o nome.");
        }

        var name = !string.IsNullOrWhiteSpace(input.PartyName) ? input.PartyName.Trim() : !string.IsNullOrWhiteSpace(line.CounterpartyName) ? line.CounterpartyName.Trim() : line.Description.Trim();
        if (!await CanPartiesCreateAsync(ct))
        {
            return Error.Forbidden("forbidden", "Cadastrar o fornecedor ou cliente novo exige poder criar terceiros. Escolha um que já existe.");
        }

        return await quickParties.EnsureByNameAsync(name.Length > 100 ? name[..100] : name, role, ct);
    }

    /// <summary>Palavra mínima da regra "Lembrar" (revisão de segurança B3): curta demais casaria com extrato demais.</summary>
    public const int RuleKeywordMin = 5;

    private static Error? RuleError(LineLaunchInput input, BankStatementLine line, bool full)
    {
        var keyword = RuleKeywordOf(input, line, full);
        return keyword is { Length: >= RuleKeywordMin and <= 60 } ? null : ReceivableService.Invalid("ruleKeyword", $"Para lembrar, informe uma palavra de {RuleKeywordMin} a 60 caracteres.");
    }

    /// <summary>A palavra da regra: a digitada, senão o nome digitado, senão a contraparte (só para quem a vê inteira) ou a descrição.</summary>
    private static string? RuleKeywordOf(LineLaunchInput input, BankStatementLine line, bool full) =>
        (!string.IsNullOrWhiteSpace(input.RuleKeyword) ? input.RuleKeyword : !string.IsNullOrWhiteSpace(input.PartyName) ? input.PartyName : full ? line.CounterpartyName ?? line.Description : line.Description)?.Trim();

    /// <summary>A regra "Lembrar" (Outra saída ou Outra entrada → categoria): atualiza a que tem a mesma palavra e o mesmo sentido; senão cria.</summary>
    private async Task RememberRuleAsync(LineLaunchInput input, BankStatementLine line, bool expense, bool full, CancellationToken ct)
    {
        var keyword = RuleKeywordOf(input, line, full)!;
        var kind = expense ? BankEntryKind.OtherOut : BankEntryKind.OtherIn;
        var existing = (await db.BankStatementRules.Where(r => r.EntryKind == kind && r.LineKind == null && r.Keyword != null).ToListAsync(ct))
            .FirstOrDefault(r => string.Equals(r.Keyword, keyword, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            // Revisão de segurança B3: a regra que alguém desativou fica como está (não reativa).
            if (existing.IsActive)
            {
                existing.AccountId = input.AccountId;
            }

            return;
        }

        db.BankStatementRules.Add(new BankStatementRule { Keyword = keyword, LineKind = null, EntryKind = kind, AccountId = input.AccountId, CreatedAt = clock.GetUtcNow(), CreatedBy = currentUser.UserId });
    }

    /// <summary>
    /// Alçada (BNK-05a, revisão de segurança M2 e B4): o lançamento fica "a revisar" quando a conta é fora da DRE (Retirada de sócios), quando a regra de alçada da OP não cobre
    /// o valor de referência, quando pede mais de um nível ou quando quem lançou não é o aprovador do nível 1 (com as mesmas exceções de autoaprovação da OP). O valor de
    /// referência é o maior entre o valor e a soma de 30 dias para o mesmo fornecedor (pagamentos da conta) ou a mesma contraparte do extrato (CNPJ/CPF, senão o nome), com este
    /// lançamento: o fracionamento em vários Pix pequenos sobe de faixa.
    /// </summary>
    private async Task<bool> ReviewRequiredAsync(BankStatementLine line, decimal amount, bool expense, Guid? chartAccountId, Guid? partyId, CancellationToken ct)
    {
        if (currentUser.UserId is not { } me)
        {
            return true;
        }

        if (chartAccountId is { } chart && await db.Accounts.AsNoTracking().AnyAsync(a => a.Id == chart && a.DreGroup == DreGroup.OutsideDre, ct))
        {
            return true;
        }

        var since = Today.AddDays(-30);
        var partySum = 0m;
        if (partyId is { } party)
        {
            partySum = -await (from t in db.FinancialTransactions.AsNoTracking()
                               join p in db.Payables.AsNoTracking() on t.PayableId equals p.Id
                               where t.Amount != 0 && t.Date >= since && p.PartyId == party
                               select t.Amount).SumAsync(ct);
        }

        var counterparty = db.BankStatementLines.AsNoTracking()
            .Where(l => l.BankAccountId == line.BankAccountId && l.Status == StatementLineStatus.Reconciled && l.Id != line.Id && l.Date >= since && (l.Amount < 0) == expense);
        var document = line.CounterpartyDocument;
        var name = line.CounterpartyName?.Trim();
        var counterpartySum = !string.IsNullOrWhiteSpace(document)
            ? Math.Abs(await counterparty.Where(l => l.CounterpartyDocument == document).SumAsync(l => l.Amount, ct))
            : !string.IsNullOrWhiteSpace(name) ? Math.Abs(await counterparty.Where(l => l.CounterpartyName == name).SumAsync(l => l.Amount, ct)) : 0m;
        var reference = ApprovalRules.Reference(amount, amount, Math.Max(partySum, counterpartySum) + amount);
        var resolved = await approvals.ResolveRulesAsync(ApprovalDocumentTypes.PaymentOrder, reference, amount, chartAccountId, me, ct);
        return resolved.IsFailure || resolved.Value!.Levels.Count != 1 || !resolved.Value.Levels[0].Eligible.Contains(me);
    }

    /// <summary>Avisa o Proprietário: lançamento (ou aplicação) a partir do extrato acima da alçada de quem fez; <paramref name="what"/> diz o quê ("a despesa X").</summary>
    private async Task NotifyReviewAsync(Guid accountId, string what, decimal amount, CancellationToken ct)
    {
        var who = currentUser.UserId is { } me ? await users.DisplayNameAsync(me, ct) ?? "um usuário" : "o sistema";
        foreach (var owner in await users.OwnerIdsAsync(ct))
        {
            notifications.Notify(owner, NotificationType, $"{who} lançou {what} de {ReceivableService.Money(amount)} a partir do extrato, acima da alçada dele: revise.", Link(accountId));
        }
    }

    /// <summary>
    /// Revisão de segurança B1: transação em aberto de mesmo valor e sentido, a até 3 dias da data da linha, nesta conta (e ainda não estornada): provavelmente é o par que a
    /// conciliação acharia, e lançar de novo dobraria o dinheiro. Recusa com 409 até o usuário confirmar (<c>confirmDuplicate</c>).
    /// </summary>
    private async Task<Error?> DuplicateAsync(Guid accountId, decimal signedAmount, DateOnly date, bool confirmed, string verb, CancellationToken ct)
    {
        if (confirmed)
        {
            return null;
        }

        var from = date.AddDays(-3);
        var to = date.AddDays(3);
        var open = await db.FinancialTransactions.AsNoTracking().Where(t => t.BankAccountId == accountId && !t.Reconciled && t.ReversesTransactionId == null && t.Amount == signedAmount && t.Date >= from && t.Date <= to
            && !db.FinancialTransactions.Any(r => r.ReversesTransactionId == t.Id)).Select(t => new { t.Date, t.Description }).FirstOrDefaultAsync(ct);
        return open is null
            ? null
            : Error.Conflict(PossibleDuplicateCode, $"Já existe uma transação em aberto de {ReceivableService.Money(Math.Abs(signedAmount))} em {open.Date:dd/MM/yyyy} nesta conta ({Cut(open.Description, 60)}). Se for a mesma, concilie com ela em vez de {verb} de novo; se for outra, confirme para {verb} mesmo assim.");
    }

    public const string PossibleDuplicateCode = "possible_duplicate";
    public const string ReviewPendingCode = "review_pending";
    public const string ReviewByAuthorCode = "review_by_author";

    /// <summary>"Revisado" (BNK-05a): o aprovador marca o lançamento (ou a aplicação) a partir do extrato como visto. Só com <c>finance.approve</c> (no endpoint) e nunca por quem lançou (M3), salvo a autoaprovação da OP.</summary>
    public async Task<Result<ReconcileResult>> MarkReviewedAsync(Guid reconciliationId, CancellationToken cancellationToken = default)
    {
        var reconciliation = await db.BankReconciliations.FirstOrDefaultAsync(r => r.Id == reconciliationId && (r.Kind == ReconciliationKind.Launch || r.Kind == ReconciliationKind.Application) && r.ReviewRequired, cancellationToken);
        if (reconciliation is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Lançamento a revisar não encontrado.");
        }

        if (reconciliation.ReviewedAt is not null)
        {
            return Error.Conflict("already_reviewed", "Este lançamento já foi revisado.");
        }

        if (reconciliation.CreatedBy is { } author && author == currentUser.UserId && !await SelfReviewAllowedAsync(author, cancellationToken))
        {
            return Error.Forbidden(ReviewByAuthorCode, "Quem lançou não revisa o próprio lançamento: peça a outro aprovador.");
        }

        reconciliation.MarkReviewed(currentUser.UserId, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return new ReconcileResult(reconciliation.Id, reconciliation.Kind, 1, 1, 0, false);
    }

    /// <summary>A mesma regra de autoaprovação da OP (D6): o Proprietário único, ou o que o parâmetro permitir.</summary>
    private async Task<bool> SelfReviewAllowedAsync(Guid me, CancellationToken ct)
    {
        var owners = await users.OwnerIdsAsync(ct);
        return PaymentOrderRules.CanDecide(true, owners.Contains(me), owners.Count, (await parameters.LimitsAsync(ct)).SelfApprovalMode).Allowed;
    }

    /// <summary>A fila do aprovador (BNK-05a): lançamentos a partir do extrato, acima da alçada de quem lançou, ainda sem "Revisado" (e não desfeitos).</summary>
    public async Task<IReadOnlyList<LaunchReviewItem>> ToReviewAsync(CancellationToken cancellationToken = default)
    {
        var rows = await db.BankReconciliations.AsNoTracking().Where(r => (r.Kind == ReconciliationKind.Launch || r.Kind == ReconciliationKind.Application) && r.ReviewRequired && r.ReviewedAt == null && r.UndoneAt == null)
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
        // Limite de cancelamento antes de mexer em qualquer coisa (A1): a transação do desfazer desfaz tudo, mas a recusa tem de vir limpa.
        var limits = await parameters.LimitsAsync(ct);
        if (transactions.Any(t => Math.Abs(t.Amount) > limits.CancelApprovalAmount) && !await CanAsync(StandardActions.Approve, ct))
        {
            return Error.Forbidden("cancel_requires_approval", $"Valor acima de {ReceivableService.Money(limits.CancelApprovalAmount)}: só quem aprova em Caixa e pagamentos pode estornar.");
        }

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
