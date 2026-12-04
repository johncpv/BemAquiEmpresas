using BemAqui.Configurator.Contracts;
using BemAqui.Inventory.Contracts;

namespace BemAqui.Engineering.Application;

/// <summary>Linha do memorial já pronta para a BOM: item, quantidade por unidade do produto, unidade, perda %, observação e a marca de ajuste manual.</summary>
public sealed record MemorialBomLine(Guid ItemId, decimal Quantity, Guid UnitId, decimal ScrapPct, string? Notes, bool FromOverride);

/// <summary>Linha do memorial que ficou fora da BOM (CFG-04a CA 15), com o motivo em texto de tela.</summary>
public sealed record BomExcludedLine(Guid ItemId, string ItemCode, string ItemName, string Reason);

/// <summary>
/// Regras puras da BOM pelo memorial (CFG-04a): o mapeamento linha do memorial → linha da BOM, sem regra nova de quantidade (a necessidade é a do
/// <see cref="BomRules"/>). A linha do memorial já é por unidade do produto, na unidade de estoque, e somada por item (M-3); se o mesmo item vier em duas
/// linhas, elas se juntam numa só (o índice único <c>(bom_id, item_id)</c> nunca é violado). Item excluído, inativo, Serviço ou o produto da OS fica de fora,
/// com o motivo (premissa do CA 15: a BOM nasce com as demais).
/// </summary>
public static class BomConfigurationRules
{
    public const string Deleted = "Item excluído do estoque.";
    public const string Inactive = "Item inativo no estoque.";
    public const string Service = "Serviço não entra na BOM.";
    public const string Product = "É o produto desta OS.";
    public const string TooLarge = "Quantidade acima do limite da BOM.";

    /// <summary>Quantas linhas a BOM teria (itens distintos), para o teto de <see cref="BomRules.MaxLines"/> (CA 11).</summary>
    public static int DistinctItems(IEnumerable<ValidatedMemorialLine> lines) => lines.Select(l => l.ItemId).Distinct().Count();

    /// <summary>
    /// Mapeia as linhas na ordem do memorial. Itens repetidos se juntam: com a mesma perda, as quantidades somam; com perdas diferentes, a quantidade vira
    /// a soma de cada quantidade × (1 + perda %) com perda 0 (a necessidade da OS fica a mesma). A unidade é a da linha do memorial (a de estoque) ou, sem ela,
    /// a de estoque do item. O motivo do ajuste manual vai para a observação (até <see cref="BomRules.MaxNotes"/>).
    /// </summary>
    public static (IReadOnlyList<MemorialBomLine> Lines, IReadOnlyList<BomExcludedLine> Excluded) Map(
        IReadOnlyList<ValidatedMemorialLine> lines, IReadOnlyDictionary<Guid, ItemSummary> items, Guid? productId)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(items);
        var result = new List<MemorialBomLine>();
        var excluded = new List<BomExcludedLine>();
        foreach (var group in lines.OrderBy(l => l.Sequence).GroupBy(l => l.ItemId))
        {
            var item = items.GetValueOrDefault(group.Key);
            if (Problem(item, productId) is { } reason)
            {
                excluded.Add(new BomExcludedLine(group.Key, item?.Code ?? "—", item?.Name ?? "Item não encontrado", reason));
                continue;
            }

            var parts = group.ToList();
            var sameScrap = parts.Select(p => p.ScrapPct).Distinct().Count() == 1;
            var quantity = sameScrap
                ? parts.Sum(p => p.Quantity)
                : BomRules.Round(parts.Sum(p => p.Quantity * (1m + (p.ScrapPct / 100m))));
            var scrap = sameScrap ? parts[0].ScrapPct : 0m;
            if (quantity <= 0 || quantity > BomRules.MaxQuantity || scrap < 0 || scrap > BomRules.MaxScrapPct)
            {
                excluded.Add(new BomExcludedLine(group.Key, item!.Code, item.Name, TooLarge));
                continue;
            }

            var reasons = parts.Where(p => p.IsAdjusted && !string.IsNullOrWhiteSpace(p.AdjustmentReason)).Select(p => p.AdjustmentReason!.Trim()).Distinct().ToList();
            var notes = reasons.Count == 0 ? null : string.Join("; ", reasons);
            if (notes is { Length: > BomRules.MaxNotes })
            {
                notes = notes[..BomRules.MaxNotes];
            }

            result.Add(new MemorialBomLine(group.Key, BomRules.Round(quantity), parts[0].UnitId ?? item!.UnitId, scrap, notes, parts.Any(p => p.IsAdjusted)));
        }

        return (result, excluded);
    }

    /// <summary>Por que o item não entra na BOM: excluído (ou não achado), inativo, Serviço ou o próprio produto da OS.</summary>
    public static string? Problem(ItemSummary? item, Guid? productId) =>
        item is null || item.IsDeleted ? Deleted
        : item.Type == ItemType.Service ? Service
        : item.Id == productId ? Product
        : !item.IsActive ? Inactive
        : null;
}
