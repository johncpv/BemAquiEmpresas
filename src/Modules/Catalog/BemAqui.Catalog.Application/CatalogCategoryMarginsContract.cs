using BemAqui.Catalog.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>Implementação de <see cref="ICatalogCategoryMargins"/> (PRC-01): categorias não excluídas com margem ou markup padrão.</summary>
public sealed class CatalogCategoryMarginsContract(ICatalogDb db) : ICatalogCategoryMargins
{
    public async Task<IReadOnlyList<CatalogCategoryMargin>> ListAsync(CancellationToken cancellationToken = default) =>
        await db.ProductCategories.AsNoTracking().Where(c => c.DefaultMarginPercent != null || c.DefaultMarkupPercent != null).OrderBy(c => c.Name)
            .Select(c => new CatalogCategoryMargin(c.Name, c.DefaultMarginPercent, c.DefaultMarkupPercent)).ToListAsync(cancellationToken);
}
