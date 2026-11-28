using BemAqui.Inventory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Inventory.Application;

/// <summary>Implementação de <see cref="IItemCategories"/> (PRC-01): só leitura, ordenada pelo nome.</summary>
public sealed class ItemCategoriesContract(IInventoryDb db) : IItemCategories
{
    public async Task<IReadOnlyList<ItemCategoryOption>> ListAsync(CancellationToken cancellationToken = default) =>
        await db.ItemCategories.AsNoTracking().OrderBy(c => c.Name)
            .Select(c => new ItemCategoryOption(c.Id, c.Name, c.ParentId, c.IsActive)).ToListAsync(cancellationToken);
}
