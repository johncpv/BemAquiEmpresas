using System.Globalization;
using System.Text;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.Commercial.Application;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.HR.Application;
using BemAqui.Inventory.Application;
using BemAqui.Parties.Application;
using BemAqui.Pos.Application;
using BemAqui.Pos.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.DemoScripts.Oficina;

/// <summary>
/// Os números da oficina no fim de um dia: contagens do que a apresentação mostra e o financeiro do último mês (30 dias). Só leitura, pelos mesmos casos de uso das telas;
/// o teste confere com a tolerância declarada.
/// </summary>
public sealed record OficinaMetrics(
    DateOnly Day, int Items, int Parties, int Employees, int Quotes, int QuotesApproved, int QuotesLost, int QuotesOpen, int QuotesOpenOverFiveDays, int Projects, int ProjectsDelivered,
    int ProjectsInProgress, int ProjectsWaitingPart, decimal Overdue, int OverdueDays, decimal Revenue30, decimal Ticket30, int CounterSales30, decimal CounterRevenue30,
    decimal CounterMarginPct30, int CashSessionsClosed, int CashSessionsOpen)
{
    public string Describe()
    {
        var c = CultureInfo.InvariantCulture;
        var b = new StringBuilder();
        b.Append(c, $"dia {Day:yyyy-MM-dd}: itens {Items}, terceiros {Parties}, funcionários {Employees}, orçamentos {Quotes} (aprovados {QuotesApproved}, perdidos {QuotesLost}, em aberto {QuotesOpen}, ");
        b.Append(c, $"sem resposta há mais de 5 dias {QuotesOpenOverFiveDays}), projetos {Projects} (concluídos {ProjectsDelivered}, em andamento {ProjectsInProgress}, parados por peça {ProjectsWaitingPart}); ");
        b.Append(c, $"vencido {Overdue:0.00} há {OverdueDays} dias; 30 dias: faturamento {Revenue30:0.00}, ticket {Ticket30:0.00}; ");
        b.Append(c, $"balcão em 30 dias: vendas {CounterSales30}, faturamento {CounterRevenue30:0.00}, margem {CounterMarginPct30:0.0}%; caixas fechados {CashSessionsClosed}, abertos {CashSessionsOpen}");
        return b.ToString();
    }
}

internal sealed partial class OficinaRun
{
    /// <summary>Lança no primeiro dia as despesas fixas do mês e do seguinte e, dia 1 de cada mês, as do mês seguinte (o fluxo de caixa projeta o que vem).</summary>
    private async Task BillsAsync(int at)
    {
        if (at != 0 && day.Date.Day != 1)
        {
            return;
        }

        As(OficinaData.Finance);
        var payables = Get<PayableService>();
        var month = new DateOnly(day.Date.Year, day.Date.Month, 1);
        var months = at == 0 ? new[] { 0, 1 } : [1];
        foreach (var offset in months)
        {
            var competence = month.AddMonths(offset);
            foreach (var (party, description, amount, dueDay, account) in OficinaData.MonthlyBills)
            {
                var due = competence.AddDays(dueDay - 1);
                if (due < day.Date)
                {
                    continue;
                }

                var input = new PayableInput(await PartyAsync(party), $"{description} — {competence:MM/yyyy}", await AccountAsync(account), null, amount, day.Date, due, 0m, 0m, 0m, 0m,
                    new PaymentDetailsInput(PaymentMethodKind.Other, Description: "Débito em conta"));
                Ok(await payables.CreateAsync(input, ct), "conta a pagar " + description);
            }
        }
    }

    /// <summary>
    /// As 4 frotas recebem a fatura mensal da manutenção preventiva (contorno do boleto mensal: o título é lançado, sem boleto do banco). Vence 10 dias depois; a última da
    /// primeira frota fica sem pagamento (R$ 7.200 vencidos há 20 dias).
    /// </summary>
    private async Task FleetInvoicesAsync(int at)
    {
        if (!OficinaData.FleetInvoiceDays.Contains(at))
        {
            return;
        }

        As(OficinaData.Finance);
        var account = await AccountAsync("1.2");
        foreach (var fleet in OficinaData.Fleets)
        {
            var input = new ReceivableInput(await PartyAsync(fleet.Name), $"{FleetInvoice} — {day.Date:MM/yyyy}", account, null, null, fleet.Monthly, day.Date, day.Date.AddDays(10));
            Ok(await Get<ReceivableService>().CreateAsync(input, ct), "fatura da frota " + fleet.Trade);
        }
    }

    private const string FleetInvoice = "Manutenção preventiva da frota (fatura mensal)";

    /// <summary>Retorno em garantia (CA 5): o serviço refeito sem cobrança tem só o custo da peça; sem OS de garantia no produto, vira despesa lançada com a placa na descrição.</summary>
    private async Task WarrantyAsync(int at)
    {
        foreach (var (warrantyDay, cost) in OficinaData.Warranty)
        {
            if (warrantyDay != at)
            {
                continue;
            }

            As(OficinaData.Finance);
            var vehicle = OficinaData.Vehicles[(warrantyDay * 13) % OficinaData.Vehicles.Count];
            var input = new PayableInput(await PartyAsync(OficinaData.Suppliers[0]), $"Peça do retorno em garantia — {vehicle.Label}", await AccountAsync("2.6"), null, cost, day.Date, day.Date.AddDays(7), 0m, 0m, 0m, 0m,
                new PaymentDetailsInput(PaymentMethodKind.Other, Description: "Débito em conta"));
            Ok(await Get<PayableService>().CreateAsync(input, ct), "peça do retorno em garantia");
        }
    }

    private async Task FinanceDayAsync(DateOnly first)
    {
        day.At(17, 30);
        await PayDueAsync();
        await ReceiveDueAsync(first);
    }

    private async Task PayDueAsync()
    {
        As(OficinaData.Finance);
        var payables = Get<PayableService>();
        var page = await payables.ListAsync(new PayableListQuery(null, "aberto", null, null, day.Date), new PageRequest(1, PageRequest.MaxPageSize), ct);
        var due = page.Page.Items.Where(p => p.Status is PayableStatus.Open or PayableStatus.PartiallyPaid && !p.IsEstimate && p.Balance > 0).ToList();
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

        As(OficinaData.Owner);
        var approved = await orders.ApproveAsync(submitted.Value.Summary.Id, new DecisionInput("Pagamentos do dia.", submitted.Value.Version), ct);
        if (approved.IsFailure)
        {
            Note("aprovação da ordem de pagamento", approved.Error);
            return;
        }

        As(OficinaData.Finance);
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

    /// <summary>Recebe o que venceu (Pix ou cartão no ato do cliente pessoa; a frota paga a fatura mensal no vencimento), menos a fatura vencida da primeira frota.</summary>
    private async Task ReceiveDueAsync(DateOnly first)
    {
        As(OficinaData.Finance);
        var receivables = Get<ReceivableService>();
        var bank = await BankAccountAsync();
        var overdueFleet = await PartyAsync(OficinaData.Fleets[0].Name);
        var overdueIssue = first.AddDays(OficinaData.FleetInvoiceDays[^1]);
        var page = await receivables.ListAsync(new ReceivableListQuery(null, "aberto", null, null, day.Date), new PageRequest(1, PageRequest.MaxPageSize), ct);
        foreach (var receivable in page.Page.Items.Where(r => r.Balance > 0 && r.DueDate <= day.Date))
        {
            if (receivable.PartyId == overdueFleet && receivable.Description.StartsWith(FleetInvoice, StringComparison.Ordinal) && receivable.IssueDate == overdueIssue)
            {
                continue;
            }

            var settled = await receivables.SettleAsync(receivable.Id, new SettlementInput(bank, day.Date, receivable.Balance, 0m, 0m, 0m, null, receivable.Version), ct);
            if (settled.IsFailure)
            {
                Note("recebimento de " + receivable.Number, settled.Error);
            }
        }
    }

    /// <summary>Os números no fim do dia, como o dono vê.</summary>
    internal async Task<OficinaMetrics> MetricsAsync()
    {
        As(OficinaData.Owner);
        var one = new PageRequest(1, 1);
        var items = (await Get<ItemService>().ListAsync(new ItemListQuery(null, null, null, false), one, ct)).Total;
        var parties = (await Get<PartyService>().ListAsync(new PartyListQuery(null, null, false), one, ct)).Total;
        var employees = (await Get<EmployeeService>().ListAsync(new EmployeeListQuery(null, null, null), one, ct)).Total;
        var quotes = Get<QuoteService>();
        var all = (await quotes.ListAsync(null, null, one, cancellationToken: ct)).Total;
        var approved = (await quotes.ListAsync(null, "aprovado", one, cancellationToken: ct)).Total;
        var lost = (await quotes.ListAsync(null, "perdido", one, cancellationToken: ct)).Total;
        var sent = await quotes.ListAsync(null, "enviado", new PageRequest(1, PageRequest.MaxPageSize), cancellationToken: ct);
        var older = sent.Items.Count(q => DateOnly.FromDateTime(q.CreatedAt.UtcDateTime) < day.Date.AddDays(-5));
        var projects = Get<ProjectService>();
        var total = (await projects.ListAsync(null, null, null, null, one, "servico", ct)).Total;
        // Concluídos = entregues (ainda com título em aberto, como a fatura da frota) + encerrados (entregues e pagos: o contrato conclui e o projeto encerra sozinho).
        var delivered = (await projects.ListAsync(null, "entregue", null, null, one, "servico", ct)).Total
            + (await projects.ListAsync(null, "encerrado", null, null, one, "servico", ct)).Total;
        var open = await projects.ListAsync(null, "andamento", null, null, new PageRequest(1, PageRequest.MaxPageSize), "servico", ct);
        var waiting = 0;
        var orders = Get<Purchasing.Application.PurchaseOrderService>();
        foreach (var row in open.Items)
        {
            var list = await orders.ListAsync(new Purchasing.Application.PurchaseOrderListQuery(Purchasing.Application.PurchaseOrderService.All, null, null, row.Id, null), new PageRequest(1, 10), ct);
            if (list.Items.Any(o => o.Status is not (Purchasing.Contracts.PurchaseOrderStatus.Received or Purchasing.Contracts.PurchaseOrderStatus.Cancelled)))
            {
                waiting++;
            }
        }

        var receivables = Get<ReceivableService>();
        var overdue = await receivables.ListAsync(new ReceivableListQuery(null, "vencido", null, null, null), one, ct);
        var oldest = (await receivables.ListAsync(new ReceivableListQuery(null, "vencido", null, null, null), new PageRequest(1, 20), ct)).Page.Items;
        var overdueDays = oldest.Count == 0 ? 0 : oldest.Max(r => day.Date.DayNumber - (r.DueDate ?? day.Date).DayNumber);
        var revenue = 0m;
        var orderRevenue = 0m;
        var count = 0;
        var windowStart = day.Date.AddDays(-29);
        // O faturamento da oficina é o dos serviços e das faturas das frotas emitidos nos 30 dias (o título do serviço nasce na aprovação: o da entrega e o
        // que ainda espera a entrega, sem vencimento); o recebível das vendas do balcão (Pix e cartão) fica no número do balcão. Até 19/12/2026 a conta pedia
        // vencimento até D+10, o que deixava de fora o serviço da frota (paga 30 dias depois da entrega) e o que estava em andamento: uns 15 de cerca de 110.
        foreach (var query in new[] { new ReceivableListQuery(null, null, null, windowStart, null), new ReceivableListQuery(null, "previsto", null, null, null) })
        {
            for (var pageNumber = 1; ; pageNumber++)
            {
                var page = await receivables.ListAsync(query, new PageRequest(pageNumber, PageRequest.MaxPageSize), ct);
                foreach (var r in page.Page.Items.Where(r => r.Status != ReceivableStatus.Cancelled && r.IssueDate >= windowStart && r.IssueDate <= day.Date
                    && r.Origin is not (DocumentOrigin.Sale or DocumentOrigin.CardSettlement) && (query.Situation is not null || r.Status != ReceivableStatus.Planned)))
                {
                    revenue += r.Amount;
                    if (!r.Description.StartsWith(FleetInvoice, StringComparison.Ordinal))
                    {
                        orderRevenue += r.Amount;
                        count++;
                    }
                }

                if (pageNumber * PageRequest.MaxPageSize >= page.Page.Total)
                {
                    break;
                }
            }
        }

        // O balcão (DEMO-08b): as vendas do caixa nos últimos 30 dias, com a margem da baixa do estoque, e os turnos de caixa.
        var counter = await Get<ISaleMargins>().ForPeriodAsync(SaleChannel.Pos, windowStart, day.Date, ct);
        var counterRevenue = counter.Sum(s => s.Revenue);
        // A margem só com as vendas que já têm o custo da baixa (a venda sem custo fica fora da margem, nunca com custo zero, como na retaguarda).
        var costed = counter.Where(s => s.Cost is not null).ToList();
        var costedRevenue = costed.Sum(s => s.Revenue);
        var counterCost = costed.Sum(s => s.Cost!.Value);
        var sessions = (await Get<CashSessionQueries>().ListAsync(new CashSessionFilter(), ct)).Items;
        var openSessions = sessions.Count(s => s.Status is CashSessionStatus.Open or CashSessionStatus.Counting);

        return new OficinaMetrics(day.Date, items, parties, employees, all, approved, lost, sent.Total, older, total, delivered, open.Total, waiting, overdue.Totals.Overdue, overdueDays, revenue,
            count == 0 ? 0m : Math.Round(orderRevenue / count, 2), counter.Count, counterRevenue, costedRevenue == 0 ? 0m : Math.Round((costedRevenue - counterCost) / costedRevenue * 100m, 1),
            sessions.Count - openSessions, openSessions);
    }
}
