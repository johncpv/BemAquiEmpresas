using System.Globalization;
using System.Text;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.Commercial.Application;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.HR.Application;
using BemAqui.Inventory.Application;
using BemAqui.Parties.Application;
using BemAqui.Production.Application;
using BemAqui.SharedKernel;

namespace BemAqui.DemoScripts.Industria;

/// <summary>
/// Os números do roteiro no fim de um dia (CA 9 e 10): o que a apresentação mostra (margem do PC-2, estouro, parcela vencida, vale do caixa) e as contagens
/// dos cadastros e documentos. Só leitura, pelos mesmos casos de uso das telas; o teste confere com a tolerância declarada.
/// </summary>
public sealed record IndustriaMetrics(
    DateOnly Day, int Items, int Parties, int Employees, int Quotes, int QuotesApproved, int QuotesLost, int QuotesOpen, int Projects, int FabricationOrders,
    int FabricationCompleted, decimal? Pc2BudgetedMarginPct, decimal? Pc2ProjectedMarginPct, decimal Pc2BudgetedCost, decimal Pc2ProjectedCost, decimal Pc2Overdue,
    int Pc2OverdueDays, decimal CurrentBalance, decimal? LowestBalance, DateOnly? LowestDate, int? LowestWeek, IReadOnlyList<decimal> WeeklyBalances, string ProjectLines)
{
    public decimal Pc2Overrun => Pc2ProjectedCost - Pc2BudgetedCost;

    public string Describe()
    {
        var b = new StringBuilder();
        var c = CultureInfo.InvariantCulture;
        b.Append(c, $"dia {Day:yyyy-MM-dd}: itens {Items}, terceiros {Parties}, funcionários {Employees}, orçamentos {Quotes} (aprovados {QuotesApproved}, perdidos {QuotesLost}, ");
        b.Append(c, $"em aberto {QuotesOpen}), projetos {Projects}, OS {FabricationOrders} (concluídas {FabricationCompleted}); ");
        b.Append(c, $"PC-2 margem orçada {Pc2BudgetedMarginPct:0.00}% projetada {Pc2ProjectedMarginPct:0.00}%, custo orçado {Pc2BudgetedCost:0.00} projetado {Pc2ProjectedCost:0.00} ");
        b.Append(c, $"(estouro {Pc2Overrun:0.00}), vencido {Pc2Overdue:0.00} há {Pc2OverdueDays} dias; caixa {CurrentBalance:0.00}, menor {LowestBalance:0.00} em {LowestDate:yyyy-MM-dd} ");
        b.Append(c, $"(semana {LowestWeek}); semanas [{string.Join("; ", WeeklyBalances.Select(w => w.ToString("0", c)))}]; projetos: {ProjectLines}");
        return b.ToString();
    }
}

internal sealed partial class IndustriaRun
{
    /// <summary>Os números no fim do dia, como o dono vê (quem tem custo e financeiro).</summary>
    internal async Task<IndustriaMetrics> MetricsAsync()
    {
        As(IndustriaData.Owner);
        var one = new PageRequest(1, 1);
        var items = (await Get<ItemService>().ListAsync(new ItemListQuery(null, null, null, false), one, ct)).Total;
        var parties = (await Get<PartyService>().ListAsync(new PartyListQuery(null, null, false), one, ct)).Total;
        var employees = (await Get<EmployeeService>().ListAsync(new EmployeeListQuery(null, null, null), one, ct)).Total;
        var quotes = Get<QuoteService>();
        int Count(QuotePage page) => page.Total;
        var all = Count(await quotes.ListAsync(null, null, one, cancellationToken: ct));
        var approved = Count(await quotes.ListAsync(null, "aprovado", one, cancellationToken: ct));
        var lost = Count(await quotes.ListAsync(null, "perdido", one, cancellationToken: ct));
        var open = Count(await quotes.ListAsync(null, "enviado", one, cancellationToken: ct));
        var fabrication = Get<FabricationOrderService>();
        var orders = (await fabrication.ListAsync(new FabricationListQuery(null, null, null, null, false), one, ct)).Total;
        var completed = (await fabrication.ListAsync(new FabricationListQuery(null, null, null, "concluida", false), one, ct)).Total;

        decimal? budgetedPct = null, realizedPct = null;
        decimal budgeted = 0m, realized = 0m, overdue = 0m;
        var overdueDays = 0;
        var projects = new StringBuilder();
        var count = 0;
        foreach (var deal in IndustriaData.Deals.Where(d => d.Outcome == QuoteOutcome.Contract))
        {
            if (await ProjectOfAsync(deal) is not { } project)
            {
                continue;
            }

            count++;
            var costs = await Get<ProjectMarginService>().CostsAsync(project.Id, ct);
            if (costs.IsSuccess)
            {
                projects.Append(CultureInfo.InvariantCulture,
                    $"{deal.Key} {project.Status} receita {costs.Value.Revenue:0} orçado {costs.Value.Total.Budgeted:0} real {costs.Value.Total.Realized:0} compr. {costs.Value.Total.Committed:0} proj. {costs.Value.Total.Projected:0} em conjuntos {costs.Value.ComponentCostInProgress:0} margem {costs.Value.BudgetedMarginPct:0.0}%→{costs.Value.ProjectedMarginPct:0.0}% (real {costs.Value.RealizedMarginPct:0.0}%) [");
                foreach (var line in costs.Value.Lines)
                {
                    projects.Append(CultureInfo.InvariantCulture, $"{line.CostType} {line.Budgeted:0}/{line.Realized:0}/{line.Committed:0}/{line.Projected:0}; ");
                }

                projects.Append("] OS ");
                foreach (var order in await OrdersOfAsync(project.Id))
                {
                    projects.Append(CultureInfo.InvariantCulture, $"{order.Number}:{order.ProductCode}:{order.Status}:{order.Steps.Count(st => st.Status == BemAqui.Production.Domain.ProductionStepStatus.Done)}/{order.Steps.Count}; ");
                }

                projects.Append(" | ");
                if (deal.Rework)
                {
                    budgetedPct = costs.Value.BudgetedMarginPct;
                    realizedPct = costs.Value.ProjectedMarginPct;
                    budgeted = costs.Value.Total.Budgeted;
                    realized = costs.Value.Total.Projected;
                }
            }

            if (deal.Rework)
            {
                var receivables = await Get<ReceivableService>().ListAsync(new ReceivableListQuery(null, null, null, null, null), new PageRequest(1, PageRequest.MaxPageSize), ct);
                foreach (var r in receivables.Page.Items.Where(r => r.ProjectId == project.Id))
                {
                    projects.Append(CultureInfo.InvariantCulture, $" parcela {r.TriggerEvent} {r.Status} vence {r.DueDate:yyyy-MM-dd} saldo {r.Balance:0} vencida {r.IsOverdue};");
                }

                foreach (var r in receivables.Page.Items.Where(r => r.ProjectId == project.Id && r.IsOverdue && r.Balance > 0))
                {
                    overdue += r.Balance;
                    overdueDays = Math.Max(overdueDays, day.Date.DayNumber - r.DueDate!.Value.DayNumber);
                }
            }
        }

        var cash = await Get<CashFlowService>().BuildAsync(new CashFlowQuery("weekly", 84, null, null), ct);
        decimal current = 0m;
        decimal? lowest = null;
        DateOnly? lowestDate = null;
        int? lowestWeek = null;
        IReadOnlyList<decimal> weeks = [];
        if (cash.IsSuccess)
        {
            current = cash.Value.CurrentBalance;
            var projected = cash.Value.Periods.Where(p => p.Projected || p.ContainsToday).ToList();
            weeks = projected.Select(p => p.Balance).ToList();
            if (projected.Count > 0)
            {
                var min = projected.OrderBy(p => p.Balance).First();
                lowest = min.Balance;
                lowestDate = min.End;
                lowestWeek = projected.IndexOf(min) + 1;
            }
        }

        return new IndustriaMetrics(day.Date, items, parties, employees, all, approved, lost, open, count, orders, completed, budgetedPct, realizedPct, budgeted, realized, overdue,
            overdueDays, current, lowest, lowestDate, lowestWeek, weeks, projects.ToString());
    }
}
