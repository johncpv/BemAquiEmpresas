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
public sealed class ItemPricingContract(IPricingDb db, IItems items, CostSheetEvaluator evaluator) : IItemPricing, IMinimumPrices
{
    /// <summary>
    /// PRC-04: mínimo por item, a mesma conta da aba "Custo e preço". Atalho: sem política, ou sem margem mínima na política, em nenhuma exceção de
    /// categoria e em nenhuma ficha (nem mínimo fixo), devolve vazio sem avaliar nada (tenant sem mínimo, como a Konebras, não paga a conta).
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, decimal>> ForItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var result = new Dictionary<Guid, decimal>();
        var ids = itemIds.Where(i => i != Guid.Empty).Distinct().ToList();
        if (ids.Count == 0 || !await AnyMinimumAsync(cancellationToken))
        {
            return result;
        }

        foreach (var id in ids)
        {
            if (await EvaluateAsync(id, cancellationToken) is { Result.MinimumPrice: { } min })
            {
                result[id] = min;
            }
        }

        return result;
    }

    private async Task<bool> AnyMinimumAsync(CancellationToken ct)
    {
        var policy = await db.PricingPolicies.AsNoTracking().OrderBy(p => p.Id).FirstOrDefaultAsync(ct);
        return policy is not null && (policy.MinMarginPct is not null
            || await db.PricingCategoryRules.AsNoTracking().AnyAsync(r => r.MinMarginPct != null, ct)
            || await db.CostSheets.AsNoTracking().AnyAsync(s => s.MinMarginPct != null || s.MinPrice != null, ct));
    }

    public async Task<ItemPricingSnapshot?> ForItemAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        if (await EvaluateAsync(itemId, cancellationToken) is not { } e)
        {
            return null;
        }

        var copied = e.Lines.Select((l, i) => new PricedCostLine(
            l.CostType, l.Description, l.ItemId, l.WorkCenterId, l.PositionId, l.PartyId, l.Quantity, e.Evals[i].UnitCost, e.Evals[i].Source.ToString())).ToList();
        return new ItemPricingSnapshot(
            itemId, e.Sheet?.Revision, copied, e.Result.ReferenceCost, e.Result.SuggestedPrice, e.Effective.Mode, e.Effective.DefaultPct, e.Effective.TaxPct,
            e.Effective.CommissionPct, e.Effective.ExpensesPct, e.Effective.Rounding);
    }

    public async Task<ItemPriceResult?> ResultForItemAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        await EvaluateAsync(itemId, cancellationToken) is { } e
            ? new ItemPriceResult(itemId, e.Sheet?.Revision, e.Result.ReferenceCost, e.Result.SuggestedPrice, e.Result.MinimumPrice, e.Result.MarginPct, e.Result.VariablePct)
            : null;

    /// <summary>A ficha gravada (ou "o próprio item" sem ficha) avaliada viva; nula sem política ou com o item inexistente/excluído.</summary>
    private async Task<Evaluation?> EvaluateAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var policy = await db.PricingPolicies.AsNoTracking().OrderBy(p => p.Id).FirstOrDefaultAsync(cancellationToken);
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

        // CAT-09: o kit é a soma dos componentes (mais as linhas digitadas da ficha salva, sem o próprio item).
        if (await evaluator.KitOfAsync(item.Id, cancellationToken) is { } kit)
        {
            lines = (sheet is null ? Enumerable.Empty<CostLineData>() : lines.Where(l => !(l.CostType == CostType.Material && l.ItemId == item.Id))).Concat(CostSheetEvaluator.KitLines(kit)).ToList();
        }

        // ENG-03 CA 8: a ficha que usa a estrutura padrão leva também o material dela (custo de agora); sem ficha, nada muda.
        if (sheet is { UseStandardBom: true } && (await evaluator.StandardOfAsync([item.Id], cancellationToken)).TryGetValue(item.Id, out var standard))
        {
            lines = lines.Concat(CostSheetEvaluator.StandardLines(standard)).ToList();
        }

        await evaluator.LoadAsync(item.Id, lines, policy.ToSnapshot(), sheet?.CostBasis, cancellationToken);
        var inherited = evaluator.InheritedOf(item.Id);
        var effective = sheet?.Over(inherited) ?? inherited;
        var evals = evaluator.EvaluateRoot(lines);
        var result = CostSheetRules.Result(CostSheetEvaluator.ReferenceCost(evals), effective, sheet?.MinPrice);
        return new Evaluation(sheet, lines, evals, effective, result);
    }

    private sealed record Evaluation(
        CostSheet? Sheet, IReadOnlyList<CostLineData> Lines, IReadOnlyList<CostLineEval> Evals, PricingPolicySnapshot Effective, CostSheetResult Result);

    public async Task<IReadOnlyList<LiveUnitCost>> LiveUnitCostsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var ids = itemIds.Distinct().ToList();
        var policy = ids.Count == 0 ? null : await db.PricingPolicies.AsNoTracking().OrderBy(p => p.Id).FirstOrDefaultAsync(cancellationToken);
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
