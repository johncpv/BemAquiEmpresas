using BemAqui.DemoScripts.Retail;
using BemAqui.Inventory.Contracts;
using BemAqui.Purchasing.Application;
using BemAqui.Purchasing.Contracts;

namespace BemAqui.DemoScripts.Supermercado;

internal sealed partial class SupermercadoRun
{
    private static readonly Dictionary<string, SmProduct> ProductByCode = SupermercadoData.Products.ToDictionary(p => p.Code, StringComparer.Ordinal);

    /// <summary>
    /// Compras do dia (CA 7): os fornecedores de perecíveis recebem um pedido por semana; os demais, um por mês, no dia em que o prazo (14, 21 ou 28 dias) faz o
    /// vencimento cair na segunda semana do mês. O comprador cria e envia, o dono aprova, o estoque recebe (frios com lote e validade).
    /// </summary>
    private async Task PurchasingDayAsync(int at, DateOnly first)
    {
        if (at <= 0)
        {
            return;
        }

        var due = new List<int>();
        for (var s = 0; s < SupermercadoData.Suppliers.Count; s++)
        {
            var supplier = SupermercadoData.Suppliers[s];
            var today = supplier.Weekly ? (at + s) % 7 == 0 : day.Date.AddDays(supplier.TermDays).Day == 8 + (s % 7);
            if (today)
            {
                due.Add(s);
            }
        }

        if (due.Count == 0)
        {
            return;
        }

        var store = await StoreAsync();
        var orders = Get<PurchaseOrderService>();
        var terms = await orders.PaymentTermOptionsAsync(ct);
        foreach (var s in due)
        {
            await OrderAsync(s, at, store.StockLocationId, orders, terms);
        }
    }

    private async Task OrderAsync(int supplierIndex, int at, Guid location, PurchaseOrderService orders, IReadOnlyList<PurchasePaymentTermOption> terms)
    {
        var supplier = SupermercadoData.Suppliers[supplierIndex];
        var products = SupermercadoData.Products.Where(p => p.Supplier == supplierIndex).ToList();
        var itemMap = await ItemsAsync();
        var cover = supplier.Weekly ? 8 : 35;
        var term = terms.FirstOrDefault(t => t.Installments.Count == 1 && t.Installments[0].Days == supplier.TermDays) ?? terms[0];
        var divergent = at / 30 == 1 && supplierIndex is 4 or 11;

        var lines = products.Select(p =>
        {
            var qty = (decimal)p.DailyDemand * cover;
            qty = p.Weighable ? Math.Max(2m, Math.Round(qty, 1, MidpointRounding.AwayFromZero)) : Math.Max(6m, Math.Ceiling(qty));
            return new PurchaseOrderLineInput(itemMap[p.Code].Id, qty, null, Math.Round(p.Cost, 4), null);
        }).ToList();

        As(RetailDemo.Buyer);
        day.At(7, 5);
        var created = Ok(await orders.CreateAsync(new PurchaseOrderInput(await PartyAsync(supplier.Name), null, term.Id, day.Date.AddDays(1), 0m, 0m, null, lines), ct), "pedido a " + supplier.Name);
        var submitted = Ok(await orders.SubmitAsync(created.Id, new PurchaseOrderVersionInput(created.Version), ct), "envio do pedido a " + supplier.Name);
        day.At(7, 8);
        As(RetailDemo.Owner);
        var approved = Ok(await orders.ApproveAsync(submitted.Id, new PurchaseOrderDecisionInput("Pedido de reposição.", submitted.Version), ct), "aprovação do pedido a " + supplier.Name);

        if (divergent)
        {
            // A nota veio mais cara que o pedido em alguns itens: o preço é corrigido antes do recebimento (a divergência fica no histórico do pedido).
            foreach (var line in approved.Lines.Take(5))
            {
                var fixedPrice = Math.Round(line.UnitPrice * 1.07m, 4);
                var corrected = await orders.CorrectPriceAsync(approved.Id, line.Id, new PurchaseOrderPriceInput(fixedPrice, "Preço da nota diferente do pedido.", approved.Version), ct);
                if (corrected.IsFailure)
                {
                    Note("correção de preço do pedido " + approved.Number, corrected.Error);
                    break;
                }

                approved = corrected.Value;
                if (approved.Status == PurchaseOrderStatus.PendingApproval)
                {
                    // Acima da tolerância do recebimento o pedido volta para aprovação (o total aprovado ficou para trás): o dono reaprova com o preço da nota antes de receber.
                    approved = Ok(await orders.ApproveAsync(approved.Id, new PurchaseOrderDecisionInput("Reaprovado com o preço da nota.", approved.Version), ct),
                        "reaprovação do pedido " + approved.Number);
                }
            }
        }

        day.At(7, 12);
        As(RetailDemo.Stock);
        var receiptLines = approved.Lines.Select(l =>
        {
            var p = ProductByCode[l.ItemCode];
            var shelf = (p.Index % 3) switch { 0 => 14, 1 => 21, _ => 35 };
            return new GoodsReceiptLineInput(l.Id, l.Quantity, false, p.TracksLot ? $"{p.Code}-{day.Date:yyMMdd}" : null, p.TracksLot ? day.Date.AddDays(shelf) : null, location);
        }).ToList();
        Ok(await Get<GoodsReceiptService>().RegisterAsync(approved.Id, new GoodsReceiptInput(day.Date, null, null, "Entrada da mercadoria do pedido.", receiptLines, approved.Version), ct),
            "recebimento do pedido " + approved.Number);
    }

}
