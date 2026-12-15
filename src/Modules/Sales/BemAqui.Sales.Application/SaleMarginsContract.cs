using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// A margem das vendas em lote para os outros módulos (MKT-00n CA 3, A-8): lê as vendas, as linhas e as devoluções no banco do tenant e calcula pelo
/// <see cref="SaleMarginRules"/>, o mesmo código da retaguarda de vendas. As devoluções levam as linhas e o custo que volta ao estoque (M3 e M4). Só leitura;
/// consultas por lote, sem N+1.
/// </summary>
public sealed class SaleMarginsContract(ISalesDb db) : ISaleMargins
{
    private sealed record ReturnHead(Guid Id, Guid SaleId, DateOnly Date, decimal Total);

    public async Task<IReadOnlyList<SaleMargin>> ForPeriodAsync(SaleChannel channel, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var inPeriod = await db.Sales.AsNoTracking().Where(s => s.Channel == channel && ReturnRules.Done.Contains(s.Status) && s.BusinessDate >= from && s.BusinessDate <= to)
            .Select(s => s.Id).ToListAsync(cancellationToken);
        var returns = (await db.SaleReturns.AsNoTracking().Where(r => r.Status == SaleReturnStatus.Completed && r.BusinessDate >= from && r.BusinessDate <= to)
                .Join(db.Sales.AsNoTracking().Where(s => s.Channel == channel), r => r.SaleId, s => s.Id, (r, s) => new { r.Id, r.SaleId, r.BusinessDate, r.Total })
                .ToListAsync(cancellationToken))
            .Select(r => new ReturnHead(r.Id, r.SaleId, r.BusinessDate!.Value, r.Total)).ToList();
        var ids = inPeriod.Concat(returns.Select(r => r.SaleId)).Distinct().ToList();
        return await BuildAsync(ids, returns, cancellationToken);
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
        var returns = (await db.SaleReturns.AsNoTracking().Where(r => r.Status == SaleReturnStatus.Completed && ids.Contains(r.SaleId) && r.BusinessDate != null)
                .Select(r => new { r.Id, r.SaleId, r.BusinessDate, r.Total }).ToListAsync(cancellationToken))
            .Select(r => new ReturnHead(r.Id, r.SaleId, r.BusinessDate!.Value, r.Total)).ToList();
        return await BuildAsync(ids, returns, cancellationToken);
    }

    private async Task<IReadOnlyList<SaleMargin>> BuildAsync(List<Guid> ids, List<ReturnHead> returns, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var sales = await db.Sales.AsNoTracking().Where(s => ids.Contains(s.Id))
            .Select(s => new { s.Id, s.SourceType, s.SourceId, s.BusinessDate, s.Total }).ToListAsync(cancellationToken);
        var lines = (await db.SaleLines.AsNoTracking().Where(l => ids.Contains(l.SaleId)).OrderBy(l => l.LineNumber)
                .Select(l => new { l.SaleId, Line = new SaleMarginLineInput(l.ProductId, l.ItemId, l.Quantity, l.Total, l.UnitCost, l.Id) }).ToListAsync(cancellationToken))
            .ToLookup(l => l.SaleId, l => l.Line);
        var returnIds = returns.Select(r => r.Id).ToList();
        var returnLines = returnIds.Count == 0
            ? Array.Empty<SaleReturnLine>().ToLookup(l => l.ReturnId)
            : (await db.SaleReturnLines.AsNoTracking().Where(l => returnIds.Contains(l.ReturnId)).ToListAsync(cancellationToken)).ToLookup(l => l.ReturnId);
        var byReturn = returns.ToLookup(r => r.SaleId);
        return sales.Select(s =>
        {
            var saleLines = lines[s.Id].ToList();
            var figures = SaleMarginRules.Compute(s.Total, saleLines);
            var unitCosts = saleLines.ToDictionary(l => l.LineId);
            var saleReturns = byReturn[s.Id].Select(r =>
            {
                var items = returnLines[r.Id].Select(l =>
                {
                    var line = unitCosts.GetValueOrDefault(l.SaleLineId);
                    // MKT-00k2 (revisão M1/M2): a devolução fora do caixa grava o custo do que de fato entrou (no kit, só os componentes que voltaram; lote, série e
                    // serviço não somam); a do caixa segue o custo da linha da venda.
                    var cost = figures.Cost is not null && l.RestockedCost is { } restocked
                        ? restocked
                        : SaleMarginRules.ReturnedCost(figures.Cost is not null, l.ItemId, line?.UnitCost, l.Quantity, l.Destination == ReturnDestination.Restock);
                    return new SaleReturnLineAmount(l.SaleLineId, l.ProductId, l.Quantity, l.Amount, cost);
                }).ToList();
                decimal? returnedCost = figures.Cost is null ? null : items.Sum(i => i.Cost ?? 0m);
                return new SaleReturnAmount(r.Date, r.Total, returnedCost, items);
            }).ToList();
            return new SaleMargin(s.Id, s.SourceType == SalesOrderRules.SourceType ? s.SourceId : null, s.BusinessDate, figures.Revenue, figures.Cost, figures.Margin,
                figures.NoCost, SaleMarginRules.Lines(figures, saleLines), saleReturns);
        }).ToList();
    }
}
