using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>
/// <see cref="ISellableProducts"/> e <see cref="ICatalogLookup"/> (CAT-01 CA 12 e 13, contrato com a VND-01): o produto vendável com o preço
/// vigente da tabela pedida e a unidade do item (pelo <see cref="IItems"/>). O pai de grade fica fora: vende-se a variação. As consultas usam os
/// índices do GTIN (único), do PLU e do trigrama do nome.
/// </summary>
public sealed class CatalogReadContract(ICatalogDb db, CatalogDefaults defaults, IItems items, PriceListPrices listPrices)
    : ISellableProducts, ICatalogLookup, ICatalogStatus, IProductBarcodes, IProductGrades
{
    /// <summary>
    /// MKT-06e: os pais de grade com as variações não excluídas (ativas e inativas), no mesmo tipo do produto vendável, com o código do item. Os valores vêm na
    /// ordem gravada; a ordem das variações é a de criação.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, ProductGrade>> GradesAsync(IReadOnlyCollection<Guid> parentIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parentIds);
        var ids = parentIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, ProductGrade>();
        }

        var parents = await db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => ids.Contains(p.Id) && p.HasVariants).ToListAsync(cancellationToken);
        if (parents.Count == 0)
        {
            return new Dictionary<Guid, ProductGrade>();
        }

        var found = parents.Select(p => (Guid?)p.Id).ToArray();
        var variants = await db.Products.AsNoTracking().Where(p => found.Contains(p.VariantOfProductId)).OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .ToListAsync(cancellationToken);
        var projected = (await ProjectAsync([.. parents, .. variants], null, cancellationToken)).ToDictionary(p => p.ProductId);
        var codes = (await items.FindAsync(parents.Concat(variants).Select(p => p.ItemId).Distinct().ToList(), cancellationToken)).ToDictionary(i => i.Id, i => i.Code);
        var result = new Dictionary<Guid, ProductGrade>();
        foreach (var parent in parents)
        {
            var own = variants.Where(v => v.VariantOfProductId == parent.Id && projected.ContainsKey(v.Id))
                .Select(v => new GradeVariant(projected[v.Id], codes.GetValueOrDefault(v.ItemId) ?? string.Empty,
                    (v.VariantAttributes ?? []).Where(a => !string.IsNullOrWhiteSpace(a.Key) && !string.IsNullOrWhiteSpace(a.Value))
                        .Select(a => new GradeValue(a.Key.Trim(), a.Value.Trim())).ToList()))
                .ToList();
            var names = own.SelectMany(v => v.Values.Select(x => x.Name)).Distinct(StringComparer.Ordinal).ToList();
            result[parent.Id] = new ProductGrade(projected[parent.Id], codes.GetValueOrDefault(parent.ItemId) ?? string.Empty, names, own);
        }

        return result;
    }

    /// <summary>PERF-04, passo "Importar produtos": algum produto cadastrado (os excluídos ficam fora pelo filtro de consulta).</summary>
    public Task<bool> HasProductsAsync(CancellationToken cancellationToken = default) => db.Products.AnyAsync(cancellationToken);

    /// <summary>PRC-00: itens dos produtos ativos e vendáveis com o GTIN (inclusive o da embalagem); não lê preço nem cria tabela.</summary>
    public async Task<IReadOnlyList<Guid>> ItemIdsByGtinAsync(string gtin, CancellationToken cancellationToken = default)
    {
        var code = GtinRules.Normalize(gtin);
        if (!GtinRules.Lengths.Contains(code.Length) || !code.All(char.IsAsciiDigit))
        {
            return [];
        }

        var productIds = db.ProductBarcodes.AsNoTracking().Where(b => b.Gtin == code).Select(b => b.ProductId);
        return await Sellable().Where(p => productIds.Contains(p.Id)).Select(p => p.ItemId).Distinct().Take(5).ToListAsync(cancellationToken);
    }

    public async Task<SellableProduct?> FindAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var found = await FindManyAsync([productId], cancellationToken);
        return found.Count == 0 ? null : found[0];
    }

    public async Task<IReadOnlyList<SellableProduct>> FindManyAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        if (productIds.Count == 0)
        {
            return [];
        }

        var products = await db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => productIds.Contains(p.Id) && !p.HasVariants).ToListAsync(cancellationToken);
        return await ProjectAsync(products, null, cancellationToken);
    }

    public async Task<IReadOnlyList<ProductItemLink>> ItemLinksAsync(IReadOnlyCollection<Guid>? productIds, IReadOnlyCollection<Guid>? itemIds, CancellationToken cancellationToken = default)
    {
        var query = db.Products.AsNoTracking().Where(p => !p.HasVariants);
        if (productIds is not null)
        {
            query = query.Where(p => productIds.Contains(p.Id));
        }

        if (itemIds is not null)
        {
            query = query.Where(p => itemIds.Contains(p.ItemId));
        }

        return await query.Select(p => new ProductItemLink(p.Id, p.ItemId)).ToListAsync(cancellationToken);
    }

    public async Task<CatalogLookupHit?> ByGtinAsync(string gtin, Guid? priceListId = null, CancellationToken cancellationToken = default)
    {
        var code = GtinRules.Normalize(gtin);
        if (code.Length == 0)
        {
            return null;
        }

        var barcode = await db.ProductBarcodes.AsNoTracking().FirstOrDefaultAsync(b => b.Gtin == code, cancellationToken);
        if (barcode is null)
        {
            return null;
        }

        var product = await Sellable().FirstOrDefaultAsync(p => p.Id == barcode.ProductId, cancellationToken);
        return product is null ? null : new CatalogLookupHit((await ProjectAsync([product], priceListId, cancellationToken))[0], CatalogLookupMatch.Gtin, barcode.Gtin, barcode.PackQuantity);
    }

    public async Task<CatalogLookupHit?> ByPluAsync(string plu, Guid? priceListId = null, CancellationToken cancellationToken = default)
    {
        var code = (plu ?? string.Empty).Trim();
        if (!ProductRules.IsValidPlu(code))
        {
            return null;
        }

        var product = await Sellable().FirstOrDefaultAsync(p => p.Plu == code, cancellationToken);
        return product is null ? null : new CatalogLookupHit((await ProjectAsync([product], priceListId, cancellationToken))[0], CatalogLookupMatch.Plu, null, 1m);
    }

    public async Task<IReadOnlyList<CatalogLookupHit>> SearchAsync(string term, int limit = 20, Guid? priceListId = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(term) || term.Trim().Length < 2)
        {
            return [];
        }

        var text = SearchText.Normalize(term);
        var products = await Sellable().Where(p => p.SearchText.Contains(text)).OrderBy(p => p.SaleName).Take(Math.Clamp(limit, 1, 50)).ToListAsync(cancellationToken);
        return (await ProjectAsync(products, priceListId, cancellationToken)).Select(p => new CatalogLookupHit(p, CatalogLookupMatch.Name, null, 1m)).ToList();
    }

    public async Task<CatalogListingPage> ListAsync(string? term, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var query = Sellable();
        var text = term?.Trim() ?? string.Empty;
        if (text.Length > 0)
        {
            var normalized = SearchText.Normalize(text);
            var gtin = GtinRules.Normalize(text);
            var byGtin = gtin.Length == 0 ? [] : await db.ProductBarcodes.AsNoTracking().Where(b => b.Gtin == gtin).Select(b => b.ProductId).ToListAsync(cancellationToken);
            var byCode = (await items.FindByCodesAsync([text], cancellationToken)).Select(i => i.Id).ToList();
            query = query.Where(p => p.SearchText.Contains(normalized) || byGtin.Contains(p.Id) || byCode.Contains(p.ItemId));
        }

        var size = Math.Clamp(pageSize, 1, 100);
        var total = await query.CountAsync(cancellationToken);
        var products = await query.OrderBy(p => p.SaleName).ThenBy(p => p.Id).Skip((Math.Max(1, page) - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new CatalogListingPage(await ListingsAsync(products, cancellationToken), total);
    }

    public async Task<CatalogListing?> ListingAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var products = await Sellable().Where(p => p.Id == productId).ToListAsync(cancellationToken);
        return (await ListingsAsync(products, cancellationToken)) is [var first, ..] ? first : null;
    }

    private async Task<IReadOnlyList<CatalogListing>> ListingsAsync(List<Product> products, CancellationToken ct)
    {
        if (products.Count == 0)
        {
            return [];
        }

        var ids = products.Select(p => p.Id).ToList();
        var gtins = (await db.ProductBarcodes.AsNoTracking().Where(b => ids.Contains(b.ProductId)).Select(b => new { b.ProductId, b.Gtin, b.PackQuantity }).ToListAsync(ct))
            .GroupBy(b => b.ProductId).ToDictionary(g => g.Key, g => g.OrderBy(b => b.PackQuantity == 1m ? 0 : 1).ThenBy(b => b.Gtin, StringComparer.Ordinal).First().Gtin);
        var codes = (await items.FindAsync(products.Select(p => p.ItemId).Distinct().ToList(), ct)).ToDictionary(i => i.Id, i => i.Code);
        return (await ProjectAsync(products, null, ct)).Select(p => new CatalogListing(p, codes.GetValueOrDefault(p.ItemId), gtins.GetValueOrDefault(p.ProductId))).ToList();
    }

    private IQueryable<Product> Sellable() => db.Products.AsNoTracking().Where(p => p.IsActive && !p.HasVariants);

    private async Task<IReadOnlyList<SellableProduct>> ProjectAsync(List<Product> products, Guid? priceListId, CancellationToken ct)
    {
        if (products.Count == 0)
        {
            return [];
        }

        var list = priceListId is { } wanted
            ? await db.PriceLists.AsNoTracking().FirstOrDefaultAsync(l => l.Id == wanted, ct) ?? await defaults.DefaultPriceListAsync(ct)
            : await defaults.DefaultPriceListAsync(ct);
        var ids = products.Select(p => p.Id).ToList();
        // CAT-03a: o preço efetivo (na derivada, o da base com a regra).
        var prices = await listPrices.ForAsync([list], ids, ct);
        var found = (await items.FindAsync(products.Select(p => p.ItemId).Distinct().ToList(), ct)).ToDictionary(i => i.Id);
        // CAT-10a: marca e descrição do pai na variação; embalagem e prazo do pai quando a variação não tem os seus.
        var parentIds = products.Where(p => p.VariantOfProductId is not null).Select(p => p.VariantOfProductId!.Value).Distinct().ToList();
        var parents = parentIds.Count == 0 ? new Dictionary<Guid, Product>()
            : await db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => parentIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var brandIds = products.Concat(parents.Values).Where(p => p.BrandId is not null).Select(p => p.BrandId!.Value).Distinct().ToList();
        var brands = brandIds.Count == 0 ? new Dictionary<Guid, string>()
            : await db.ProductBrands.IgnoreQueryFilters().AsNoTracking().Where(b => brandIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, ct);
        // MKT-06b: a categoria do ERP (na variação, a do pai) e o código de barras da unidade, para a ficha do anúncio do canal.
        var categoryIds = products.Select(p => CategoryOf(p, parents)).Distinct().ToArray();
        var categories = await db.ProductCategories.IgnoreQueryFilters().AsNoTracking().Where(c => categoryIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var productIds = ids.ToArray();
        var gtins = (await db.ProductBarcodes.AsNoTracking().Where(b => productIds.Contains(b.ProductId)).Select(b => new { b.ProductId, b.Gtin, b.PackQuantity }).ToListAsync(ct))
            .GroupBy(b => b.ProductId)
            .ToDictionary(g => g.Key, g => g.OrderBy(b => b.PackQuantity == 1m ? 0 : 1).ThenBy(b => b.Gtin, StringComparer.Ordinal).First().Gtin);
        return products.Select(p =>
        {
            var item = found.GetValueOrDefault(p.ItemId);
            var parent = p.VariantOfProductId is { } parentId ? parents.GetValueOrDefault(parentId) : null;
            var root = SaleDataInheritance.Root(p, parent);
            var package = SaleDataInheritance.Package(p, parent);
            return new SellableProduct(p.Id, p.VariantOfProductId, p.SaleName, item?.UnitId ?? Guid.Empty, item?.UnitCode ?? string.Empty, p.ItemId,
                prices.TryGetValue((list.Id, p.Id), out var price) ? price : null, list.Id, list.Version, p.IsActive && !p.IsDeleted, p.IsWeighable, p.Plu,
                root.BrandId is { } brandId ? brands.GetValueOrDefault(brandId) : null, root.BrandNone,
                package is null ? null : new SellablePackage(package.WeightG, package.HeightCm, package.WidthCm, package.LengthCm),
                SaleDataInheritance.ManufacturingDays(p, parent), root.SaleDescription, CategoryOf(p, parents), categories.GetValueOrDefault(CategoryOf(p, parents)),
                gtins.GetValueOrDefault(p.Id));
        }).ToList();
    }

    private static Guid CategoryOf(Product product, Dictionary<Guid, Product> parents) =>
        product.VariantOfProductId is { } parentId && parents.TryGetValue(parentId, out var parent) ? parent.CategoryId : product.CategoryId;
}

/// <summary>Item com produto no Catálogo não é excluído no Estoque (CA 4: um produto por item; o produto aponta para ele).</summary>
public sealed class CatalogItemUsage(ICatalogDb db) : IItemUsageProvider
{
    public Task<bool> HasMovementAsync(Guid itemId, CancellationToken cancellationToken = default) => Task.FromResult(false);

    public Task<bool> HasBalanceAsync(Guid itemId, CancellationToken cancellationToken = default) => Task.FromResult(false);

    public async Task<string?> UsageAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        await db.Products.AnyAsync(p => p.ItemId == itemId, cancellationToken) ? "produto do catálogo"
        : await IsKitComponentAsync(itemId, cancellationToken) ? "componente de kit do catálogo"
        : null;

    public Task<bool> IsKitComponentAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        db.KitComponents.AnyAsync(k => k.ItemId == itemId && db.Products.Any(p => p.Id == k.ProductId && p.IsKit), cancellationToken);
}

/// <summary>
/// <see cref="IItemBarcodeProvider"/> (PDV-17): os códigos de barras do produto de cada item, para a lista e o cadastro de Estoque → Itens. Inclui
/// produto inativo (o item continua na lista); excluído e pai de grade ficam fora. Só leitura, sem preço.
/// </summary>
public sealed class CatalogItemBarcodes(ICatalogDb db) : IItemBarcodeProvider
{
    public async Task<IReadOnlyList<ItemBarcodes>> ForItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
        {
            return [];
        }

        var ids = itemIds.Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => !p.HasVariants && ids.Contains(p.ItemId))
            .OrderBy(p => p.Id).Select(p => new { p.Id, p.ItemId }).ToListAsync(cancellationToken);
        if (products.Count == 0)
        {
            return [];
        }

        var productIds = products.Select(p => p.Id).ToList();
        var gtins = (await db.ProductBarcodes.AsNoTracking().Where(b => productIds.Contains(b.ProductId))
                .Select(b => new { b.ProductId, b.Gtin, b.PackQuantity }).ToListAsync(cancellationToken))
            .ToLookup(b => b.ProductId);
        // Um produto por item (CAT-01 CA 4); se houver mais de um, vale o primeiro pelo id.
        return products.GroupBy(p => p.ItemId).Select(g => g.First())
            .Select(p => new ItemBarcodes(p.ItemId, p.Id,
                gtins[p.Id].OrderBy(b => b.PackQuantity == 1m ? 0 : 1).ThenBy(b => b.PackQuantity).ThenBy(b => b.Gtin, StringComparer.Ordinal).Select(b => b.Gtin).ToList()))
            .ToList();
    }

    public async Task<IReadOnlyList<Guid>> ItemIdsByGtinAsync(string gtin, CancellationToken cancellationToken = default)
    {
        var code = GtinRules.Normalize(gtin);
        if (!GtinRules.Lengths.Contains(code.Length) || !code.All(char.IsAsciiDigit))
        {
            return [];
        }

        var productIds = db.ProductBarcodes.AsNoTracking().Where(b => b.Gtin == code).Select(b => b.ProductId);
        return await db.Products.AsNoTracking().Where(p => !p.HasVariants && productIds.Contains(p.Id)).Select(p => p.ItemId).Distinct().Take(20).ToListAsync(cancellationToken);
    }
}
