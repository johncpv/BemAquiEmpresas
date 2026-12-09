namespace BemAqui.Sales.Contracts;

/// <summary>Uma linha da venda na margem (MKT-00n CA 15): produto, quantidade, a receita e o custo da linha (as linhas somam a venda). <c>Cost</c> nulo: venda sem custo.</summary>
public sealed record SaleMarginLine(Guid ProductId, decimal Quantity, decimal Revenue, decimal? Cost, Guid SaleLineId = default, bool NoCost = false);

/// <summary>Linha da devolução (MKT-00n M4): a linha da venda, o produto, a quantidade, o valor devolvido e o custo que volta (zero na perda; nulo sem custo).</summary>
public sealed record SaleReturnLineAmount(Guid SaleLineId, Guid ProductId, decimal Quantity, decimal Amount, decimal? Cost);

/// <summary>
/// Devolução concluída de uma venda: a data de negócio da devolução, o valor dos itens devolvidos (o mesmo que o <see cref="ISalesRevenue"/> desconta), o custo que volta
/// ao estoque (MKT-00n M3; nulo quando a venda não tem custo) e as linhas (M4).
/// </summary>
public sealed record SaleReturnAmount(DateOnly BusinessDate, decimal Amount, decimal? Cost = null, IReadOnlyList<SaleReturnLineAmount>? Lines = null)
{
    public IReadOnlyList<SaleReturnLineAmount> LineAmounts => Lines ?? [];
}

/// <summary>
/// A margem de uma venda feita (concluída, devolvida em parte ou devolvida), como a retaguarda de vendas a mostra (MKT-00n CA 3, A-8): receita (o total da venda,
/// com o frete), custo da baixa, margem (receita − custo) e a marca "Sem custo". <c>Cost</c> e <c>Margin</c> nulos: falta custo em alguma linha de estoque (a venda
/// fica fora da margem, nunca com custo zero). <c>SalesOrderId</c>: o pedido de venda que virou esta venda, quando houver. <c>Returns</c>: as devoluções concluídas.
/// </summary>
public sealed record SaleMargin(
    Guid SaleId, Guid? SalesOrderId, DateOnly BusinessDate, decimal Revenue, decimal? Cost, decimal? Margin, bool NoCost, IReadOnlyList<SaleMarginLine> Lines,
    IReadOnlyList<SaleReturnAmount> Returns);

/// <summary>
/// Leitura da margem das vendas em lote (MKT-00n CA 3): o mesmo código da retaguarda de vendas (<c>SaleMarginRules</c>), num dono só. Só leitura; quem chama confere
/// <c>sales.view_cost</c> antes de mostrar custo ou margem. Sem dado pessoal.
/// </summary>
public interface ISaleMargins
{
    /// <summary>
    /// As vendas feitas do canal com data de negócio no período e as que tiveram devolução concluída no período (estas com <c>Returns</c> só do período), como o
    /// <see cref="ISalesRevenue"/> as conta.
    /// </summary>
    Task<IReadOnlyList<SaleMargin>> ForPeriodAsync(SaleChannel channel, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>As vendas feitas dos pedidos de venda dados (as devoluções concluídas todas).</summary>
    Task<IReadOnlyList<SaleMargin>> ForSalesOrdersAsync(IReadOnlyCollection<Guid> salesOrderIds, CancellationToken cancellationToken = default);
}
