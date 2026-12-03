using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.RuleKinds;
using BemAqui.Inventory.Contracts;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Portas do motor sobre o <c>Inventory.Contracts</c> (CA 16 e 27): o motor é síncrono e puro, então a aplicação lê antes o que ele pode
/// perguntar (os itens da definição e as conversões desses itens) e entrega um retrato em memória. O Configurador não lê custo.
/// </summary>
public sealed class ConfiguratorInventoryPorts(IItems items, IItemUnits units)
{
    /// <summary>Itens pelo código exato; excluído conta como inexistente, inativo volta marcado (aviso, não erro).</summary>
    public async Task<IItemLookup> LoadItemLookupAsync(IEnumerable<string> codes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var distinct = codes.Distinct(StringComparer.Ordinal).ToList();
        var found = distinct.Count == 0 ? [] : await items.FindByCodesAsync(distinct, cancellationToken);
        return new Snapshot(found.Where(i => !i.IsDeleted).GroupBy(i => i.Code, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => new ItemInfo(g.First().Id, g.First().Code, g.First().IsActive, g.First().UnitId), StringComparer.Ordinal));
    }

    /// <summary>
    /// Catálogo de itens da regra pronta em lote (M-6, revisão da CFG-01c): a geração consulta item por id e por código, e cada consulta ao banco por
    /// item custaria uma ida por regra. Aqui são duas consultas no total (por ids e por códigos), qualquer que seja o número de regras; a geração
    /// roda sobre este retrato em memória. Item excluído conta como inexistente; inativo volta marcado.
    /// </summary>
    public async Task<IRuleItemCatalog> LoadRuleItemCatalogAsync(IEnumerable<Guid> ids, IEnumerable<string> codes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(codes);
        var idList = ids.Distinct().ToList();
        var codeList = codes.Distinct(StringComparer.Ordinal).ToList();
        var byId = idList.Count == 0 ? [] : await items.FindAsync(idList, cancellationToken);
        var byCode = codeList.Count == 0 ? [] : await items.FindByCodesAsync(codeList, cancellationToken);
        var all = byId.Concat(byCode).Where(i => !i.IsDeleted).GroupBy(i => i.Id).Select(g => g.First()).ToList();
        return new RuleCatalog(
            all.ToDictionary(i => i.Id, i => new RuleItem(new ItemInfo(i.Id, i.Code, i.IsActive, i.UnitId), i.Name)),
            all.GroupBy(i => i.Code, StringComparer.Ordinal).ToDictionary(g => g.Key, g => new RuleItem(new ItemInfo(g.First().Id, g.First().Code, g.First().IsActive, g.First().UnitId), g.First().Name), StringComparer.Ordinal));
    }

    /// <summary>Conversões de unidade dos itens para a unidade de estoque (fator "quanto 1 desta unidade vale na de estoque").</summary>
    public async Task<IUnitConverter> LoadUnitConverterAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var options = itemIds.Count == 0
            ? new Dictionary<Guid, IReadOnlyList<ItemUnitOption>>()
            : (await units.ForItemsAsync(itemIds, cancellationToken)).ToDictionary(p => p.Key, p => p.Value);
        return new Converter(options);
    }

    private sealed class RuleCatalog(IReadOnlyDictionary<Guid, RuleItem> byId, IReadOnlyDictionary<string, RuleItem> byCode) : IRuleItemCatalog
    {
        public RuleItem? Find(Guid itemId) => byId.GetValueOrDefault(itemId);

        public RuleItem? FindByCode(string code) => byCode.GetValueOrDefault(code);
    }

    private sealed class Snapshot(IReadOnlyDictionary<string, ItemInfo> byCode) : IItemLookup
    {
        public ItemInfo? Find(string code) => byCode.GetValueOrDefault(code);
    }

    private sealed class Converter(IReadOnlyDictionary<Guid, IReadOnlyList<ItemUnitOption>> options) : IUnitConverter
    {
        public decimal? Convert(Guid itemId, decimal quantity, Guid fromUnitId, Guid toUnitId)
        {
            if (fromUnitId == toUnitId)
            {
                return quantity;
            }

            if (!options.TryGetValue(itemId, out var list))
            {
                return null;
            }

            var from = list.FirstOrDefault(o => o.UnitId == fromUnitId);
            var to = list.FirstOrDefault(o => o.UnitId == toUnitId);
            return from is null || to is null || to.ToStock == 0m ? null : quantity * from.ToStock / to.ToStock;
        }
    }
}
