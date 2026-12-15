using BemAqui.Catalog.Contracts;
using BemAqui.Inventory.Contracts;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Links;

/// <summary>Produto vendável como o vínculo o enxerga: o id, o código (o do item de estoque), o nome de venda, se está ativo e se é kit.</summary>
public sealed record LinkProduct(Guid ProductId, Guid ItemId, string Code, string Name, bool IsActive, bool IsKit);

/// <summary>Componente de kit para o painel do vínculo: o que cada venda vai baixar (quantidade por kit, unidade de estoque).</summary>
public sealed record LinkKitComponent(string Code, string Name, decimal Quantity);

/// <summary>
/// O Catálogo e o Estoque vistos pelo vínculo, <b>só pelos contratos públicos</b> (ADR 0006, nenhum contrato novo): o "código do produto" é o código do item de estoque
/// (<see cref="IItems.FindByCodesAsync"/>) e o par item ↔ produto vem do <see cref="ISellableProducts.ItemLinksAsync"/>. O pai de grade nunca aparece (não é vendável).
/// </summary>
public sealed class LinkCatalog(ISellableProducts sellable, IItems items, IProductBarcodes barcodes, ICatalogLookup lookup, IKits kits, IOptions<ListingLinkOptions> options)
{
    private const int Chunk = 500;

    /// <summary>Os produtos pelo id, com código e nome; inexistente ou pai de grade fica fora. Inativos vêm com <c>IsActive</c> falso.</summary>
    public async Task<IReadOnlyDictionary<Guid, LinkProduct>> FindAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<Guid, LinkProduct>();
        foreach (var chunk in productIds.Distinct().Chunk(Chunk))
        {
            var found = await sellable.FindManyAsync(chunk, cancellationToken);
            foreach (var product in await DescribeAsync(found, cancellationToken))
            {
                result[product.ProductId] = product;
            }
        }

        return result;
    }

    /// <summary>
    /// Produtos vendáveis cujo código é exatamente um dos <paramref name="codes"/> (ativos e inativos; quem chama decide). Chave: o código como está no cadastro.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, List<LinkProduct>>> ByCodesAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, List<LinkProduct>>(StringComparer.Ordinal);
        foreach (var chunk in codes.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.Ordinal).Chunk(Chunk))
        {
            var found = await items.FindByCodesAsync(chunk, cancellationToken);
            if (found.Count == 0)
            {
                continue;
            }

            var pairs = await sellable.ItemLinksAsync(null, found.Select(i => i.Id).ToList(), cancellationToken);
            var products = await FindAsync(pairs.Select(p => p.ProductId).ToList(), cancellationToken);
            foreach (var product in products.Values)
            {
                if (!result.TryGetValue(product.Code, out var list))
                {
                    result[product.Code] = list = [];
                }

                list.Add(product);
            }
        }

        return result;
    }

    /// <summary>Produtos ativos e vendáveis com o código de barras (o GTIN é conferido pelo Catálogo); inválido ou desconhecido: lista vazia.</summary>
    public async Task<IReadOnlyList<LinkProduct>> ByBarcodeAsync(string gtin, CancellationToken cancellationToken = default)
    {
        var itemIds = await barcodes.ItemIdsByGtinAsync(gtin, cancellationToken);
        if (itemIds.Count == 0)
        {
            return [];
        }

        var pairs = await sellable.ItemLinksAsync(null, itemIds, cancellationToken);
        return (await FindAsync(pairs.Select(p => p.ProductId).ToList(), cancellationToken)).Values.Where(p => p.IsActive).ToList();
    }

    /// <summary>
    /// Os produtos ativos e vendáveis por código normalizado (sem espaços e em maiúsculas), para o "Quase igual". Lê a vitrine do Catálogo por página, até o teto
    /// configurado de produtos (<see cref="ListingLinkOptions.MaxCatalogScan"/>): passando dele, a leitura para e o "Quase igual" pode faltar (nunca sobra).
    /// </summary>
    public async Task<IReadOnlyDictionary<string, List<LinkProduct>>> NormalizedCodesAsync(CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, List<LinkProduct>>(StringComparer.Ordinal);
        const int pageSize = 100;
        var max = Math.Max(0, options.Value.MaxCatalogScan);
        for (var page = 1; (page - 1) * pageSize < max; page++)
        {
            var listing = await lookup.ListAsync(null, page, pageSize, cancellationToken);
            foreach (var entry in listing.Items)
            {
                if (Domain.ListingLinkRules.NormalizeSku(entry.Code) is not { } normalized)
                {
                    continue;
                }

                if (!result.TryGetValue(normalized, out var list))
                {
                    result[normalized] = list = [];
                }

                list.Add(new LinkProduct(entry.Product.ProductId, entry.Product.ItemId, entry.Code!, entry.Product.Description, entry.Product.IsActive, false));
            }

            if (listing.Items.Count < pageSize || page * pageSize >= listing.Total)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>Busca do painel "Vincular": por código exato, código de barras ou trecho do nome. Só ativos e vendáveis; até 20.</summary>
    public async Task<IReadOnlyList<LinkProduct>> SearchAsync(string term, CancellationToken cancellationToken = default)
    {
        var text = term.Trim();
        var found = new Dictionary<Guid, LinkProduct>();
        if ((await ByCodesAsync([text], cancellationToken)).TryGetValue(text, out var byCode))
        {
            foreach (var p in byCode.Where(p => p.IsActive))
            {
                found[p.ProductId] = p;
            }
        }

        foreach (var p in await ByBarcodeAsync(text, cancellationToken))
        {
            found[p.ProductId] = p;
        }

        var hits = await lookup.SearchAsync(text, 20, null, cancellationToken);
        foreach (var p in await DescribeAsync(hits.Select(h => h.Product).ToList(), cancellationToken))
        {
            found.TryAdd(p.ProductId, p);
        }

        return found.Values.Where(p => p.IsActive).Take(20).ToList();
    }

    /// <summary>Componentes de cada kit (chave: o produto do kit), com código, nome e a quantidade por kit.</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<LinkKitComponent>>> KitComponentsAsync(IReadOnlyCollection<LinkProduct> products, CancellationToken cancellationToken = default)
    {
        var kitProducts = products.Where(p => p.IsKit).ToList();
        if (kitProducts.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<LinkKitComponent>>();
        }

        var compositions = await kits.ForItemsAsync(kitProducts.Select(p => p.ItemId).Distinct().ToList(), cancellationToken);
        var componentIds = compositions.Values.SelectMany(c => c.Components).Select(c => c.ItemId).Distinct().ToList();
        var names = (await items.FindAsync(componentIds, cancellationToken)).ToDictionary(i => i.Id);
        var result = new Dictionary<Guid, IReadOnlyList<LinkKitComponent>>();
        foreach (var product in kitProducts)
        {
            if (compositions.TryGetValue(product.ItemId, out var composition))
            {
                result[product.ProductId] = composition.Components.Where(c => c.Stock)
                    .Select(c => names.TryGetValue(c.ItemId, out var item) ? new LinkKitComponent(item.Code, item.Name, c.Quantity) : new LinkKitComponent("—", "Item removido", c.Quantity)).ToList();
            }
        }

        return result;
    }

    private async Task<IReadOnlyList<LinkProduct>> DescribeAsync(IReadOnlyList<SellableProduct> found, CancellationToken cancellationToken)
    {
        if (found.Count == 0)
        {
            return [];
        }

        var itemIds = found.Select(p => p.ItemId).Distinct().ToList();
        var codes = (await items.FindAsync(itemIds, cancellationToken)).ToDictionary(i => i.Id, i => i.Code);
        var kitItems = await kits.ForItemsAsync(itemIds, cancellationToken);
        return found.Select(p => new LinkProduct(p.ProductId, p.ItemId, codes.GetValueOrDefault(p.ItemId) ?? string.Empty, p.Description, p.IsActive, kitItems.ContainsKey(p.ItemId))).ToList();
    }
}
