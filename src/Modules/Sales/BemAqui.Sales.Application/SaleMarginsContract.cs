using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// A margem das vendas em lote para os outros módulos (MKT-00n CA 3, A-8): lê as vendas, as linhas e as devoluções no banco do tenant e calcula pelo
/// <see cref="SaleMarginRules"/>, o mesmo código da retaguarda de vendas. Só leitura; consultas por lote, sem N+1.
/// </summary>
public sealed class SaleMarginsContract(ISalesDb db) : ISaleMargins
{
    public async Task<IReadOnlyList<SaleMargin>> ForPeriodAsync(SaleChannel channel, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var inPeriod = await db.Sales.AsNoTracking().Where(s => s.Channel == channel && ReturnRules.Done.Contains(s.Status) && s.BusinessDate >= from && s.BusinessDate <= to)
            .Select(s => s.Id).ToListAsync(cancellationToken);
        var returns = await db.SaleReturns.AsNoTracking().Where(r => r.Status == SaleReturnStatus.Completed && r.BusinessDate >= from && r.BusinessDate <= to)
            .Join(db.Sales.AsNoTracking().Where(s => s.Channel == channel), r => r.SaleId, s => s.Id, (r, s) => new { r.SaleId, r.BusinessDate, r.Total })
            .ToListAsync(cancellationToken);
        var ids = inPeriod.Concat(returns.Select(r => r.SaleId)).Distinct().ToList();
        return await BuildAsync(ids, returns.Select(r => (r.SaleId, r.BusinessDate!.Value, r.Total)).ToList(), cancellationToken);
    }

    public async Task<IReadOnlyList<SaleMargin>> ForSalesOrdersAsync(IReadOnlyCollection<Guid> salesOrderIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(salesOrderIds);
        if (salesOrderIds.Count == 0)
        {
            return [];
        }

        var ids = await db.Sales.AsNoTracking()
            .Where(s => s.SourceType == SalesOrderRules.SourceType && s.SourceId != null && salesOrderIds.Contains(s.SourceId.Value) && ReturnRules.Done.Contains(s.Status))
            .Select(s => s.Id).ToListAsync(cancellationToken);
        var returns = await db.SaleReturns.AsNoTracking().Where(r => r.Status == SaleReturnStatus.Completed && ids.Contains(r.SaleId) && r.BusinessDate != null)
            .Select(r => new { r.SaleId, r.BusinessDate, r.Total }).ToListAsync(cancellationToken);
        return await BuildAsync(ids, returns.Select(r => (r.SaleId, r.BusinessDate!.Value, r.Total)).ToList(), cancellationToken);
    }

    private async Task<IReadOnlyList<SaleMargin>> BuildAsync(List<Guid> ids, List<(Guid SaleId, DateOnly Date, decimal Amount)> returns, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var sales = await db.Sales.AsNoTracking().Where(s => ids.Contains(s.Id))
            .Select(s => new { s.Id, s.SourceType, s.SourceId, s.BusinessDate, s.Total, s.WithoutStockMovement, s.StockStatus }).ToListAsync(cancellationToken);
        var lines = (await db.SaleLines.AsNoTracking().Where(l => ids.Contains(l.SaleId)).OrderBy(l => l.LineNumber)
                .Select(l => new { l.SaleId, Line = new SaleMarginLineInput(l.ProductId, l.ItemId, l.Quantity, l.Total, l.UnitCost) }).ToListAsync(cancellationToken))
            .ToLookup(l => l.SaleId, l => l.Line);
        var byReturn = returns.ToLookup(r => r.SaleId);
        return sales.Select(s =>
        {
            var saleLines = lines[s.Id].ToList();
            var figures = SaleMarginRules.Compute(s.Total, saleLines, s.WithoutStockMovement, s.StockStatus);
            return new SaleMargin(s.Id, s.SourceType == SalesOrderRules.SourceType ? s.SourceId : null, s.BusinessDate, figures.Revenue, figures.Cost, figures.Margin,
                figures.NoCost, SaleMarginRules.Lines(figures, saleLines), [.. byReturn[s.Id].Select(r => new SaleReturnAmount(r.Date, r.Amount))]);
        }).ToList();
    }
}
