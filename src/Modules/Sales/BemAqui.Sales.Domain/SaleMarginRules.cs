using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Sales.Domain;

/// <summary>Linha da venda para a margem: produto, item de estoque (nulo em serviço), quantidade, total da linha (já com o desconto) e o custo unitário da baixa.</summary>
public sealed record SaleMarginLineInput(Guid ProductId, Guid? ItemId, decimal Quantity, decimal Total, decimal? UnitCost);

/// <summary>Receita, custo e margem de uma venda. <c>Cost</c> e <c>Margin</c> nulos: falta custo em alguma linha de estoque. <c>NoCost</c>: a marca "Sem custo".</summary>
public sealed record SaleMarginFigures(decimal Revenue, decimal? Cost, decimal? Margin, bool NoCost);

/// <summary>
/// <b>A</b> margem da venda (MKT-00n CA 3, A-8): um dono só, o Vendas. A retaguarda de vendas (lista e detalhe) e o contrato <see cref="ISaleMargins"/> chamam este
/// código. Custo = Σ custo unitário da baixa × quantidade, arredondado em centavos; linha de estoque sem custo deixa a venda <b>sem custo e sem margem</b> (nunca
/// custo zero). "Sem custo" (MKT-00i2, revisão B8) é a venda sem baixa (pedido despachado de fora) com linha sem custo médio. Margem = total da venda − custo.
/// </summary>
public static class SaleMarginRules
{
    /// <summary>Custo da venda, ou nulo quando alguma linha de estoque não tem custo.</summary>
    public static decimal? Cost(IReadOnlyCollection<SaleMarginLineInput> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.All(l => l.ItemId is null || l.UnitCost is not null) ? SaleRules.Money(lines.Sum(l => (l.UnitCost ?? 0m) * l.Quantity)) : null;
    }

    public static SaleMarginFigures Compute(decimal total, IReadOnlyCollection<SaleMarginLineInput> lines, bool withoutStockMovement, SaleStockStatus stockStatus)
    {
        var cost = Cost(lines);
        return new SaleMarginFigures(total, cost, cost is { } c ? total - c : null, cost is null && IsNoCost(withoutStockMovement, stockStatus));
    }

    /// <summary>A marca "Sem custo" da venda sem custo: só a venda sem baixa (o custo nunca vai chegar pela baixa).</summary>
    public static bool IsNoCost(bool withoutStockMovement, SaleStockStatus stockStatus) => withoutStockMovement && stockStatus == SaleStockStatus.NotRequired;

    /// <summary>
    /// A receita e o custo da venda por linha, para a visão por produto (MKT-00n CA 15): a parte da venda fora das linhas (frete, taxa de serviço) é rateada pelo total
    /// de cada linha e o custo da venda pelo custo bruto de cada linha, com o resto dos centavos na maior linha. A soma das linhas é igual à venda, centavo a centavo.
    /// </summary>
    public static IReadOnlyList<SaleMarginLine> Lines(SaleMarginFigures figures, IReadOnlyList<SaleMarginLineInput> lines)
    {
        ArgumentNullException.ThrowIfNull(figures);
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
        {
            return [];
        }

        var extra = MoneySplit.ByWeight(figures.Revenue - lines.Sum(l => l.Total), [.. lines.Select(l => l.Total)]);
        var costs = figures.Cost is { } cost ? MoneySplit.ByWeight(cost, [.. lines.Select(l => (l.UnitCost ?? 0m) * l.Quantity)]) : null;
        return [.. lines.Select((l, i) => new SaleMarginLine(l.ProductId, l.Quantity, l.Total + extra[i], costs?[i]))];
    }
}
