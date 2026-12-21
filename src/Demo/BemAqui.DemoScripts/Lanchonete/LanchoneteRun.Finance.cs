using System.Globalization;
using System.Text;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Inventory.Application;
using BemAqui.Parties.Application;
using BemAqui.Sales.Contracts;

namespace BemAqui.DemoScripts.Lanchonete;

/// <summary>
/// Os números do mês fechado anterior e do mês antes dele (CA 4 e 5), pelos mesmos casos de uso das telas: faturamento, ticket, custo da mercadoria, taxas de cartão e o
/// resultado. Também as contagens dos cadastros. Só leitura; o teste confere com a tolerância declarada.
/// </summary>
public sealed record LanchoneteMetrics(
    DateOnly Day, int Items, int Parties, int Sales, decimal Revenue, decimal Cost, decimal CardFees, decimal BillsMonth, decimal CostPct, decimal CostPctBefore, decimal Ticket,
    decimal FiadoOpen)
{
    /// <summary>Resultado do mês: faturamento menos o custo da mercadoria, as taxas de cartão e as contas fixas do mês.</summary>
    public decimal Result => Revenue - Cost - CardFees - BillsMonth;

    public string Describe()
    {
        var b = new StringBuilder();
        var c = CultureInfo.InvariantCulture;
        b.Append(c, $"dia {Day:yyyy-MM-dd}: itens {Items}, terceiros {Parties}; mês fechado: vendas {Sales}, faturamento {Revenue:0.00}, ticket {Ticket:0.00}, custo {Cost:0.00} ({CostPct:0.0}%, ");
        b.Append(c, $"antes {CostPctBefore:0.0}%), taxas de cartão {CardFees:0.00}, despesas {BillsMonth:0.00}, resultado {Result:0.00}; fiado em aberto {FiadoOpen:0.00}");
        return b.ToString();
    }
}

internal sealed partial class LanchoneteRun
{
    /// <summary>Meses à frente com as contas fixas lançadas (o fluxo de caixa projeta 12 semanas).</summary>
    private const int BillMonthsAhead = 3;

    /// <summary>
    /// O financeiro do dia, às 23h40: as contas fixas lançadas com antecedência, as que vencem pagas por ordem de pagamento (o financeiro monta, o dono aprova e baixa) e
    /// os recebimentos do dia (cartão e Pix pela data do repasse; o fiado no sábado). A energia do mês do dia 45 é paga com 6 dias de atraso.
    /// </summary>
    private async Task FinanceDayAsync(int at)
    {
        day.At(23, 40);
        await BillsAsync(at);
        if (day.Date.DayOfWeek == DayOfWeek.Sunday)
        {
            return;
        }

        await PayDueAsync(at);
        await ReceiveDueAsync();
    }

    private async Task BillsAsync(int at)
    {
        if (at != 0 && day.Date.Day != 1)
        {
            return;
        }

        As(LanchoneteData.Finance);
        var account = (await Get<AccountService>().ListAsync(ct)).Where(a => a.AcceptsEntries && a.IsActive && a.Type == AccountType.Expense).OrderBy(a => a.Code, StringComparer.Ordinal).First().Id;
        var payables = Get<PayableService>();
        var month = new DateOnly(day.Date.Year, day.Date.Month, 1);
        var months = at == 0 ? Enumerable.Range(0, BillMonthsAhead + 1) : [BillMonthsAhead];
        foreach (var offset in months)
        {
            var competence = month.AddMonths(offset);
            foreach (var (party, description, amount, dueDay) in LanchoneteData.MonthlyBills)
            {
                var due = competence.AddDays(dueDay - 1);
                if (due < day.Date)
                {
                    continue;
                }

                var input = new PayableInput(await PartyAsync(party), $"{description} — {competence:MM/yyyy}", account, null, amount, day.Date, due, 0m, 0m, 0m, 0m,
                    new PaymentDetailsInput(PaymentMethodKind.Other, Description: "Débito em conta"));
                Ok(await payables.CreateAsync(input, ct), "conta a pagar " + description);
            }
        }
    }

    /// <summary>A energia que atrasa: a do mês em que cai o dia <see cref="LanchoneteData.LateEnergyDay"/> da história.</summary>
    private async Task<string> LateEnergyAsync()
    {
        var date = (await FirstDayAsync()).AddDays(LanchoneteData.LateEnergyDay);
        return $"Energia elétrica — {date:MM/yyyy}";
    }

    private async Task PayDueAsync(int at)
    {
        As(LanchoneteData.Finance);
        var payables = Get<PayableService>();
        var page = await payables.ListAsync(new PayableListQuery(null, "aberto", null, null, day.Date), new PageRequest(1, PageRequest.MaxPageSize), ct);
        var late = await LateEnergyAsync();
        var due = page.Page.Items.Where(p => p.Status is PayableStatus.Open or PayableStatus.PartiallyPaid && !p.IsEstimate && p.Balance > 0
            && !(p.Description == late && p.DueDate is { } d && day.Date < d.AddDays(LanchoneteData.LateEnergyDays))).ToList();
        _ = at;
        if (due.Count == 0)
        {
            return;
        }

        foreach (var payable in due.Where(p => p.PaymentMethod is null))
        {
            var method = await payables.SetPaymentMethodAsync(payable.Id, new PaymentMethodInput(new PaymentDetailsInput(PaymentMethodKind.Other, Description: "Débito em conta"), payable.Version), ct);
            if (method.IsFailure)
            {
                Note("forma de pagamento de " + payable.Number, method.Error);
            }
        }

        var orders = Get<PaymentOrderService>();
        var submitted = await orders.SubmitAsync(new PaymentOrderInput(due.Select(p => new PaymentOrderItemInput(p.Id, p.Balance)).ToList(), day.Date), ct);
        if (submitted.IsFailure)
        {
            Note("ordem de pagamento do dia", submitted.Error);
            return;
        }

        As(LanchoneteData.Owner);
        var approved = await orders.ApproveAsync(submitted.Value.Summary.Id, new DecisionInput("Pagamentos do dia.", submitted.Value.Version), ct);
        if (approved.IsFailure)
        {
            Note("aprovação da ordem de pagamento", approved.Error);
            return;
        }

        var order = Ok(await orders.GetAsync(submitted.Value.Summary.Id, ct), "ordem de pagamento");
        if (order.Summary.Status != PaymentOrderStatus.Approved)
        {
            return;
        }

        var paid = await orders.PayAsync(order.Summary.Id, new PayInput(await BankAccountAsync(), day.Date, order.Items.Select(i => new PayItemInput(i.Id, 0m, 0m, 0m)).ToList(), null, order.Version), ct);
        if (paid.IsFailure)
        {
            Note("baixa da ordem de pagamento", paid.Error);
        }
    }

    private async Task ReceiveDueAsync()
    {
        As(LanchoneteData.Finance);
        var receivables = Get<ReceivableService>();
        var bank = await BankAccountAsync();
        var fiado = (await FiadoAsync()).ToHashSet();
        async Task SettleAsync(ReceivableDetail receivable)
        {
            var settled = await receivables.SettleAsync(receivable.Id, new SettlementInput(bank, day.Date, receivable.Balance, 0m, 0m, 0m, null, receivable.Version), ct);
            if (settled.IsFailure)
            {
                Note("recebimento de " + receivable.Number, settled.Error);
            }
        }

        // Cartão e Pix: o que venceu até hoje (a data do repasse da adquirente), em páginas até esvaziar.
        for (var round = 0; round < 40; round++)
        {
            var page = await receivables.ListAsync(new ReceivableListQuery(null, null, null, null, day.Date), new PageRequest(1, PageRequest.MaxPageSize), ct);
            var open = page.Page.Items.Where(r => r.Status is ReceivableStatus.Open or ReceivableStatus.PartiallyPaid && r.Balance > 0 && !fiado.Contains(r.PartyId)).ToList();
            if (open.Count == 0)
            {
                break;
            }

            foreach (var receivable in open)
            {
                await SettleAsync(receivable);
            }
        }

        // Fiado: no sábado, o cliente acerta o que tem mais de uma semana.
        if (day.Date.DayOfWeek != DayOfWeek.Saturday)
        {
            return;
        }

        foreach (var id in fiado)
        {
            var page = await receivables.ListAsync(new ReceivableListQuery(null, null, id, null, null), new PageRequest(1, PageRequest.MaxPageSize), ct);
            foreach (var receivable in page.Page.Items.Where(r => r.Status is ReceivableStatus.Open or ReceivableStatus.PartiallyPaid && r.Balance > 0 && day.Date.DayNumber - r.IssueDate.DayNumber >= 7))
            {
                await SettleAsync(receivable);
            }
        }
    }

    /// <summary>Os números no fim do último dia da história (só nele); nulo nos demais.</summary>
    internal async Task<LanchoneteMetrics?> MetricsAsync()
    {
        var today = BusinessTime.Today(Get<TimeProvider>());
        if (day.Date < today.AddDays(-1))
        {
            return null;
        }

        As(LanchoneteData.Owner);
        var one = new PageRequest(1, 1);
        var itemCount = (await Get<ItemService>().ListAsync(new ItemListQuery(null, null, null, false), one, ct)).Total;
        var partyCount = (await Get<PartyService>().ListAsync(new PartyListQuery(null, null, false), one, ct)).Total;

        var closedStart = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        var closedEnd = closedStart.AddMonths(1).AddDays(-1);
        var margins = Get<ISaleMargins>();
        var sales = await margins.ForPeriodAsync(SaleChannel.Pos, closedStart, closedEnd, ct);
        var before = await margins.ForPeriodAsync(SaleChannel.Pos, closedStart.AddMonths(-1), closedStart.AddDays(-1), ct);
        var revenue = sales.Sum(s => s.Revenue);
        var cost = sales.Sum(s => s.Cost ?? 0m);
        var revenueBefore = before.Sum(s => s.Revenue);
        var costBefore = before.Sum(s => s.Cost ?? 0m);

        // Taxas de cartão: a taxa prevista dos recebíveis das vendas do mês fechado (débito D+1, crédito D+30).
        decimal fees = 0, fiadoOpen = 0;
        var receivables = Get<ReceivableService>();
        var fiado = (await FiadoAsync()).ToHashSet();
        for (var pageNo = 1; pageNo < 200; pageNo++)
        {
            var page = await receivables.ListAsync(new ReceivableListQuery(null, null, null, closedStart, closedEnd.AddDays(35), Origin: "vendas"), new PageRequest(pageNo, PageRequest.MaxPageSize), ct);
            fees += page.Page.Items.Where(r => r.IssueDate >= closedStart && r.IssueDate <= closedEnd).Sum(r => r.ExpectedFee ?? 0m);
            if (page.Page.Items.Count < PageRequest.MaxPageSize)
            {
                break;
            }
        }

        foreach (var id in fiado)
        {
            var page = await receivables.ListAsync(new ReceivableListQuery(null, null, id, null, null), new PageRequest(1, PageRequest.MaxPageSize), ct);
            fiadoOpen += page.Page.Items.Where(r => r.Status is ReceivableStatus.Open or ReceivableStatus.PartiallyPaid).Sum(r => r.Balance);
        }

        return new LanchoneteMetrics(day.Date, itemCount, partyCount, sales.Count, revenue, cost, Math.Round(fees, 2), LanchoneteData.MonthlyBills.Sum(b => b.Amount),
            revenue == 0 ? 0 : Math.Round(cost / revenue * 100m, 1), revenueBefore == 0 ? 0 : Math.Round(costBefore / revenueBefore * 100m, 1),
            sales.Count == 0 ? 0 : Math.Round(revenue / sales.Count, 2), fiadoOpen);
    }
}
