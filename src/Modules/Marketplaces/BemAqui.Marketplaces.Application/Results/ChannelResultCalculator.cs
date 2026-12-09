using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;

namespace BemAqui.Marketplaces.Application.Results;

/// <summary>
/// Um pedido do canal no período, já com as contas do resultado (MKT-00n). A margem, a receita e o custo vêm do Vendas (<see cref="SaleMargin"/>); aqui só entram as
/// tarifas e o imposto. <c>InPeriod</c> falso: a venda é de outro período e a linha só leva a devolução concluída no período (sem tarifa nem imposto: não conta duas vezes).
/// </summary>
internal sealed record OrderFigure(
    ChannelOrder Order,
    SaleMargin Sale,
    bool InPeriod,
    DateOnly Date,
    decimal SaleRevenue,
    decimal Revenue,
    decimal Returns,
    decimal Units,
    decimal? Cost,
    decimal? Margin,
    decimal FeesExpected,
    decimal? FeesFinal,
    decimal? Tax,
    ChannelTaxState? TaxState,
    bool FeesToConfirm,
    bool PayoutPending,
    bool BelowMinimum)
{
    public decimal FeesBest => FeesFinal ?? FeesExpected;

    public decimal? LeftoverExpected => ChannelResultRules.Leftover(Margin, FeesExpected, Tax);

    public decimal? LeftoverFinal => FeesFinal is { } final ? ChannelResultRules.Leftover(Margin, final, Tax) : null;

    public decimal? LeftoverBest => LeftoverFinal ?? LeftoverExpected;

    public bool IsFinal => FeesFinal is not null;

    public bool HasCost => Margin is not null;
}

/// <summary>
/// As contas puras do Resultado do canal (MKT-00n CA 5, 6, 15 e 16): monta o pedido a partir da margem do Vendas, soma os totais e rateia por produto. Não lê banco e
/// não calcula margem de venda: só soma e subtrai o que recebe.
/// </summary>
internal static class ChannelResultCalculator
{
    public static OrderFigure Build(ChannelOrder order, SaleMargin sale, DateOnly from, DateOnly to, decimal? estimatedPercent, bool belowMinimum)
    {
        var inPeriod = sale.BusinessDate >= from && sale.BusinessDate <= to;
        var periodReturns = sale.Returns.Where(r => r.BusinessDate >= from && r.BusinessDate <= to).ToList();
        var returns = periodReturns.Sum(r => r.Amount);
        var revenue = (inPeriod ? sale.Revenue : 0m) - returns;
        decimal? cost = sale.Cost is { } c ? (inPeriod ? c : 0m) : null;
        decimal? margin = sale.Margin is { } m ? (inPeriod ? m : 0m) - returns : null;
        var date = inPeriod ? sale.BusinessDate : periodReturns.Max(r => r.BusinessDate);
        if (!inPeriod)
        {
            return new OrderFigure(order, sale, false, date, 0m, revenue, returns, 0m, cost, margin, 0m, null, null, null, false, false, false);
        }

        var feesExpected = ChannelResultRules.Fees(order.Fees, ChannelFeeStage.Expected);
        var feesFinal = ChannelResultRules.Fees(order.Fees, ChannelFeeStage.Final);
        var (tax, state) = ChannelResultRules.Tax(sale.Revenue, order.TaxAmount, order.TaxSource, estimatedPercent);
        return new OrderFigure(order, sale, true, date, sale.Revenue, revenue, returns, sale.Lines.Sum(l => l.Quantity), cost, margin, feesExpected ?? 0m, feesFinal, tax, state,
            feesExpected is null && feesFinal is null, feesFinal is null && order.Status == ChannelOrderStatus.Delivered, belowMinimum);
    }

    public static ChannelResultTotals Totals(IReadOnlyCollection<OrderFigure> figures, bool canSeeCost)
    {
        var sales = figures.Where(f => f.InPeriod).ToList();
        var costed = figures.Where(f => f.HasCost).ToList();
        var costedRevenue = costed.Sum(f => f.Revenue);
        var leftoverExpected = costed.Sum(f => f.LeftoverExpected!.Value);
        var leftoverBest = costed.Sum(f => f.LeftoverBest!.Value);
        var saleRevenue = sales.Sum(f => f.SaleRevenue);
        var confirmed = ChannelResultRules.ConfirmedPercent(sales.Where(f => f.IsFinal).Sum(f => f.SaleRevenue), saleRevenue);
        var allFinal = sales.Count > 0 && sales.All(f => f.IsFinal);
        if (!canSeeCost)
        {
            return new ChannelResultTotals(sales.Count, sales.Sum(f => f.Units), figures.Sum(f => f.Revenue), figures.Sum(f => f.Returns), null, null, null, null, null, null, null,
                null, null, confirmed, allFinal, 0, 0, 0, 0);
        }

        return new ChannelResultTotals(
            sales.Count, sales.Sum(f => f.Units), figures.Sum(f => f.Revenue), figures.Sum(f => f.Returns), costed.Sum(f => f.Cost!.Value), costed.Sum(f => f.Margin!.Value),
            sales.Sum(f => f.FeesExpected), sales.Sum(f => f.FeesBest), sales.Sum(f => f.Tax ?? 0m), leftoverExpected, leftoverBest,
            ChannelResultRules.Percent(leftoverExpected, costedRevenue), ChannelResultRules.Percent(leftoverBest, costedRevenue), confirmed, allFinal,
            sales.Count(f => !f.HasCost), sales.Count(f => f.TaxState == ChannelTaxState.Estimated), sales.Count(f => f.TaxState == ChannelTaxState.Missing),
            sales.Count(f => f.PayoutPending));
    }

    public static ChannelResultOrderRow Row(OrderFigure f, bool canSeeCost)
    {
        var noCostProduct = f.HasCost ? null : f.Sale.Lines.FirstOrDefault(l => l.Cost is null)?.ProductId ?? (f.Sale.Lines.Count > 0 ? f.Sale.Lines[0].ProductId : null);
        if (!canSeeCost)
        {
            return new ChannelResultOrderRow(f.Order.Id, f.Order.SalesOrderId, f.Order.AccountId, f.Order.ExternalId, f.Date, f.Revenue, f.Units, f.Returns, null, null, null,
                null, null, null, null, null, null, null, f.IsFinal ? "Final" : "Expected", false, f.PayoutPending, f.FeesToConfirm, !f.InPeriod, false, null);
        }

        return new ChannelResultOrderRow(f.Order.Id, f.Order.SalesOrderId, f.Order.AccountId, f.Order.ExternalId, f.Date, f.Revenue, f.Units, f.Returns, f.Cost, f.Margin,
            f.InPeriod ? f.FeesExpected : null, f.FeesFinal, f.Tax, f.TaxState?.ToString(), f.LeftoverExpected, f.LeftoverFinal,
            ChannelResultRules.Percent(f.LeftoverExpected, f.Revenue), ChannelResultRules.Percent(f.LeftoverFinal, f.Revenue), f.IsFinal ? "Final" : "Expected", !f.HasCost,
            f.PayoutPending, f.FeesToConfirm, !f.InPeriod, f.BelowMinimum, noCostProduct);
    }

    /// <summary>As tarifas por tipo neutro (CA 5): as previstas e as melhores conhecidas (as do repasse quando o pedido já tem).</summary>
    public static IReadOnlyList<ChannelResultFeeKind> FeesByKind(IEnumerable<OrderFigure> figures)
    {
        var expected = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var best = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var f in figures.Where(f => f.InPeriod))
        {
            foreach (var fee in f.Order.Fees)
            {
                if (fee.Stage == ChannelFeeStage.Expected)
                {
                    expected[fee.Kind] = expected.GetValueOrDefault(fee.Kind) + fee.SignedAmount;
                }

                if (fee.Stage == (f.IsFinal ? ChannelFeeStage.Final : ChannelFeeStage.Expected))
                {
                    best[fee.Kind] = best.GetValueOrDefault(fee.Kind) + fee.SignedAmount;
                }
            }
        }

        return ChannelFeeKinds.All.Where(k => expected.ContainsKey(k) || best.ContainsKey(k))
            .Select(k => new ChannelResultFeeKind(k, ChannelFeeKinds.Label(k), expected.GetValueOrDefault(k), best.GetValueOrDefault(k))).ToList();
    }

    /// <summary>Uma linha de produto num pedido, já com a parte do pedido rateada.</summary>
    internal sealed record ProductShare(Guid ProductId, Guid OrderId, bool InPeriod, decimal Units, decimal Revenue, decimal? Cost, decimal? Margin, decimal FeesExpected,
        decimal FeesBest, decimal Tax, bool IsFinal);

    /// <summary>
    /// Rateio por produto (CA 15): a receita e o custo das linhas como o Vendas os devolve; as tarifas (o canal não as informa por item hoje), o imposto e a devolução do
    /// pedido rateados pela receita de cada linha, com o resto dos centavos na maior. A soma dos produtos é a dos pedidos.
    /// </summary>
    public static IEnumerable<ProductShare> Shares(OrderFigure f)
    {
        var lines = f.Sale.Lines;
        if (lines.Count == 0)
        {
            yield break;
        }

        var weights = lines.Select(l => l.Revenue).ToList();
        var feesExpected = ChannelResultRules.SplitByLine(f.InPeriod ? f.FeesExpected : 0m, weights);
        var feesBest = ChannelResultRules.SplitByLine(f.InPeriod ? f.FeesBest : 0m, weights);
        var tax = ChannelResultRules.SplitByLine(f.Tax ?? 0m, weights);
        var returns = ChannelResultRules.SplitByLine(f.Returns, weights);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var revenue = (f.InPeriod ? line.Revenue : 0m) - returns[i];
            decimal? cost = f.HasCost ? (f.InPeriod ? line.Cost ?? 0m : 0m) : null;
            decimal? margin = cost is { } c ? revenue - c : null;
            yield return new ProductShare(line.ProductId, f.Order.Id, f.InPeriod, f.InPeriod ? line.Quantity : 0m, revenue, cost, margin, feesExpected[i], feesBest[i], tax[i],
                f.IsFinal);
        }
    }

    public static List<ChannelResultProductRow> Products(IEnumerable<OrderFigure> figures, IReadOnlyDictionary<Guid, string> names, bool canSeeCost)
    {
        return figures.SelectMany(Shares).GroupBy(s => s.ProductId).Select(g =>
        {
            var costed = g.Where(s => s.Margin is not null).ToList();
            var costedRevenue = costed.Sum(s => s.Revenue);
            var leftoverExpected = costed.Sum(s => s.Margin!.Value - s.FeesExpected - s.Tax);
            var leftoverBest = costed.Sum(s => s.Margin!.Value - s.FeesBest - s.Tax);
            var name = names.GetValueOrDefault(g.Key, "Produto removido");
            var orders = g.Where(s => s.InPeriod).Select(s => s.OrderId).Distinct().Count();
            var allFinal = g.Where(s => s.InPeriod).All(s => s.IsFinal);
            if (!canSeeCost)
            {
                return new ChannelResultProductRow(g.Key, name, orders, g.Sum(s => s.Units), g.Sum(s => s.Revenue), null, null, null, null, null, null, null, null, false, allFinal);
            }

            return new ChannelResultProductRow(g.Key, name, orders, g.Sum(s => s.Units), g.Sum(s => s.Revenue), costed.Sum(s => s.Cost!.Value), g.Sum(s => s.FeesExpected),
                g.Sum(s => s.FeesBest), g.Sum(s => s.Tax), leftoverExpected, leftoverBest, ChannelResultRules.Percent(leftoverExpected, costedRevenue),
                ChannelResultRules.Percent(leftoverBest, costedRevenue), costed.Count < g.Count(), allFinal);
        }).ToList();
    }
}
