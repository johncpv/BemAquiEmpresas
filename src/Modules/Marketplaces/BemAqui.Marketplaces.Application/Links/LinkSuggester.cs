using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Links;

/// <summary>O que pode ser vinculado: o anúncio sem variações, ou cada variação (o anúncio com variações só se vincula por variação).</summary>
public sealed record LinkTarget(Guid ListingId, Guid? VariationId, string Title, string? Sku, string? Barcode, string? VariationLabel);

/// <summary>O que a sugestão achou para um alvo: o produto e a origem, ou o conflito que impede a sugestão (nunca entra no lote).</summary>
public sealed record SuggestionOutcome(LinkTarget Target, LinkProduct? Product, ListingLinkSource? Source, string? Conflict);

/// <summary>
/// As sugestões de vínculo (MKT-00e2 CA 3 a 6), refeitas a cada importação: para cada alvo sem vínculo confirmado, nessa ordem, (1) SKU igual ao código de <b>um e só
/// um</b> produto vendável ativo, (2) código de barras válido de um e só um produto ativo e (3) "Quase igual: confira", o SKU igual ao código só ignorando maiúsculas,
/// minúsculas e espaços. SKU vazio, código de barras inválido ou mais de um produto não sugerem. Vínculo confirmado nunca é tocado; a sugestão que não se sustenta
/// mais (SKU mudou, anúncio sumiu) é refeita ou some. A sugestão não vale para nada (só o confirmado vale).
/// </summary>
public sealed class LinkSuggester(IMarketplacesDb db, LinkCatalog catalog)
{
    public const string DuplicateCode = "Mais de um produto com este código no cadastro";
    public const string InactiveProduct = "Produto inativo";
    public const string DuplicateBarcode = "Mais de um produto com este código de barras";
    public const string DuplicateNear = "Mais de um produto com código quase igual";

    /// <summary>Refaz as sugestões da conta e devolve o resultado de cada alvo ainda sem vínculo confirmado (com os conflitos, para a prévia do lote).</summary>
    public async Task<IReadOnlyList<SuggestionOutcome>> RefreshAsync(Guid accountId, IReadOnlyCollection<Guid>? listingIds = null, CancellationToken cancellationToken = default)
    {
        var targets = await TargetsAsync(db, accountId, listingIds, cancellationToken);
        var links = await db.ListingLinks.Where(k => k.AccountId == accountId && (listingIds == null || listingIds.Contains(k.ListingId))).ToListAsync(cancellationToken);
        var byTarget = links.GroupBy(k => (k.ListingId, k.VariationId)).ToDictionary(g => g.Key, g => g.First());
        var open = targets.Where(t => !(byTarget.TryGetValue((t.ListingId, t.VariationId), out var link) && link.IsConfirmed)).ToList();
        var outcomes = await MatchAsync(open, cancellationToken);
        foreach (var outcome in outcomes)
        {
            var key = (outcome.Target.ListingId, outcome.Target.VariationId);
            byTarget.TryGetValue(key, out var existing);
            if (outcome.Product is { } product && outcome.Source is { } source)
            {
                if (existing is null)
                {
                    db.ListingLinks.Add(ListingLink.Suggest(accountId, key.ListingId, key.VariationId, product.ProductId, source));
                }
                else
                {
                    existing.Resuggest(product.ProductId, source);
                }
            }
            else if (existing is { IsConfirmed: false })
            {
                db.ListingLinks.Remove(existing);
            }
        }

        // Sugestão de alvo que não existe mais (anúncio ou variação sumiu, ou o anúncio passou a ter variações): some.
        var valid = targets.Select(t => (t.ListingId, t.VariationId)).ToHashSet();
        foreach (var stale in links.Where(k => !k.IsConfirmed && !valid.Contains((k.ListingId, k.VariationId))))
        {
            db.ListingLinks.Remove(stale);
        }

        await db.SaveChangesAsync(cancellationToken);
        return outcomes;
    }

    /// <summary>Os alvos da conta: anúncio sem variações e cada variação ativa do anúncio com variações; só anúncios que não sumiram do canal.</summary>
    public static async Task<List<LinkTarget>> TargetsAsync(IMarketplacesDb db, Guid accountId, IReadOnlyCollection<Guid>? listingIds, CancellationToken cancellationToken)
    {
        var query = db.Listings.AsNoTracking().Where(l => l.AccountId == accountId && l.RemovedAt == null);
        if (listingIds is not null)
        {
            query = query.Where(l => listingIds.Contains(l.Id));
        }

        var rows = await query.Select(l => new
        {
            l.Id, l.Title, l.SellerSku, l.Barcode, l.HasVariations,
            Variations = l.Variations.Where(v => v.RemovedAt == null).Select(v => new { v.Id, v.SellerSku, v.Barcode, v.Attributes, v.ExternalId }).ToList(),
        }).ToListAsync(cancellationToken);
        var targets = new List<LinkTarget>();
        foreach (var l in rows)
        {
            if (!l.HasVariations)
            {
                targets.Add(new LinkTarget(l.Id, null, l.Title, l.SellerSku, l.Barcode, null));
                continue;
            }

            targets.AddRange(l.Variations.Select(v => new LinkTarget(l.Id, v.Id, l.Title, v.SellerSku, v.Barcode, VariationLabel(v.Attributes, v.ExternalId))));
        }

        return targets;
    }

    /// <summary>"Cor: Azul · Tamanho: M" a partir do JSON de atributos (sempre texto); sem atributos, o código da variação.</summary>
    public static string VariationLabel(string attributesJson, string externalId)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(attributesJson);
            var parts = doc.RootElement.EnumerateArray()
                .Select(a => (a.TryGetProperty("name", out var n) ? n.GetString() : null, a.TryGetProperty("value", out var v) ? v.GetString() : null))
                .Where(a => !string.IsNullOrEmpty(a.Item2)).Select(a => a.Item1 + ": " + a.Item2).ToList();
            return parts.Count == 0 ? externalId : string.Join(" · ", parts);
        }
        catch (System.Text.Json.JsonException)
        {
            return externalId;
        }
        catch (InvalidOperationException)
        {
            return externalId;
        }
    }

    /// <summary>As três regras, em ordem, para os alvos dados. Conflito numa regra não impede a seguinte; o motivo só fica quando nenhuma sugere.</summary>
    public async Task<List<SuggestionOutcome>> MatchAsync(IReadOnlyList<LinkTarget> targets, CancellationToken cancellationToken)
    {
        var result = new List<SuggestionOutcome>(targets.Count);
        var conflicts = new Dictionary<LinkTarget, string>();
        var pending = new List<LinkTarget>();

        var byCode = await catalog.ByCodesAsync(targets.Select(t => ListingLinkRules.ExactSku(t.Sku)).OfType<string>().ToList(), cancellationToken);
        foreach (var target in targets)
        {
            var sku = ListingLinkRules.ExactSku(target.Sku);
            if (sku is not null && byCode.TryGetValue(sku, out var found))
            {
                var active = found.Where(p => p.IsActive).ToList();
                if (active.Count == 1)
                {
                    result.Add(new SuggestionOutcome(target, active[0], ListingLinkSource.SkuMatch, null));
                    continue;
                }

                conflicts[target] = active.Count > 1 ? DuplicateCode : InactiveProduct;
            }

            pending.Add(target);
        }

        var byBarcode = new Dictionary<string, IReadOnlyList<LinkProduct>>(StringComparer.Ordinal);
        var rest = new List<LinkTarget>();
        foreach (var target in pending)
        {
            if (ListingLinkRules.ValidBarcode(target.Barcode) is { } gtin)
            {
                if (!byBarcode.TryGetValue(gtin, out var found))
                {
                    byBarcode[gtin] = found = await catalog.ByBarcodeAsync(gtin, cancellationToken);
                }

                if (found.Count == 1)
                {
                    result.Add(new SuggestionOutcome(target, found[0], ListingLinkSource.BarcodeMatch, null));
                    continue;
                }

                if (found.Count > 1)
                {
                    conflicts.TryAdd(target, DuplicateBarcode);
                }
            }

            rest.Add(target);
        }

        IReadOnlyDictionary<string, List<LinkProduct>>? near = null;
        foreach (var target in rest)
        {
            if (ListingLinkRules.NormalizeSku(target.Sku) is { } normalized)
            {
                near ??= await catalog.NormalizedCodesAsync(cancellationToken);
                if (near.TryGetValue(normalized, out var found))
                {
                    var distinct = found.GroupBy(p => p.ProductId).Select(g => g.First()).ToList();
                    if (distinct.Count == 1)
                    {
                        result.Add(new SuggestionOutcome(target, distinct[0], ListingLinkSource.SkuNormalized, null));
                        continue;
                    }

                    conflicts.TryAdd(target, DuplicateNear);
                }
            }

            result.Add(new SuggestionOutcome(target, null, null, conflicts.GetValueOrDefault(target)));
        }

        return result;
    }
}
