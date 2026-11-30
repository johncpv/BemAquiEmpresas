using BemAqui.Catalog.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Engineering.Contracts;
using BemAqui.HR.Contracts;
using BemAqui.Pricing.Contracts;
using BemAqui.Pricing.Domain;
using BemAqui.Purchasing.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Pricing.Application;

/// <summary>Problema de estrutura numa linha de material (CA 7): o componente leva de volta ao item, ou passa de 5 níveis.</summary>
public enum CostLineProblem
{
    None,
    Cycle,
    TooDeep,
}

/// <summary>Custo de uma linha: unitário e total (nulos = sem custo), origem, revisão da ficha do componente e o problema de estrutura.</summary>
public sealed record CostLineEval(decimal? UnitCost, decimal? Total, CostSource Source, int? SourceRevision, CostLineProblem Problem);

/// <summary>
/// Avalia fichas (PRC-02 CA 5 a 7): custos vivos pelas fontes (custo médio, última compra, custo-hora do cargo) e pela ficha dos componentes, até
/// <see cref="CostSheetRules.MaxDepth"/> níveis. Carrega tudo antes de calcular: as fichas por nível (uma consulta por nível), as categorias e as
/// exceções, os custos médios num lote e a última compra só dos itens com essa base. Só leitura; nada sai do schema <c>pricing</c> sem contrato.
/// </summary>
public sealed class CostSheetEvaluator(
    IPricingDb db, IItemCategories categories, IItemCosts itemCosts, IPurchaseOrders purchases, IHourlyCost hourlyCost, IStandardBoms standardBoms, IKits kits)
{
    private readonly Dictionary<Guid, (CostSheet Sheet, List<CostLineData> Lines)> _sheets = new();
    private readonly Dictionary<Guid, PricingPolicySnapshot> _inherited = new();
    private readonly Dictionary<Guid, string?> _ruleName = new();
    private readonly Dictionary<Guid, decimal> _average = new();
    private readonly Dictionary<Guid, decimal?> _lastPurchase = new();
    private readonly Dictionary<Guid, decimal?> _hourly = new();
    private readonly Dictionary<(Guid, int), (decimal? Cost, CostLineProblem Problem)> _memo = new();
    private Guid _root;
    private CostBasis _rootBasis;

    /// <summary>Herdado pelo item (exceção da categoria por cima da política), depois de <see cref="LoadAsync"/>.</summary>
    public PricingPolicySnapshot InheritedOf(Guid itemId) => _inherited[itemId];

    /// <summary>Nome da categoria do item quando ela tem exceção (para "herda da categoria X").</summary>
    public string? RuleNameOf(Guid itemId) => _ruleName.GetValueOrDefault(itemId);

    /// <summary>
    /// Carrega o grafo a partir das linhas do item (as da tela ou as gravadas) e das exceções do item: fichas dos componentes, herança e custos.
    /// </summary>
    public async Task LoadAsync(Guid rootItemId, IReadOnlyList<CostLineData> rootLines, PricingPolicySnapshot policy, CostBasis? rootBasisOverride, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rootLines);
        ArgumentNullException.ThrowIfNull(policy);

        // Uma instância por requisição, mas o salvar carrega duas vezes (gravar e devolver a ficha): começa sempre do zero.
        _sheets.Clear();
        _inherited.Clear();
        _ruleName.Clear();
        _average.Clear();
        _lastPurchase.Clear();
        _hourly.Clear();
        _memo.Clear();
        _root = rootItemId;
        var all = new HashSet<Guid> { rootItemId };
        var frontier = Components(rootItemId, rootLines).ToHashSet();
        all.UnionWith(frontier);
        for (var level = 1; level <= CostSheetRules.MaxDepth + 1 && frontier.Count > 0; level++)
        {
            var ids = frontier.Where(id => id != rootItemId && !_sheets.ContainsKey(id)).ToList();
            frontier = [];
            if (ids.Count == 0)
            {
                break;
            }

            var sheets = await db.CostSheets.AsNoTracking().Where(s => ids.Contains(s.ItemId)).ToListAsync(ct);
            var sheetIds = sheets.Select(s => s.Id).ToList();
            var lines = await db.CostSheetLines.AsNoTracking().Where(l => sheetIds.Contains(l.CostSheetId)).OrderBy(l => l.Sequence).ToListAsync(ct);
            // ENG-03: componente cuja ficha usa a estrutura padrão entra com os componentes dela, lidos pelo contrato (um lote por nível).
            var standards = await StandardOfAsync(sheets.Where(s => s.UseStandardBom).Select(s => s.ItemId).ToList(), ct);
            // CAT-09: componente que é kit entra pelos componentes do kit (com a ficha salva, depois das linhas dela; sem ficha, só eles).
            var kitOf = await kits.ForItemsAsync(ids, ct);
            sheets.AddRange(kitOf.Keys.Where(id => sheets.All(s => s.ItemId != id)).Select(id => new CostSheet { ItemId = id }));
            foreach (var sheet in sheets)
            {
                var data = lines.Where(l => l.CostSheetId == sheet.Id).Select(ToData).ToList();
                if (sheet.UseStandardBom && standards.TryGetValue(sheet.ItemId, out var standard))
                {
                    data.AddRange(StandardLines(standard));
                }

                if (kitOf.TryGetValue(sheet.ItemId, out var kit))
                {
                    data.AddRange(KitLines(kit));
                }

                _sheets[sheet.ItemId] = (sheet, data);
                if (level <= CostSheetRules.MaxDepth)
                {
                    foreach (var component in Components(sheet.ItemId, data))
                    {
                        all.Add(component);
                        frontier.Add(component);
                    }
                }
            }
        }

        await InheritanceAsync(all, policy, ct);
        _rootBasis = rootBasisOverride ?? _inherited[rootItemId].CostBasis;

        var averages = await itemCosts.AverageCostsAsync(all.ToList(), ct);
        foreach (var (id, cost) in averages)
        {
            _average[id] = cost;
        }

        foreach (var id in all.Where(id => BasisOf(id) == CostBasis.LastPurchase))
        {
            _lastPurchase[id] = (await purchases.LastPurchaseAsync(id, ct))?.UnitPrice;
        }

        var positions = rootLines.Concat(_sheets.Values.SelectMany(s => s.Lines)).Where(l => l.CostType == CostType.Labor && l.PositionId is not null)
            .Select(l => l.PositionId!.Value).Distinct();
        foreach (var position in positions)
        {
            _hourly[position] = await hourlyCost.ForPositionAsync(position, ct);
        }
    }

    /// <summary>Custo de cada linha do item (nível 0).</summary>
    public IReadOnlyList<CostLineEval> EvaluateRoot(IReadOnlyList<CostLineData> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.Select(l => Line(_root, l, 0, [_root])).ToList();
    }

    /// <summary>Soma das linhas (6 casas); nula sem linha ou com alguma linha sem custo (CA 6).</summary>
    public static decimal? ReferenceCost(IReadOnlyList<CostLineEval> lines) =>
        lines.Count == 0 || lines.Any(l => l.Total is null) ? null : Math.Round(lines.Sum(l => l.Total!.Value), 6, MidpointRounding.AwayFromZero);

    private CostLineEval Line(Guid owner, CostLineData line, int level, HashSet<Guid> path)
    {
        switch (line.CostType)
        {
            case CostType.Material:
                // ENG-03: componente da estrutura sem quantidade na unidade de estoque não some da ficha: fica "Sem custo" (e a ficha sem custo de referência).
                if (WithoutQuantity(line))
                {
                    return new CostLineEval(null, null, CostSource.None, null, CostLineProblem.None);
                }

                if (line.ItemId is not { } item)
                {
                    return line.UnitCost is { } loose ? Eval(loose, line.Quantity, CostSource.Fixed) : new CostLineEval(null, null, CostSource.None, null, CostLineProblem.None);
                }

                if (item == owner)
                {
                    return line.UnitCost is { } own ? Eval(own, line.Quantity, CostSource.Fixed) : Base(item, BasisOf(item), line.Quantity);
                }

                // O ciclo e a profundidade valem também para a linha com custo fixado: a estrutura é a mesma (CA 7).
                if (path.Contains(item))
                {
                    return new CostLineEval(null, null, CostSource.Sheet, null, CostLineProblem.Cycle);
                }

                if (!_sheets.TryGetValue(item, out var sheet))
                {
                    return line.UnitCost is { } plain ? Eval(plain, line.Quantity, CostSource.Fixed) : Base(item, BasisOf(item), line.Quantity);
                }

                if (level + 1 > CostSheetRules.MaxDepth)
                {
                    return new CostLineEval(null, null, CostSource.Sheet, sheet.Sheet.Revision, CostLineProblem.TooDeep);
                }

                var (cost, problem) = SheetCost(item, level + 1, path);
                if (line.UnitCost is { } fixedMaterial)
                {
                    return Eval(fixedMaterial, line.Quantity, CostSource.Fixed) with { Problem = problem };
                }

                return cost is { } unit
                    ? new CostLineEval(unit, CostSheetRules.LineTotal(line.Quantity, unit), CostSource.Sheet, sheet.Sheet.Revision, problem)
                    : new CostLineEval(null, null, CostSource.Sheet, sheet.Sheet.Revision, problem);
            case CostType.Labor:
                if (line.UnitCost is { } fixedLabor)
                {
                    return Eval(fixedLabor, line.Quantity, CostSource.Fixed);
                }

                if (line.PositionId is not { } position)
                {
                    return new CostLineEval(null, null, CostSource.None, null, CostLineProblem.None);
                }

                return _hourly.GetValueOrDefault(position) is > 0m and var hourly
                    ? Eval(hourly, line.Quantity, CostSource.HourlyCost)
                    : new CostLineEval(null, null, CostSource.HourlyCost, null, CostLineProblem.None);
            default:
                return Eval(line.UnitCost ?? 0m, 1m, CostSource.Value);
        }
    }

    private (decimal? Cost, CostLineProblem Problem) SheetCost(Guid item, int level, HashSet<Guid> path)
    {
        if (_memo.TryGetValue((item, level), out var known))
        {
            return known;
        }

        path.Add(item);
        var evals = _sheets[item].Lines.Select(l => Line(item, l, level, path)).ToList();
        path.Remove(item);
        var problem = evals.Select(e => e.Problem).FirstOrDefault(p => p != CostLineProblem.None);
        var result = (ReferenceCost(evals), problem);
        _memo[(item, level)] = result;
        return result;
    }

    private CostLineEval Base(Guid item, CostBasis basis, decimal quantity)
    {
        var unit = basis switch
        {
            CostBasis.AverageCost => _average.TryGetValue(item, out var average) && average > 0m ? average : (decimal?)null,
            CostBasis.LastPurchase => _lastPurchase.GetValueOrDefault(item) is > 0m and var last ? last : null,
            _ => null,
        };
        var source = basis switch
        {
            CostBasis.AverageCost => CostSource.AverageCost,
            CostBasis.LastPurchase => CostSource.LastPurchase,
            _ => CostSource.Manual,
        };
        return unit is { } u ? Eval(u, quantity, source) : new CostLineEval(null, null, source, null, CostLineProblem.None);
    }

    private static CostLineEval Eval(decimal unit, decimal quantity, CostSource source) =>
        new(unit, CostSheetRules.LineTotal(quantity, unit), source, null, CostLineProblem.None);

    /// <summary>Base efetiva do item: a da ficha dele, senão a da exceção da categoria, senão a da política.</summary>
    private CostBasis BasisOf(Guid item) =>
        item == _root ? _rootBasis : _sheets.TryGetValue(item, out var sheet) && sheet.Sheet.CostBasis is { } own ? own : _inherited[item].CostBasis;

    private async Task InheritanceAsync(HashSet<Guid> items, PricingPolicySnapshot policy, CancellationToken ct)
    {
        var categoryOf = await categories.CategoryOfAsync(items.ToList(), ct);
        var categoryIds = categoryOf.Values.Where(c => c is not null).Select(c => c!.Value).Distinct().ToList();
        var rules = categoryIds.Count == 0
            ? []
            : await db.PricingCategoryRules.AsNoTracking().Where(r => categoryIds.Contains(r.CategoryId)).ToListAsync(ct);
        var names = rules.Count == 0 ? new Dictionary<Guid, string>() : (await categories.ListAsync(ct)).ToDictionary(c => c.Id, c => c.Name);
        foreach (var item in items)
        {
            var rule = categoryOf.GetValueOrDefault(item) is { } category ? rules.FirstOrDefault(r => r.CategoryId == category) : null;
            _inherited[item] = rule?.Over(policy) ?? policy;
            _ruleName[item] = rule is null ? null : names.GetValueOrDefault(rule.CategoryId, PricingCategoryRuleService.RemovedCategory);
        }
    }

    private static IEnumerable<Guid> Components(Guid owner, IEnumerable<CostLineData> lines) =>
        lines.Where(l => l.CostType == CostType.Material && l.ItemId is { } id && id != owner).Select(l => l.ItemId!.Value);

    /// <summary>Estrutura padrão liberada vigente de cada item (ENG-03), pelo contrato da Engenharia; vazio sem item.</summary>
    public async Task<IReadOnlyDictionary<Guid, ReleasedStandardBom>> StandardOfAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken ct) =>
        itemIds.Count == 0 ? new Dictionary<Guid, ReleasedStandardBom>() : await standardBoms.ReleasedForItemsAsync(itemIds, ct);

    /// <summary>
    /// Material da ficha pela estrutura padrão (ENG-03 CA 7): um material por componente, com a quantidade por unidade (já na unidade de estoque e com
    /// a perda) e o custo vivo; a revisão marca a origem "Da estrutura padrão, rev. N". Nunca gravado.
    /// </summary>
    public static IReadOnlyList<CostLineData> StandardLines(ReleasedStandardBom standard)
    {
        ArgumentNullException.ThrowIfNull(standard);
        return standard.Components
            .Select(c => new CostLineData(CostType.Material, null, c.ItemId, null, null, null, c.QuantityPerUnit, null, standard.Revision)).ToList();
    }

    /// <summary>Composição do kit do item (CAT-09), pelo contrato do Catálogo; nula quando o item não é de kit.</summary>
    public async Task<KitComposition?> KitOfAsync(Guid itemId, CancellationToken ct) =>
        (await kits.ForItemsAsync([itemId], ct)).TryGetValue(itemId, out var kit) ? kit : null;

    /// <summary>Material da ficha pelo kit (CAT-09): um material por componente, com a quantidade por kit e o custo vivo. Nunca gravado.</summary>
    public static IReadOnlyList<CostLineData> KitLines(KitComposition? kit) =>
        kit is null ? [] : kit.Components.Select(c => new CostLineData(CostType.Material, null, c.ItemId, null, null, null, c.Quantity, null, FromKit: true)).ToList();

    /// <summary>Linha lida da estrutura padrão com quantidade 0 (ENG-03): entra na ficha como "Sem custo", nunca descartada em silêncio.</summary>
    public static bool WithoutQuantity(CostLineData line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.StandardRevision is not null && line.Quantity <= 0m;
    }

    public static CostLineData ToData(CostSheetLine l) => new(l.CostType, l.Description, l.ItemId, l.WorkCenterId, l.PositionId, l.PartyId, l.Quantity, l.UnitCost);
}
