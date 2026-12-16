using BemAqui.BuildingBlocks.Paging;
using BemAqui.DemoScripts.Retail;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;

namespace BemAqui.DemoScripts.Supermercado;

internal sealed partial class SupermercadoRun
{
    /// <summary>Meses à frente com as despesas fixas lançadas (o fluxo de caixa projeta 12 semanas).</summary>
    private const int BillMonthsAhead = 3;

    /// <summary>Fiado dos clientes que pagam devagar: só é baixado depois de tantos dias; os demais pagam na sexta, o que tem mais de uma semana.</summary>
    private const int SlowFiadoDays = 55;

    /// <summary>
    /// O financeiro do dia: as despesas fixas lançadas com antecedência, os títulos que vencem pagos por ordem de pagamento (o financeiro monta, o dono aprova e baixa)
    /// e os recebimentos do dia (cartão e Pix pela data do repasse; o fiado na sexta, menos o dos clientes que atrasam).
    /// </summary>
    private async Task FinanceDayAsync(int at, DateOnly first)
    {
        day.At(22, 0);
        await BillsAsync(at);
        if (day.Date.DayOfWeek == DayOfWeek.Sunday)
        {
            return;
        }

        await PayDueAsync();
        await ReceiveDueAsync(first);
    }

    private async Task BillsAsync(int at)
    {
        if (at != 0 && day.Date.Day != 1)
        {
            return;
        }

        As(RetailDemo.Finance);
        var account = (await Get<AccountService>().ListAsync(ct)).Where(a => a.AcceptsEntries && a.IsActive && a.Type == AccountType.Expense).OrderBy(a => a.Code, StringComparer.Ordinal).First().Id;
        var payables = Get<PayableService>();
        var month = new DateOnly(day.Date.Year, day.Date.Month, 1);
        var months = at == 0 ? Enumerable.Range(0, BillMonthsAhead + 1) : [BillMonthsAhead];
        foreach (var offset in months)
        {
            var competence = month.AddMonths(offset);
            foreach (var (party, description, amount, dueDay, _) in SupermercadoData.MonthlyBills)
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

    private async Task PayDueAsync()
    {
        As(RetailDemo.Finance);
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

        As(RetailDemo.Owner);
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

    private async Task ReceiveDueAsync(DateOnly first)
    {
        As(RetailDemo.Finance);
        var receivables = Get<ReceivableService>();
        var bank = await BankAccountAsync();
        var fiado = new List<(Guid Id, bool Slow)>();
        for (var i = 0; i < SupermercadoData.FiadoCustomers; i++)
        {
            fiado.Add((await PartyAsync(SupermercadoData.Customers[i]), i >= SupermercadoData.FiadoCustomers - SupermercadoData.SlowFiadoCustomers));
        }

        var fiadoIds = fiado.Select(f => f.Id).ToHashSet();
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
            var open = page.Page.Items.Where(r => r.Status is ReceivableStatus.Open or ReceivableStatus.PartiallyPaid && r.Balance > 0 && !fiadoIds.Contains(r.PartyId)).ToList();
            if (open.Count == 0)
            {
                break;
            }

            foreach (var receivable in open)
            {
                await SettleAsync(receivable);
            }
        }

        // Fiado: quem paga na sexta leva o que tem mais de uma semana; quem atrasa só paga depois de SlowFiadoDays dias.
        var friday = day.Date.DayOfWeek == DayOfWeek.Friday;
        foreach (var (id, slow) in fiado.Where(f => f.Slow || friday))
        {
            var page = await receivables.ListAsync(new ReceivableListQuery(null, null, id, null, null), new PageRequest(1, PageRequest.MaxPageSize), ct);
            foreach (var receivable in page.Page.Items.Where(r => r.Status is ReceivableStatus.Open or ReceivableStatus.PartiallyPaid && r.Balance > 0))
            {
                var age = day.Date.DayNumber - receivable.IssueDate.DayNumber;
                if (slow ? age >= SlowFiadoDays : age >= 7)
                {
                    await SettleAsync(receivable);
                }
            }
        }

        _ = first;
    }
}
