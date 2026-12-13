using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Finance.Application.Reconciliation;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// <see cref="IChannelExpenses"/> (MKT-00m2 CA 4 a 6): a despesa sem ordem de pagamento do canal, pela opção mais segura. Só numa requisição de pessoa; a conta é
/// conferida de novo aqui (existe, ativa, analítica, nem receita bruta nem Fora da DRE); não aceita período de conciliação fechado; uma por origem e tipo; nunca
/// apagada. Não cria transação: o saldo da conta "Onde o dinheiro cai" não muda (CA 6).
/// </summary>
public sealed class ChannelExpenseService(IFinanceDb db, ICurrentUser currentUser, ReconciliationPeriodGuard period, TimeProvider clock) : IChannelExpenses
{
    public const string UserRequiredCode = "channel_expense_user_required";
    public const string ChangedCode = "channel_expense_changed";
    public const int MaxLines = 20;

    public static string DescriptionFor(string sourceNumber) => $"Tarifas do canal: repasse {sourceNumber}";

    public async Task<Result<IReadOnlyList<ChannelExpenseRef>>> PostAsync(ChannelExpensePost post, CancellationToken cancellationToken = default)
    {
        var added = await AddAsync(post, cancellationToken);
        if (added.IsFailure)
        {
            return added.Error!;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return added;
        }
        catch (DbUpdateException ex) when (db.Database.CurrentTransaction is null && DbErrors.IsUniqueViolation(ex, ChannelExpense.ActiveIndex))
        {
            // Duas chamadas juntas com a mesma chave: a outra gravou primeiro. Solta as desta e devolve as gravadas (a mesma chave nunca lança duas vezes).
            foreach (var entry in db.ChangeTracker.Entries<ChannelExpense>().Where(e => e.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }

            return await AddAsync(post, cancellationToken) is { IsSuccess: true } again && again.Value!.All(r => r.Existing)
                ? again
                : Error.Conflict(ChangedCode, "Outra pessoa lançou as despesas deste repasse agora. Recarregue.");
        }
    }

    public async Task<Result<int>> ReverseAsync(Guid sourceId, string reason, CancellationToken cancellationToken = default)
    {
        var reversed = await ReverseCoreAsync(sourceId, reason, cancellationToken);
        if (reversed.IsSuccess)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return reversed;
    }

    /// <summary>Recusa a chamada fora de uma requisição de pessoa (job, consumidor de evento) e a de aplicativo conectado (CA 5).</summary>
    internal Error? UserRefusal() =>
        currentUser.UserId is null || currentUser.ConnectionId is not null
            ? Error.Forbidden(UserRequiredCode, "A despesa do canal só é lançada na confirmação feita por uma pessoa.")
            : null;

    /// <summary>Confere e acrescenta as despesas sem gravar (a confirmação grava tudo junto, na transação dela).</summary>
    internal async Task<Result<IReadOnlyList<ChannelExpenseRef>>> AddAsync(ChannelExpensePost post, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(post);
        if (UserRefusal() is { } refused)
        {
            return refused;
        }

        var number = post.SourceNumber?.Trim() ?? string.Empty;
        var lines = post.Lines ?? [];
        if (post.SourceId == Guid.Empty || number.Length is 0 or > ChannelExpense.SourceNumberMax || lines.Count is 0 or > MaxLines)
        {
            return Invalid("lines", "Informe o repasse e de 1 a 20 despesas.");
        }

        if (lines.Any(l => l is null || string.IsNullOrWhiteSpace(l.Kind) || l.Kind.Length > ChannelExpense.KindMax) || lines.Select(l => l.Kind).Distinct(StringComparer.Ordinal).Count() != lines.Count)
        {
            return Invalid("lines", "Uma despesa por tipo de tarifa.");
        }

        if (lines.Any(l => l.Amount <= 0 || decimal.Round(l.Amount, 2) != l.Amount))
        {
            return Invalid("lines", "O valor de cada despesa precisa ser maior que zero, em centavos.");
        }

        if (!await db.BankAccounts.AsNoTracking().AnyAsync(a => a.Id == post.BankAccountId, ct))
        {
            return Invalid("bankAccountId", "Conta financeira não encontrada.");
        }

        var accountIds = lines.Select(l => l.AccountId).Distinct().ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        foreach (var line in lines)
        {
            if (!accounts.TryGetValue(line.AccountId, out var account) || !account.IsActive || !account.AcceptsEntries)
            {
                return Invalid("lines", "A conta de uma das tarifas não existe, está inativa ou não recebe lançamento. Escolha outra em Onde lançar cada tarifa.");
            }

            if (account.DreGroup is DreGroup.GrossRevenue or DreGroup.OutsideDre)
            {
                return Invalid("lines", "A tarifa do canal não pode ser lançada em conta de receita bruta nem fora da DRE. Escolha outra em Onde lançar cada tarifa.");
            }
        }

        var centers = lines.Where(l => l.CostCenterId is not null).Select(l => l.CostCenterId!.Value).Distinct().ToList();
        if (centers.Count > 0 && await db.CostCenters.AsNoTracking().CountAsync(c => centers.Contains(c.Id) && c.IsActive, ct) != centers.Count)
        {
            return Invalid("lines", "O centro de custo da conta do canal não existe ou está inativo.");
        }

        if (await period.IsClosedAsync(post.BankAccountId, post.Date, ct))
        {
            return ClosedPeriod(await period.ClosedUntilAsync(post.BankAccountId, ct));
        }

        var existing = await db.ChannelExpenses.AsNoTracking().Where(e => e.SourceId == post.SourceId && e.ReversedAt == null).ToListAsync(ct);
        var result = new List<ChannelExpenseRef>(lines.Count);
        var now = clock.GetUtcNow();
        foreach (var line in lines)
        {
            if (existing.FirstOrDefault(e => e.Kind == line.Kind) is { } found)
            {
                if (found.AccountId != line.AccountId || found.Amount != line.Amount || found.Date != post.Date)
                {
                    return Error.Conflict(ChangedCode, "As despesas deste repasse já foram lançadas com outros valores. Desfaça a confirmação antes.");
                }

                result.Add(new ChannelExpenseRef(found.Id, found.Kind, found.Amount, true));
                continue;
            }

            var expense = new ChannelExpense
            {
                SourceId = post.SourceId, SourceNumber = number, Kind = line.Kind, AccountId = line.AccountId, CostCenterId = line.CostCenterId, BankAccountId = post.BankAccountId,
                Date = post.Date, Amount = line.Amount, Description = DescriptionFor(number), CreatedAt = now, CreatedBy = currentUser.UserId,
            };
            db.ChannelExpenses.Add(expense);
            result.Add(new ChannelExpenseRef(expense.Id, expense.Kind, expense.Amount, false));
        }

        return Result.Success<IReadOnlyList<ChannelExpenseRef>>(result);
    }

    /// <summary>Estorna sem gravar: as despesas ativas da origem ganham quem, quando e o motivo; período fechado recusa.</summary>
    internal async Task<Result<int>> ReverseCoreAsync(Guid sourceId, string reason, CancellationToken ct)
    {
        if (UserRefusal() is { } refused)
        {
            return refused;
        }

        var text = reason?.Trim() ?? string.Empty;
        if (text.Length is 0 or > 200)
        {
            return Invalid("reason", "Informe o motivo (até 200 caracteres).");
        }

        var expenses = await db.ChannelExpenses.Where(e => e.SourceId == sourceId && e.ReversedAt == null).ToListAsync(ct);
        foreach (var expense in expenses)
        {
            if (await period.IsClosedAsync(expense.BankAccountId, expense.Date, ct))
            {
                return ClosedPeriod(await period.ClosedUntilAsync(expense.BankAccountId, ct));
            }
        }

        var now = clock.GetUtcNow();
        foreach (var expense in expenses)
        {
            expense.ReversedAt = now;
            expense.ReversedBy = currentUser.UserId;
            expense.ReversalReason = text;
        }

        return expenses.Count;
    }

    internal static Error ClosedPeriod(DateOnly? until) =>
        Error.Conflict(ReconciliationPeriodGuard.ClosedCode, $"A conciliação desta conta está fechada até {until:dd/MM/yyyy}: nada com data nesse período é lançado nem desfeito por aqui.");

    private static Error Invalid(string field, string message) => ReceivableService.Invalid(field, message);
}
