using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

public sealed partial class CashFlowService
{
    /// <summary>Ordenações aceitas no detalhe do dia (CA 13): fora delas, 422.</summary>
    public static readonly IReadOnlyList<string> DaySorts = ["kind", "amount", "-amount", "description"];

    /// <summary>
    /// O que compõe um dia (CA 10): as transações do dia e, de hoje em diante, os títulos e as recorrentes previstas
    /// (hoje inclui os vencidos em aberto). Cada item tem o link do documento.
    /// </summary>
    public async Task<Result<CashFlowDay>> DayAsync(DateOnly date, Guid? bankAccountId, string? sort, string? scenario = null, string? centers = null, CancellationToken cancellationToken = default)
    {
        var today = BusinessTime.Today(clock);
        sort ??= "kind";
        scenario ??= ScenarioBase;
        if (!DayScenarios.Contains(scenario))
        {
            return ReceivableService.Invalid("scenario", "Escolha o cenário base ou ajustado.");
        }

        if (!DaySorts.Contains(sort))
        {
            return ReceivableService.Invalid("sort", "Ordene por tipo, valor ou descrição.");
        }

        if (date < today.AddDays(-MaxDays) || date > today.AddDays(MaxDays))
        {
            return ReceivableService.Invalid("date", "Escolha um dia de até um ano antes ou depois de hoje.");
        }

        var ids = await AccountIdsAsync(bankAccountId, cancellationToken);
        if (ids is null)
        {
            return Error.NotFound("bank_account_not_found", "Conta não encontrada.");
        }

        // FIN-11 CA 4: o detalhe do dia respeita o filtro por centro de custo; com ele, só a base (como no fluxo).
        var filtered = await costCenters.ReadAsync(centers, cancellationToken);
        if (filtered.IsFailure)
        {
            return filtered.Error!;
        }

        var filter = filtered.Value;
        var items = new List<CashFlowItem>();
        if (date <= today)
        {
            var transactions = await TransactionsOf(ids, filter).Where(t => t.Date == date).OrderBy(t => t.CreatedAt).ToListAsync(cancellationToken);
            items.AddRange(transactions.Select(t => new CashFlowItem("Transaction", t.Id, null, t.Description, null, t.Amount, t.Date, false, false,
                t.ReceivableId is { } r ? "/app/financeiro/receber/" + r : null)));
        }

        var projected = bankAccountId is null && date >= today;
        var adjusted = projected && filter is null && scenario == ScenarioAdjusted;
        if (projected)
        {
            await AddTitlesAsync(items, date, today, !adjusted, filter, cancellationToken);
        }

        if (adjusted)
        {
            await AddAdjustedReceivablesAsync(items, date, today, cancellationToken);
        }

        IEnumerable<CashFlowItem> sorted = sort switch
        {
            "amount" => items.OrderBy(i => i.Amount),
            "-amount" => items.OrderByDescending(i => i.Amount),
            "description" => items.OrderBy(i => i.Description, StringComparer.CurrentCulture),
            _ => items.OrderBy(i => i.Kind, StringComparer.Ordinal).ThenBy(i => i.DueDate),
        };
        return new CashFlowDay(date, projected, sorted.ToList(), adjusted ? ScenarioAdjusted : ScenarioBase, items.Where(i => !i.ShiftedOut).Sum(i => i.Amount));
    }

    private async Task AddTitlesAsync(List<CashFlowItem> items, DateOnly date, DateOnly today, bool includeReceivables, CostCenterFilter? filter, CancellationToken ct)
    {
        var isToday = date == today;
        var receivables = await db.Receivables.AsNoTracking()
            .Where(r => includeReceivables && OpenReceivable.Contains(r.Status) && r.DueDate != null && (r.DueDate == date || (isToday && r.DueDate < today)))
            .WhereCostCenter(filter, r => r.CostCenterId)
            .Select(r => new { r.Id, r.Number, r.Description, r.PartyId, Balance = r.Amount - r.PaidAmount, r.DueDate }).ToListAsync(ct);
        var payables = await db.Payables.AsNoTracking()
            .Where(p => !ClosedPayable.Contains(p.Status) && p.DueDate != null && (p.DueDate == date || (isToday && p.DueDate < today)))
            .WhereCostCenter(filter, p => p.CostCenterId)
            .Select(p => new { p.Id, p.Number, p.Description, p.PartyId, p.PayeeType, p.PayeeId, Balance = p.Amount - p.RetentionIss - p.RetentionInss - p.RetentionIr - p.RetentionPcc - p.PaidAmount, p.DueDate, p.IsEstimate })
            .ToListAsync(ct);
        var recurring = (await OccurrencesAsync(today, date, filter, ct)).Where(o => o.Due == date).ToList();
        var forecasts = includeReceivables && (filter is null || filter.IncludesNone) ? (await SubscriptionForecastsAsync(today, date, ct)).Where(f => f.DueDate == date).ToList() : [];
        var partyIds = receivables.Select(r => r.PartyId).Concat(forecasts.Select(f => f.PartyId)).Concat(payables.Select(p => p.PartyId).OfType<Guid>()).Concat(recurring.Select(o => o.Expense.PartyId)).Distinct().ToList();
        var names = (await parties.FindManyAsync(partyIds, ct)).ToDictionary(p => p.Id, p => p.TradeName ?? p.LegalName);
        items.AddRange(receivables.Select(r => new CashFlowItem("Receivable", r.Id, r.Number, r.Description, names.GetValueOrDefault(r.PartyId), r.Balance, r.DueDate, r.DueDate < today, false, "/app/financeiro/receber/" + r.Id)));
        // Salários (RH-02c CA 7): por funcionário só para quem aprova ou paga; senão, uma linha por folha, sem nome nem valor individual.
        var salaries = payables.Where(p => p.PayeeType == PayeeType.Employee).ToList();
        if (await PayableService.CanSeeEmployeesAsync(permissions, ct))
        {
            foreach (var (id, name) in await PayableService.EmployeeNamesAsync(employees, salaries.Select(p => p.PayeeId), ct))
            {
                names[id] = name;
            }

            items.AddRange(salaries.Select(p => new CashFlowItem("Payable", p.Id, p.Number, p.Description, names.GetValueOrDefault(p.PayeeId), -p.Balance, p.DueDate, p.DueDate < today, p.IsEstimate, "/app/financeiro/pagar/" + p.Id)));
        }
        else
        {
            items.AddRange(salaries.GroupBy(p => PayableService.PayrollGroupLabel(p.Description)).Select(g => new CashFlowItem("Payroll", g.First().Id, null,
                $"{g.Key}: {g.Count()} {(g.Count() == 1 ? "salário" : "salários")}", null, -g.Sum(p => p.Balance), g.Min(p => p.DueDate), g.Any(p => p.DueDate < today), g.Any(p => p.IsEstimate), null)));
        }

        items.AddRange(payables.Where(p => p.PayeeType != PayeeType.Employee).Select(p => new CashFlowItem("Payable", p.Id, p.Number, p.Description, p.PartyId is { } party ? names.GetValueOrDefault(party) : null, -p.Balance, p.DueDate, p.DueDate < today, p.IsEstimate, "/app/financeiro/pagar/" + p.Id)));
        items.AddRange(forecasts.Select(f => ForecastItem(f, names.GetValueOrDefault(f.PartyId))));
        items.AddRange(recurring.Select(o => new CashFlowItem("Recurring", o.Expense.Id, null, o.Expense.Description, names.GetValueOrDefault(o.Expense.PartyId), -o.Amount, o.Due, false, false, "/app/financeiro/recorrentes")));
    }
}
