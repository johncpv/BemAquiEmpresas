using BemAqui.Inventory.Application;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Purchasing.Application;
using BemAqui.Purchasing.Contracts;

namespace BemAqui.DemoScripts.Lanchonete;

internal sealed partial class LanchoneteRun
{
    /// <summary>Cobertura do pedido (dias de uso): de terça a sexta e de sexta a terça, com a folga do fim de semana.</summary>
    private const double CoverDays = 6.0;

    /// <summary>
    /// As compras da manhã de terça e de sexta: cada fornecedor recebe um pedido que repõe os insumos dele até a cobertura (o saldo do estoque já tem a baixa das vendas).
    /// O financeiro cria e envia, o dono aprova, o financeiro recebe. A partir de D-40, a Distribuidora Fictícia de Frios cobra a tabela nova.
    /// </summary>
    private async Task PurchasingDayAsync(int at)
    {
        if (at <= 0 || day.Date.DayOfWeek is not (DayOfWeek.Tuesday or DayOfWeek.Friday))
        {
            return;
        }

        var store = await StoreAsync();
        var map = await ItemsAsync();
        var supplies = LanchoneteData.Supplies.ToList();
        var balances = (await Get<IStockBalances>().GetAsync(supplies.Select(s => map[s.Code].Id).ToList(), store.StockLocationId, ct))
            .GroupBy(b => b.ItemId).ToDictionary(g => g.Key, g => g.Sum(b => b.OnHand));
        var orders = Get<PurchaseOrderService>();
        var terms = await orders.PaymentTermOptionsAsync(ct);
        for (var s = 0; s < LanchoneteData.Suppliers.Count; s++)
        {
            var lines = new List<PurchaseOrderLineInput>();
            foreach (var supply in supplies.Where(x => x.Supplier == s))
            {
                var use = (decimal)LanchoneteData.DailyUse(supply);
                var onHand = balances.GetValueOrDefault(map[supply.Code].Id);
                var qty = (use * (decimal)CoverDays) - Math.Max(0m, onHand);
                if (qty < use)
                {
                    continue;
                }

                qty = supply.Unit == "UN" ? Math.Ceiling(qty) : Math.Round(qty, 1, MidpointRounding.AwayFromZero);
                lines.Add(new PurchaseOrderLineInput(map[supply.Code].Id, qty, null, LanchoneteData.CostAt(supply, at), null));
            }

            if (lines.Count > 0)
            {
                await OrderAsync(s, lines, store.StockLocationId, orders, terms);
            }
        }
    }

    private async Task OrderAsync(int supplierIndex, List<PurchaseOrderLineInput> lines, Guid location, PurchaseOrderService orders, IReadOnlyList<PurchasePaymentTermOption> terms)
    {
        var name = LanchoneteData.Suppliers[supplierIndex];
        var days = LanchoneteData.SupplierTerms[supplierIndex];
        var term = terms.FirstOrDefault(t => t.Installments.Count == 1 && t.Installments[0].Days == days) ?? terms[0];

        As(LanchoneteData.Finance);
        day.At(8, 5 + supplierIndex);
        var created = Ok(await orders.CreateAsync(new PurchaseOrderInput(await PartyAsync(name), null, term.Id, day.Date, 0m, 0m, null, lines), ct), "pedido a " + name);
        var submitted = Ok(await orders.SubmitAsync(created.Id, new PurchaseOrderVersionInput(created.Version), ct), "envio do pedido a " + name);
        As(LanchoneteData.Owner);
        var approved = Ok(await orders.ApproveAsync(submitted.Id, new PurchaseOrderDecisionInput("Reposição de insumos.", submitted.Version), ct), "aprovação do pedido a " + name);

        day.At(9, 30 + supplierIndex);
        As(LanchoneteData.Finance);
        var receipt = approved.Lines.Select(l => new GoodsReceiptLineInput(l.Id, l.Quantity, false, null, null, location)).ToList();
        Ok(await Get<GoodsReceiptService>().RegisterAsync(approved.Id, new GoodsReceiptInput(day.Date, null, null, "Entrada dos insumos do pedido.", receipt, approved.Version), ct),
            "recebimento do pedido " + approved.Number);
    }

    /// <summary>Inventário dos insumos em D-30, antes de abrir: a contagem acha a perda de batata congelada (3,5 kg) e de queijo (1,2 kg), aprovada pelo dono.</summary>
    private async Task StockCountAsync(int at)
    {
        if (at != LanchoneteData.HistoryDays - 30)
        {
            return;
        }

        var store = await StoreAsync();
        var map = await ItemsAsync();
        var lines = new List<StockAdjustmentLineInput>
        {
            new(map["IN019"].Id, null, -3.5m, null),
            new(map["IN008"].Id, null, -0.6m, null),
            new(map["IN009"].Id, null, -0.6m, null),
        };

        day.At(10, 0);
        As(LanchoneteData.Finance);
        var adjustments = Get<StockAdjustmentService>();
        var created = await adjustments.CreateAsync(new StockAdjustmentInput(store.StockLocationId, StockAdjustmentMode.Delta, StockAdjustmentReason.Loss,
            "Inventário dos insumos: batata congelada descongelada e queijo vencido.", lines), ct);
        if (created.IsFailure)
        {
            Note("inventário de D-30", created.Error);
            return;
        }

        As(LanchoneteData.Owner);
        var approved = await adjustments.ApproveAsync(created.Value.Id, new StockAdjustmentDecisionInput("Inventário conferido.", created.Value.Version), ct);
        if (approved.IsFailure)
        {
            Note("aprovação do inventário de D-30", approved.Error);
        }
    }
}
