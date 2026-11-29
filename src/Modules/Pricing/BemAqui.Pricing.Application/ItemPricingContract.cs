using BemAqui.Inventory.Contracts;
using BemAqui.Pricing.Contracts;
using BemAqui.Pricing.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Pricing.Application;

/// <summary>
/// <see cref="IItemPricing"/> para o orçamento (PRC-03): a ficha gravada (ou "o próprio item" sem ficha) avaliada pelo <see cref="CostSheetEvaluator"/>,
/// a mesma conta da aba "Custo e preço". Sem política, nada (a Fábrica segue como antes). Só leitura.
/// </summary>
public sealed class ItemPricingContract(IPricingDb db, IItems items, CostSheetEvaluator evaluator) : IItemPricing
{
    public async Task<ItemPricingSnapshot?> ForItemAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var policy = await db.PricingPolicies.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (policy is null)
        {
            return null;
        }

        var found = await items.FindAsync([itemId], cancellationToken);
        if (found.Count == 0 || found[0].IsDeleted)
        {
            return null;
        }

        var item = found[0];
        var sheet = await db.CostSheets.AsNoTracking().FirstOrDefaultAsync(s => s.ItemId == itemId, cancellationToken);
        IReadOnlyList<CostLineData> lines = sheet is not null
            ? (await db.CostSheetLines.AsNoTracking().Where(l => l.CostSheetId == sheet.Id).OrderBy(l => l.Sequence).ToListAsync(cancellationToken))
                .Select(CostSheetEvaluator.ToData).ToList()
            : item.Type is ItemType.Service or ItemType.Finished ? [] : CostSheetRules.Proposal(item.Id, CostSheetKind.OwnItem);

        await evaluator.LoadAsync(item.Id, lines, policy.ToSnapshot(), sheet?.CostBasis, cancellationToken);
        var inherited = evaluator.InheritedOf(item.Id);
        var effective = sheet?.Over(inherited) ?? inherited;
        var evals = evaluator.EvaluateRoot(lines);
        var result = CostSheetRules.Result(CostSheetEvaluator.ReferenceCost(evals), effective, sheet?.MinPrice);
        var copied = lines.Select((l, i) => new PricedCostLine(
            l.CostType, l.Description, l.ItemId, l.WorkCenterId, l.PositionId, l.PartyId, l.Quantity, evals[i].UnitCost, evals[i].Source.ToString())).ToList();
        return new ItemPricingSnapshot(
            item.Id, sheet?.Revision, copied, result.ReferenceCost, result.SuggestedPrice, effective.Mode, effective.DefaultPct, effective.TaxPct, effective.CommissionPct,
            effective.ExpensesPct, effective.Rounding);
    }

    public async Task<IReadOnlyList<LiveUnitCost>> LiveUnitCostsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var ids = itemIds.Distinct().ToList();
        var policy = ids.Count == 0 ? null : await db.PricingPolicies.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (policy is null)
        {
            return [];
        }

        // Uma linha de material por item, sob uma raiz que não existe (Guid.Empty): cada item entra pela ficha dele ou pela base de custo efetiva.
        var lines = ids.Select(id => new CostLineData(CostType.Material, null, id, null, null, null, 1m, null)).ToList();
        await evaluator.LoadAsync(Guid.Empty, lines, policy.ToSnapshot(), null, cancellationToken);
        var evals = evaluator.EvaluateRoot(lines);
        return ids.Select((id, i) => new LiveUnitCost(id, evals[i].UnitCost, evals[i].Source.ToString())).ToList();
    }
}
