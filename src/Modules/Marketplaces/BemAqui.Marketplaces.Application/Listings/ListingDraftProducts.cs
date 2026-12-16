using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Links;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// O produto da ficha do anúncio pelo Catálogo (MKT-06e): o produto vendável (simples ou kit) ou o <b>pai de grade</b>, que o contrato de vendáveis deixa fora
/// (vende-se a variação). Só a ficha usa: o vínculo, o estoque e o preço continuam por produto vendável.
/// </summary>
public sealed class ListingDraftProducts(ISellableProducts sellable, IProductGrades grades, LinkCatalog catalog)
{
    public async Task<SellableProduct?> FindAsync(Guid productId, CancellationToken cancellationToken = default) =>
        (await FindManyAsync([productId], cancellationToken)) is { Count: > 0 } found ? found[0] : null;

    /// <summary>Os produtos pelos ids: os vendáveis e, para os que faltarem, os pais de grade.</summary>
    public async Task<IReadOnlyList<SellableProduct>> FindManyAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        var ids = productIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        var found = (await sellable.FindManyAsync(ids, cancellationToken)).ToList();
        var missing = ids.Except(found.Select(p => p.ProductId)).ToArray();
        if (missing.Length > 0)
        {
            found.AddRange((await grades.GradesAsync(missing, cancellationToken)).Values.Select(g => g.Parent));
        }

        return found;
    }

    /// <summary>Código e nome do produto da ficha (o pai de grade com o código do item dele).</summary>
    public async Task<IReadOnlyDictionary<Guid, LinkProduct>> DescribeAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        var result = (await catalog.FindAsync(productIds, cancellationToken)).ToDictionary(p => p.Key, p => p.Value);
        var missing = productIds.Distinct().Where(id => !result.ContainsKey(id)).ToArray();
        if (missing.Length > 0)
        {
            foreach (var grade in (await grades.GradesAsync(missing, cancellationToken)).Values)
            {
                var parent = grade.Parent;
                result[parent.ProductId] = new LinkProduct(parent.ProductId, parent.ItemId, grade.Code, parent.Description, parent.IsActive, false);
            }
        }

        return result;
    }

    /// <summary>As grades dos produtos (só os pais de grade entram).</summary>
    public Task<IReadOnlyDictionary<Guid, ProductGrade>> GradesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default) =>
        grades.GradesAsync(productIds, cancellationToken);
}
