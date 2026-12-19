using BemAqui.BuildingBlocks.Paging;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.DemoScripts.Industria;

internal sealed partial class IndustriaRun
{
    /// <summary>Meses à frente com as despesas fixas lançadas (o fluxo de caixa projeta 12 semanas).</summary>
    private const int BillMonthsAhead = 3;

    /// <summary>
    /// O financeiro do dia (CA 9): as despesas fixas lançadas com antecedência, os títulos que vencem hoje pagos por ordem de pagamento (o financeiro monta, o
    /// dono aprova, a tesouraria baixa) e os recebimentos do dia baixados, menos a parcela da fabricação do PC-2, que o cliente atrasa.
    /// </summary>
    private async Task FinanceDayAsync(int at, DateOnly first)
    {
        day.At(13, 0);
        await BillsAsync(at, first);
        await InvestmentAsync(at, first);
        if (!IsWorkday(day.Date))
        {
            return;
        }

        await PayDueAsync();
        await ReceiveDueAsync(first);
    }

    private async Task BillsAsync(int at, DateOnly first)
    {
        if (at != 0 && day.Date.Day != 1)
        {
            return;
        }

        As(IndustriaData.Finance);
        var accounts = await Get<AccountService>().ListAsync(ct);
        var payables = Get<PayableService>();
        var month = new DateOnly(day.Date.Year, day.Date.Month, 1);
        var months = at == 0 ? Enumerable.Range(0, BillMonthsAhead + 1) : [BillMonthsAhead];
        foreach (var offset in months)
        {
            var competence = month.AddMonths(offset);
            foreach (var (party, description, amount, dueOffset, account) in IndustriaData.MonthlyBills)
            {
                var due = competence.AddDays(IndustriaData.BillDueDay(first.AddDays(IndustriaData.HistoryDays), dueOffset) - 1);
                if (due < day.Date)
                {
                    continue;
                }

                var accountId = accounts.First(a => a.AcceptsEntries && (a.Code == account || a.Code.StartsWith(account + ".", StringComparison.Ordinal))).Id;
                var input = new PayableInput(await PartyAsync(party), $"{description} — {competence:MM/yyyy}", accountId, null, amount, day.Date, due, 0m, 0m, 0m, 0m,
                    new PaymentDetailsInput(PaymentMethodKind.Other, Description: "Débito em conta"));
                Ok(await payables.CreateAsync(input, ct), "conta a pagar " + description);
            }
        }
    }

    /// <summary>
    /// O investimento do trimestre (a dobradeira usada que o dono comprou para tirar a dobra de terceiros), em duas parcelas já vencidas: é o que deixa o caixa
    /// de hoje curto para as compras de material dos próximos projetos.
    /// </summary>
    private async Task InvestmentAsync(int at, DateOnly first)
    {
        if (at != IndustriaData.InvestmentDay)
        {
            return;
        }

        As(IndustriaData.Finance);
        var accounts = await Get<AccountService>().ListAsync(ct);
        var account = accounts.First(a => a.AcceptsEntries && (a.Code == "4.1" || a.Code.StartsWith("4.1.", StringComparison.Ordinal))).Id;
        var party = await PartyAsync(IndustriaData.InvestmentSupplier);
        foreach (var (offset, amount, n) in new[] { (5, IndustriaData.InvestmentAmount / 2, 1), (25, IndustriaData.InvestmentAmount / 2, 2) })
        {
            var input = new PayableInput(party, $"Dobradeira hidráulica usada — parcela {n}/2", account, null, amount, day.Date, DayOf(at + offset, first), 0m, 0m, 0m, 0m,
                new PaymentDetailsInput(PaymentMethodKind.Other, Description: "Transferência"));
            Ok(await Get<PayableService>().CreateAsync(input, ct), "investimento na dobradeira");
        }
    }

    private async Task PayDueAsync()
    {
        As(IndustriaData.Finance);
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

        day.At(14, 0);
        As(IndustriaData.Owner);
        var approved = await orders.ApproveAsync(submitted.Value.Summary.Id, new DecisionInput("Pagamentos do dia.", submitted.Value.Version), ct);
        if (approved.IsFailure)
        {
            Note("aprovação da ordem de pagamento", approved.Error);
            return;
        }

        day.At(14, 30);
        As(IndustriaData.Finance);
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

    private async Task<Guid> BankAccountAsync() => (await Get<OpeningService>().StatusAsync(ct)).Accounts[0].Id;

    private async Task ReceiveDueAsync(DateOnly first)
    {
        As(IndustriaData.Finance);
        var receivables = Get<ReceivableService>();
        var page = await receivables.ListAsync(new ReceivableListQuery(null, null, null, null, day.Date), new PageRequest(1, PageRequest.MaxPageSize), ct);
        var pc2 = IndustriaData.Deals.First(d => d.Rework);
        var pc2Project = await ProjectOfAsync(pc2);
        var bank = await BankAccountAsync();
        day.At(15, 0);
        foreach (var receivable in page.Page.Items.Where(r => r.Status is ReceivableStatus.Open or ReceivableStatus.PartiallyPaid && r.Balance > 0 && r.DueDate <= day.Date))
        {
            // O cliente do PC-2 não paga a parcela da fabricação (o "momento uau" do caixa): fica vencida desde o dia do roteiro.
            if (pc2Project is not null && receivable.ProjectId == pc2Project.Id && receivable.TriggerEvent == TriggerEvent.FabricationDone)
            {
                continue;
            }

            var settled = await receivables.SettleAsync(receivable.Id, new SettlementInput(bank, day.Date, receivable.Balance, 0m, 0m, 0m, null, receivable.Version), ct);
            if (settled.IsFailure)
            {
                Note("recebimento de " + receivable.Number, settled.Error);
            }
        }

        // A parcela da fabricação do PC-2 vence no dia da história em que o cliente atrasa (renegociada para antes da instalação, e não paga).
        if (pc2Project is not null && pc2.OverdueFabricationParcelDay is { } overdueDay)
        {
            var target = first.AddDays(overdueDay);
            var all = await receivables.ListAsync(new ReceivableListQuery(null, null, null, null, null), new PageRequest(1, PageRequest.MaxPageSize), ct);
            foreach (var parcel in all.Page.Items.Where(r => r.ProjectId == pc2Project.Id && r.TriggerEvent == TriggerEvent.FabricationDone && r.Status == ReceivableStatus.Open
                && r.DueDate is { } dueDate && dueDate != target && day.Date <= target))
            {
                var changed = await receivables.ChangeDueDateAsync(parcel.Id, new DueDateInput(target, "Combinado com o cliente: parcela da fabricação antes da instalação.", parcel.Version), ct);
                if (changed.IsFailure)
                {
                    Note("vencimento da parcela do PC-2", changed.Error);
                }
            }
        }
    }

    /// <summary>A folha mensal fica fora desta versão do roteiro (o fechamento exige o cálculo e as tabelas do mês): registrado nas lacunas.</summary>
    private static Task PayrollDayAsync() => Task.CompletedTask;
}
