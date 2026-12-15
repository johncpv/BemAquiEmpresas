using BemAqui.BuildingBlocks.Paging;
using BemAqui.Parties.Application;
using BemAqui.Production.Application;
using BemAqui.Production.Domain;
using BemAqui.Purchasing.Application;
using BemAqui.Purchasing.Contracts;

namespace BemAqui.DemoScripts.Industria;

internal sealed partial class IndustriaRun
{
    /// <summary>Dia em que o aço do projeto chega: dois dias depois da compra, ou na véspera da fabricação quando o fornecedor atrasa (MZ-1).</summary>
    private static int ReceiptDay(DemoDeal deal) => deal.FabricationFrom < 900 ? Math.Max(deal.PurchaseDay + 2, deal.FabricationFrom - 1) : deal.PurchaseDay + 2;

    /// <summary>
    /// Compras do projeto (CA 7): no dia da compra, a cotação do aço com as três distribuidoras a partir das faltas que a BOM liberada abriu (ou de uma
    /// solicitação do comprador, se não houver), o pedido para a mais barata, a aprovação do dono e o recebimento pelo almoxarifado.
    /// </summary>
    private async Task PurchasingDayAsync(int at, DateOnly first)
    {
        foreach (var deal in IndustriaData.Deals.Where(d => d.Outcome == QuoteOutcome.Contract))
        {
            if (at == deal.PurchaseDay)
            {
                day.At(10, 0);
                await BuySteelAsync(deal, at, first);
            }

            if (at == ReceiptDay(deal))
            {
                day.At(8, 0);
                await ReceiveAsync(deal, first);
            }
        }
    }

    private async Task BuySteelAsync(DemoDeal deal, int at, DateOnly first)
    {
        if (await ProjectOfAsync(deal) is not { } project)
        {
            return;
        }

        As(IndustriaData.Buyer);
        var requests = Get<PurchaseRequestService>();
        var items = await ItemsAsync();
        var steel = IndustriaData.CoreItems.Where(i => i.Steel).Select(i => items[i.Code].Id).ToHashSet();
        var open = await requests.ByItemAsync(null, project.Id, new PageRequest(1, PageRequest.MaxPageSize), ct);
        var lineIds = open.Items.Where(r => steel.Contains(r.ItemId)).SelectMany(r => r.Requests.Select(q => q.LineId)).ToList();
        if (lineIds.Count == 0)
        {
            // Sem falta aberta pela BOM (MZ-2: BOM ainda em revisão): o comprador pede o aço do projeto à mão, pelo memorial e pelas estruturas.
            var need = SteelNeed(deal);
            var neededBy = DayOf(at, first).AddDays(10);
            var created = Ok(await requests.CreateAsync(new PurchaseRequestInput(project.Id, null, "Aço do projeto (pelo memorial de cálculo).",
                need.Select(n => new PurchaseRequestLineInput(items[n.Key].Id, n.Value, null, neededBy)).ToList()), ct), "solicitação de compra " + deal.Key);
            lineIds = created.Lines.Select(l => l.Id).ToList();
        }

        var rfqs = Get<RfqService>();
        var suppliers = new List<Guid>();
        foreach (var (name, _) in IndustriaData.SteelQuotes)
        {
            suppliers.Add(await PartyAsync(name));
        }

        var rfq = Ok(await rfqs.CreateAsync(new RfqInput(lineIds, null, suppliers, "Aço do projeto " + project.Number), ct), "cotação " + deal.Key);
        var terms = await Get<PartyService>().PaymentTermOptionsAsync(ct);
        var term = terms.FirstOrDefault(t => t.Name.Contains("30/60", StringComparison.Ordinal))?.Id ?? (terms.Count > 0 ? terms[0].Id : null);
        var lead = ReceiptDay(deal) - at;
        var increase = at >= IndustriaData.SteelIncreaseDay ? IndustriaData.SteelIncrease : 1m;
        foreach (var (name, factor) in IndustriaData.SteelQuotes)
        {
            var party = await PartyAsync(name);
            var supplier = rfq.Suppliers.First(s => s.PartyId == party);
            var quotes = new List<RfqQuoteInput>();
            foreach (var line in rfq.Lines)
            {
                var baseCost = IndustriaData.CoreItems.First(i => i.Code == line.ItemCode).BaseCost;
                quotes.Add(new RfqQuoteInput(line.Id, Math.Round(baseCost * increase * factor, 2, MidpointRounding.AwayFromZero), false, null, Math.Max(lead, 1)));
            }

            rfq = Ok(await rfqs.RespondAsync(rfq.Id, supplier.Id, new RfqResponseInput(0m, 0m, term, DayOf(at, first).AddDays(15), null, quotes, rfq.Version), ct),
                $"resposta de {name} ({deal.Key})");
        }

        var selections = rfq.Lines.Select(l => new RfqSelectionInput(l.Id, l.CheapestSupplierId ?? rfq.Suppliers[0].Id, null, null)).ToList();
        rfq = Ok(await rfqs.CloseAsync(rfq.Id, new RfqCloseInput(selections, rfq.Version), ct), "conclusão da cotação " + deal.Key);
        var orders = Ok(await rfqs.GenerateOrdersAsync(rfq.Id, new RfqVersionInput(rfq.Version), ct), "pedidos da cotação " + deal.Key);
        Ok(await rfqs.SubmitOrdersAsync(rfq.Id, ct), "envio dos pedidos para aprovação " + deal.Key);

        day.At(16, 0);
        As(IndustriaData.Owner);
        var purchaseOrders = Get<PurchaseOrderService>();
        foreach (var order in orders.Orders)
        {
            var detail = Ok(await purchaseOrders.DetailAsync(order.PurchaseOrderId, ct), "pedido " + order.Number);
            IndustriaScript.Diagnostics.Enqueue(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{deal.Key} pedido {order.Number} {detail.Lines.Sum(l => l.Quantity * l.UnitPrice):0} ({string.Join(", ", detail.Lines.Select(l => $"{l.ItemCode} {l.Quantity:0.##}"))})"));
            if (detail.Status == PurchaseOrderStatus.PendingApproval)
            {
                Ok(await purchaseOrders.ApproveAsync(order.PurchaseOrderId, new PurchaseOrderDecisionInput("Aprovado: aço do projeto.", detail.Version), ct), "aprovação do pedido " + order.Number);
            }
        }
    }

    /// <summary>O aço do projeto inteiro: o do equipamento (pelo configurador) e o dos conjuntos (pelas estruturas), menos o que há em estoque.</summary>
    private static Dictionary<string, decimal> SteelNeed(DemoDeal deal)
    {
        var steel = IndustriaData.CoreItems.Where(i => i.Steel).Select(i => i.Code).ToHashSet(StringComparer.Ordinal);
        var need = new Dictionary<string, decimal>(StringComparer.Ordinal);
        void Add(string code, decimal qty)
        {
            if (steel.Contains(code))
            {
                need[code] = need.GetValueOrDefault(code) + qty;
            }
        }

        foreach (var (code, qty) in IndustriaData.EquipmentMaterial(deal.Configurator, deal.Answers))
        {
            Add(code, qty);
        }

        foreach (var line in deal.Components)
        {
            foreach (var (code, qty) in IndustriaData.Component(line.Component).Bom)
            {
                Add(code, qty * line.Qty);
            }
        }

        return need.ToDictionary(n => n.Key, n => Math.Ceiling(n.Value), StringComparer.Ordinal);
    }

    private async Task ReceiveAsync(DemoDeal deal, DateOnly first)
    {
        if (await ProjectOfAsync(deal) is not { } project)
        {
            return;
        }

        As(IndustriaData.Stock);
        var orders = Get<PurchaseOrderService>();
        var receipts = Get<GoodsReceiptService>();
        var location = await DefaultLocationAsync();
        var page = await orders.ListAsync(new PurchaseOrderListQuery(PurchaseOrderService.All, null, null, project.Id, null), new PageRequest(1, 50), ct);
        IndustriaScript.Diagnostics.Enqueue($"{deal.Key} recebimento {day.Date:MM-dd}: pedidos {string.Join(", ", page.Items.Select(o => o.Number + " " + o.Status))}");
        foreach (var summary in page.Items.Where(o => o.Status is PurchaseOrderStatus.Approved or PurchaseOrderStatus.Sent or PurchaseOrderStatus.PartiallyReceived))
        {
            var detail = Ok(await orders.DetailAsync(summary.Id, ct), "pedido " + summary.Number);
            var lines = detail.Lines.Where(l => l.Quantity - l.QuantityReceived > 0).Select(l => new GoodsReceiptLineInput(l.Id, l.Quantity - l.QuantityReceived, false, null, null, location)).ToList();
            Ok(await receipts.RegisterAsync(summary.Id, new GoodsReceiptInput(day.Date, null, null, "Conferido na entrada.", lines, detail.Version), ct), "recebimento do pedido " + summary.Number);
        }
    }

    /// <summary>
    /// Instalação terceirizada (CA 8): no dia útil seguinte à fabricação concluída, a OS de instalação com o instalador e o valor do orçamento; começa no
    /// mesmo dia, as etapas vão sendo concluídas e, no quarto dia útil, o checklist e o aceite técnico do cliente.
    /// </summary>
    private async Task InstallationDayAsync(int at, DateOnly first)
    {
        foreach (var deal in IndustriaData.Deals.Where(d => d.Outcome == QuoteOutcome.Contract && d.Installer is not null && at > d.FabricationFrom))
        {
            if (await ProjectOfAsync(deal) is not { } project)
            {
                continue;
            }

            As(IndustriaData.Production);
            var installations = Get<InstallationOrderService>();
            var list = await installations.ListAsync(null, project.Id, new PageRequest(1, 10), ct);
            var existing = list.Items.FirstOrDefault(i => i.Status != ProductionOrderStatus.Cancelled);
            if (existing is null)
            {
                if (project.Status is not ("Fabricated" or "Fabricado"))
                {
                    continue;
                }

                IndustriaScript.Diagnostics.Enqueue(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{deal.Key} fabricado (dia {at}, {day.Date:yyyy-MM-dd})"));
                day.At(9, 0);
                var created = await installations.CreateAsync(new InstallationCreateInput(project.Id, null, await PartyAsync(deal.Installer!), deal.InstallationValue, day.Date, day.Date.AddDays(6)), ct);
                if (created.IsFailure)
                {
                    Note("OS de instalação " + deal.Key, created.Error);
                    continue;
                }

                Ok(await installations.StartAsync(created.Value.Id, new InstallationDateInput(day.Date, created.Value.Version), ct), "início da instalação " + deal.Key);
                continue;
            }

            if (existing.Status != ProductionOrderStatus.InProgress)
            {
                continue;
            }

            day.At(15, 0);
            var detail = Ok(await installations.GetAsync(existing.Id, ct), "OS de instalação " + deal.Key);
            var open = detail.Steps.OrderBy(s => s.Sequence).Where(s => s.CompletedAt is null).ToList();
            if (open.Count > 1)
            {
                // Uma etapa por dia útil; a última ("Entrega técnica") fecha com o aceite.
                Ok(await installations.CompleteStepAsync(existing.Id, open[0].Id, detail.Version, ct), "etapa da instalação " + deal.Key);
                continue;
            }

            foreach (var item in detail.Checklist.Where(c => c.Result is null))
            {
                detail = Ok(await installations.MarkChecklistAsync(existing.Id, item.Id, new InstallationChecklistInput(ChecklistResult.Done, detail.Version), ct), "checklist da instalação " + deal.Key);
            }

            var accepted = await installations.AcceptAsync(existing.Id, new InstallationAcceptInput(day.Date, "Responsável da manutenção do cliente", detail.Version), ct);
            if (accepted.IsFailure)
            {
                Note("aceite da instalação " + deal.Key, accepted.Error);
            }
        }
    }
}
