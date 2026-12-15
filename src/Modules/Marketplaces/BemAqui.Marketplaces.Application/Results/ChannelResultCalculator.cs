using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;

namespace BemAqui.Marketplaces.Application.Results;

/// <summary>
/// Um pedido do canal no período, já com as contas do resultado (MKT-00n). A margem, a receita e o custo vêm do Vendas (<see cref="SaleMargin"/>); aqui só entram as
/// tarifas e o imposto. <c>InPeriod</c> falso: a venda é de outro período e a linha só leva a devolução concluída no período (sem tarifa: não conta duas vezes).
/// A devolução tira a receita e devolve o custo do que voltou ao estoque (M3). <c>Computable</c>: com custo e com tarifas informadas; só esses entram na sobra e na
/// composição (M1 e M2), os outros ficam à parte.
/// </summary>
internal sealed record OrderFigure(
    ChannelOrder Order,
    SaleMargin Sale,
    bool InPeriod,
    DateOnly Date,
    decimal SaleRevenue,
    decimal Revenue,
    decimal Returns,
    decimal? ReturnedCost,
    IReadOnlyList<SaleReturnAmount> PeriodReturns,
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

    public bool HasCost => Margin is not null;

    /// <summary>Entra na sobra: tem custo e as tarifas não estão a confirmar (tarifa não buscada não vale zero, revisão M2).</summary>
    public bool Computable => HasCost && !FeesToConfirm;

    public decimal? LeftoverExpected => Computable ? ChannelResultRules.Leftover(Margin, FeesExpected, Tax) : null;

    public decimal? LeftoverFinal => Computable && FeesFinal is { } final ? ChannelResultRules.Leftover(Margin, final, Tax) : null;

    public decimal? LeftoverBest => LeftoverFinal ?? LeftoverExpected;

    public bool IsFinal => FeesFinal is not null;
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
        // M3: o custo do que voltou ao estoque sai do custo e volta para a margem (na perda o custo não volta). Venda sem custo: nulo.
        decimal? returnedCost = sale.Cost is null ? null : periodReturns.Sum(r => r.Cost ?? 0m);
        var revenue = (inPeriod ? sale.Revenue : 0m) - returns;
        decimal? cost = sale.Cost is { } c ? (inPeriod ? c : 0m) - returnedCost!.Value : null;
        decimal? margin = sale.Margin is { } m ? (inPeriod ? m : 0m) - returns + returnedCost!.Value : null;
        var date = inPeriod ? sale.BusinessDate : periodReturns.Max(r => r.BusinessDate);
        if (!inPeriod)
        {
            // Devolução de venda de outro período: sem tarifa; o imposto estimado volta pela receita devolvida (o da nota fica com a nota).
            var reversal = order.TaxSource is null && estimatedPercent is { } p && returns != 0m ? -ChannelResultRules.EstimatedTax(returns, p) : (decimal?)null;
            return new OrderFigure(order, sale, false, date, 0m, revenue, returns, returnedCost, periodReturns, 0m, cost, margin, 0m, null, reversal,
                reversal is null ? null : ChannelTaxState.Estimated, false, false, false);
        }

        var feesExpected = ChannelResultRules.Fees(order.Fees, ChannelFeeStage.Expected);
        var feesFinal = ChannelResultRules.Fees(order.Fees, ChannelFeeStage.Final) ?? order.FeesFinal; // MKT-00m1 B2: repasse sem tarifa realiza zero
        // M3: o imposto estimado é sobre a receita líquida das devoluções.
        var (tax, state) = ChannelResultRules.Tax(revenue, order.TaxAmount, order.TaxSource, estimatedPercent);
        return new OrderFigure(order, sale, true, date, sale.Revenue, revenue, returns, returnedCost, periodReturns, sale.Lines.Sum(l => l.Quantity), cost, margin,
            feesExpected ?? 0m, feesFinal, tax, state, feesExpected is null && feesFinal is null, feesFinal is null && order.Status == ChannelOrderStatus.Delivered,
            belowMinimum);
    }

    public static ChannelResultTotals Totals(IReadOnlyCollection<OrderFigure> figures, bool canSeeCost)
    {
        var sales = figures.Where(f => f.InPeriod).ToList();
        var saleRevenue = sales.Sum(f => f.SaleRevenue);
        var confirmed = ChannelResultRules.ConfirmedPercent(sales.Where(f => f.IsFinal).Sum(f => f.SaleRevenue), saleRevenue);
        var allFinal = sales.Count > 0 && sales.All(f => f.IsFinal);
        if (!canSeeCost)
        {
            return new ChannelResultTotals(sales.Count, sales.Sum(f => f.Units), figures.Sum(f => f.Revenue), figures.Sum(f => f.Returns), null, null, null, null, null, null, null,
                null, null, confirmed, allFinal, 0, 0, 0, 0);
        }

        // M1: a composição (receita − custo − tarifas − imposto = sobrou) fecha só com os pedidos que entram na conta; o resto aparece à parte.
        var comp = figures.Where(f => f.Computable).ToList();
        var composed = comp.Sum(f => f.Revenue);
        var leftoverExpected = comp.Sum(f => f.LeftoverExpected!.Value);
        var leftoverBest = comp.Sum(f => f.LeftoverBest!.Value);
        return new ChannelResultTotals(
            sales.Count, sales.Sum(f => f.Units), figures.Sum(f => f.Revenue), figures.Sum(f => f.Returns), comp.Sum(f => f.Cost!.Value), comp.Sum(f => f.Margin!.Value),
            comp.Sum(f => f.FeesExpected), comp.Sum(f => f.FeesBest), comp.Sum(f => f.Tax ?? 0m), leftoverExpected, leftoverBest,
            ChannelResultRules.Percent(leftoverExpected, composed), ChannelResultRules.Percent(leftoverBest, composed), confirmed, allFinal,
            sales.Count(f => !f.HasCost), sales.Count(f => f.TaxState == ChannelTaxState.Estimated), sales.Count(f => f.TaxState == ChannelTaxState.Missing),
            sales.Count(f => f.PayoutPending), composed, figures.Where(f => !f.HasCost).Sum(f => f.Revenue), sales.Count(f => f.HasCost && f.FeesToConfirm),
            figures.Where(f => f.HasCost && f.FeesToConfirm).Sum(f => f.Revenue));
    }

    public static ChannelResultOrderRow Row(OrderFigure f, bool canSeeCost)
    {
        // B2: "Ver o produto" aponta para a linha que está mesmo sem custo.
        var noCostProduct = f.HasCost ? null : f.Sale.Lines.FirstOrDefault(l => l.NoCost)?.ProductId;
        if (!canSeeCost)
        {
            return new ChannelResultOrderRow(f.Order.Id, f.Order.SalesOrderId, f.Order.AccountId, f.Order.ExternalId, f.Date, f.Revenue, f.Units, f.Returns, null, null, null,
                null, null, null, null, null, null, null, f.IsFinal ? "Final" : "Expected", false, f.PayoutPending, f.FeesToConfirm, !f.InPeriod, false, null);
        }

        return new ChannelResultOrderRow(f.Order.Id, f.Order.SalesOrderId, f.Order.AccountId, f.Order.ExternalId, f.Date, f.Revenue, f.Units, f.Returns, f.Cost, f.Margin,
            f.InPeriod && !f.FeesToConfirm ? f.FeesExpected : null, f.FeesFinal, f.Tax, f.TaxState?.ToString(), f.LeftoverExpected, f.LeftoverFinal,
            ChannelResultRules.Percent(f.LeftoverExpected, f.Revenue), ChannelResultRules.Percent(f.LeftoverFinal, f.Revenue), f.IsFinal ? "Final" : "Expected", !f.HasCost,
            f.PayoutPending, f.FeesToConfirm, !f.InPeriod, f.BelowMinimum, noCostProduct);
    }

    /// <summary>As tarifas por tipo neutro (CA 5): as previstas e as melhores conhecidas, dos pedidos que entram na conta (M1).</summary>
    public static IReadOnlyList<ChannelResultFeeKind> FeesByKind(IEnumerable<OrderFigure> figures)
    {
        var expected = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var best = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var f in figures.Where(f => f.InPeriod && f.Computable))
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
        decimal FeesBest, decimal Tax, bool IsFinal, bool Computable);

    /// <summary>
    /// Rateio por produto (CA 15): a receita e o custo das linhas como o Vendas os devolve; a devolução fica na linha devolvida, pelas linhas da devolução do Vendas (M4);
    /// as tarifas (o canal não as informa por item hoje) e o imposto do pedido são rateados pela receita de cada linha, com o resto dos centavos na maior. A soma dos
    /// produtos é a dos pedidos.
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
        var (returns, returnedCost) = ReturnsByLine(f, weights);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var revenue = (f.InPeriod ? line.Revenue : 0m) - returns[i];
            decimal? cost = f.HasCost ? (f.InPeriod ? line.Cost ?? 0m : 0m) - returnedCost[i] : null;
            decimal? margin = cost is { } c ? revenue - c : null;
            yield return new ProductShare(line.ProductId, f.Order.Id, f.InPeriod, f.InPeriod ? line.Quantity : 0m, revenue, cost, margin, feesExpected[i], feesBest[i], tax[i],
                f.IsFinal, f.Computable);
        }
    }

    /// <summary>A devolução e o custo que volta, por linha da venda (M4): o que as linhas da devolução dizem; a diferença, se houver, rateada pela receita da linha.</summary>
    private static (decimal[] Returns, decimal[] Cost) ReturnsByLine(OrderFigure f, IReadOnlyList<decimal> weights)
    {
        var lines = f.Sale.Lines;
        var items = f.PeriodReturns.SelectMany(r => r.LineAmounts).ToList();
        var amounts = new decimal[lines.Count];
        var costs = new decimal[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            var id = lines[i].SaleLineId;
            var mine = id == Guid.Empty ? [] : items.Where(r => r.SaleLineId == id).ToList();
            amounts[i] = mine.Sum(r => r.Amount);
            costs[i] = mine.Sum(r => r.Cost ?? 0m);
        }

        var restAmount = ChannelResultRules.SplitByLine(f.Returns - amounts.Sum(), weights);
        var restCost = ChannelResultRules.SplitByLine((f.ReturnedCost ?? 0m) - costs.Sum(), weights);
        for (var i = 0; i < lines.Count; i++)
        {
            amounts[i] += restAmount[i];
            costs[i] += restCost[i];
        }

        return (amounts, costs);
    }

    public static List<ChannelResultProductRow> Products(IEnumerable<OrderFigure> figures, IReadOnlyDictionary<Guid, string> names, bool canSeeCost)
    {
        return figures.SelectMany(Shares).GroupBy(s => s.ProductId).Select(g =>
        {
            var costed = g.Where(s => s.Computable).ToList();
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

            var anyCosted = costed.Count > 0;
            return new ChannelResultProductRow(g.Key, name, orders, g.Sum(s => s.Units), g.Sum(s => s.Revenue), anyCosted ? costed.Sum(s => s.Cost!.Value) : null,
                costed.Sum(s => s.FeesExpected), costed.Sum(s => s.FeesBest), costed.Sum(s => s.Tax), anyCosted ? leftoverExpected : null, anyCosted ? leftoverBest : null,
                ChannelResultRules.Percent(anyCosted ? leftoverExpected : null, costedRevenue), ChannelResultRules.Percent(anyCosted ? leftoverBest : null, costedRevenue),
                g.Any(s => s.Cost is null), allFinal);
        }).ToList();
    }
}
