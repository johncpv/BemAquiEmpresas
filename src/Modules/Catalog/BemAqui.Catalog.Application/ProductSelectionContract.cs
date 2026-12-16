using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>
/// <see cref="IProductSelection"/> (MKT-06g CA 1): produtos raiz ativos (o pai de grade entra; a variação, não) filtrados por categoria, marca, trecho do nome ou do
/// código e "com fotos", com o código pelo <see cref="IItems"/>. Só leitura, sem preço.
/// </summary>
public sealed class ProductSelectionContract(ICatalogDb db, IItems items) : IProductSelection
{
    public const int MaxTake = 1000;

    public async Task<IReadOnlyList<ProductSelectionRow>> SelectAsync(ProductSelectionFilter filter, int take, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var query = Roots();
        if (filter.CategoryId is { } category)
        {
            query = query.Where(p => p.CategoryId == category);
        }

        if (filter.BrandId is { } brand)
        {
            query = query.Where(p => p.BrandId == brand);
        }

        if (filter.WithPhotos)
        {
            query = query.Where(p => db.ProductPhotos.Any(f => f.ProductId == p.Id));
        }

        if (filter.Term?.Trim() is { Length: > 0 } term)
        {
            var text = SearchText.Normalize(term);
            query = query.Where(p => p.SearchText.Contains(text));
        }

        var products = await query.OrderBy(p => p.SearchText).ThenBy(p => p.Id).Take(Math.Clamp(take, 1, MaxTake)).ToListAsync(cancellationToken);
        return await ProjectAsync(products, cancellationToken);
    }

    public async Task<IReadOnlyList<ProductSelectionRow>> FindAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        var ids = productIds.Distinct().ToArray();
        var products = ids.Length == 0 ? [] : await Roots().Where(p => ids.Contains(p.Id)).ToListAsync(cancellationToken);
        return await ProjectAsync(products, cancellationToken);
    }

    public async Task<ProductSelectionOptions> OptionsAsync(CancellationToken cancellationToken = default)
    {
        var categories = await db.ProductCategories.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Name).Take(500)
            .Select(c => new ProductSelectionOption(c.Id, c.Name)).ToListAsync(cancellationToken);
        var brands = await db.ProductBrands.AsNoTracking().OrderBy(b => b.NormalizedName).Take(500)
            .Select(b => new ProductSelectionOption(b.Id, b.Name)).ToListAsync(cancellationToken);
        return new ProductSelectionOptions(categories, brands);
    }

    private IQueryable<Product> Roots() => db.Products.AsNoTracking().Where(p => p.IsActive && p.VariantOfProductId == null);

    private async Task<IReadOnlyList<ProductSelectionRow>> ProjectAsync(List<Product> products, CancellationToken cancellationToken)
    {
        if (products.Count == 0)
        {
            return [];
        }

        var ids = products.Select(p => p.Id).ToArray();
        var withPhotos = (await db.ProductPhotos.AsNoTracking().Where(f => ids.Contains(f.ProductId)).Select(f => f.ProductId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        var categoryIds = products.Select(p => p.CategoryId).Distinct().ToArray();
        var categories = await db.ProductCategories.IgnoreQueryFilters().AsNoTracking().Where(c => categoryIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var brandIds = products.Where(p => p.BrandId is not null).Select(p => p.BrandId!.Value).Distinct().ToArray();
        var brands = brandIds.Length == 0 ? new Dictionary<Guid, string>()
            : await db.ProductBrands.IgnoreQueryFilters().AsNoTracking().Where(b => brandIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);
        var codes = (await items.FindAsync(products.Select(p => p.ItemId).Distinct().ToList(), cancellationToken)).ToDictionary(i => i.Id, i => i.Code);
        return products.Select(p => new ProductSelectionRow(p.Id, p.ItemId, codes.GetValueOrDefault(p.ItemId) ?? string.Empty, p.SaleName, p.CategoryId,
            categories.GetValueOrDefault(p.CategoryId), p.BrandId is { } b ? brands.GetValueOrDefault(b) : null, withPhotos.Contains(p.Id), p.HasVariants)).ToList();
    }
}
