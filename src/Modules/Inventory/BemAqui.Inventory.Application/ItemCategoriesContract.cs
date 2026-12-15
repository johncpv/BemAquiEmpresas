using BemAqui.Inventory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Inventory.Application;

/// <summary>Implementação de <see cref="IItemCategories"/> (PRC-01): só leitura, ordenada pelo nome.</summary>
public sealed class ItemCategoriesContract(IInventoryDb db) : IItemCategories
{
    public async Task<IReadOnlyList<ItemCategoryOption>> ListAsync(CancellationToken cancellationToken = default) =>
        await db.ItemCategories.AsNoTracking().OrderBy(c => c.Name)
            .Select(c => new ItemCategoryOption(c.Id, c.Name, c.ParentId, c.IsActive)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, Guid?>> CategoryOfAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
        {
            return new Dictionary<Guid, Guid?>();
        }

        var ids = itemIds.Distinct().ToList();
        return await db.Items.IgnoreQueryFilters().AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.CategoryId, cancellationToken);
    }
}
