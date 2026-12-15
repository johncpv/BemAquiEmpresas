using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Price;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using BemAqui.Pricing.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>Um valor da grade como vai ao canal: o atributo do canal ligado e o valor dele (ou o problema, em PT-BR).</summary>
public sealed record VariationValueView(string Name, string Value, string? AttributeId, string? AttributeName, string? ValueId, string? ChannelValue, string? Problem);

/// <summary>
/// Uma variação da grade na ficha (MKT-06e CA 1 a 4): a variação do Catálogo, a linha gravada (se houver), se está marcada, os números de agora (preço da tabela
/// da conta em 2 casas, mínimo, estoque publicado), o motivo de não publicar e os valores ligados ao canal.
/// </summary>
public sealed record VariantView(
    GradeVariant Variant, ListingDraftVariation? Row, bool Selected, VariantFacts Facts, decimal? Price, int Quantity, string? Reason, IReadOnlyList<VariationValueView> Values,
    string Label)
{
    public IReadOnlyList<string> Problems => Values.Where(v => v.Problem is not null).Select(v => v.Problem!).ToList();

    /// <summary>A variação vai ao canal: marcada, sem motivo nem problema de ligação.</summary>
    public bool Publishable => Selected && Reason is null && Problems.Count == 0 && Price is > 0m && Quantity >= 1;
}

/// <summary>As variações de uma ficha de pai de grade: a grade, cada variação, a ligação dos atributos, o formato da conta, as regras do canal e as pendências.</summary>
public sealed record DraftVariationState(
    ProductGrade Grade, IReadOnlyList<VariantView> Variants, IReadOnlyDictionary<string, SpecFeature?> Links, bool CheckLinks, VariationShape? Shape,
    VariationPublishRules Rules, int? CategoryMax, int? MaxPictures, IReadOnlyList<DraftIssue> Issues)
{
    /// <summary>Os ids dos atributos do canal que a grade usa (saem da ficha técnica do pai: vão por variação).</summary>
    public IReadOnlySet<string> LinkedAttributeIds => Links.Values.Where(a => a is not null).Select(a => a!.Id).ToHashSet(StringComparer.Ordinal);
}

/// <summary>
/// Lê as variações das fichas de pai de grade (MKT-06e), só pelos contratos (ADR 0006): a grade pelo Catálogo, o preço pela tabela da conta, o mínimo pela
/// Precificação e o estoque publicado pelo disponível do local da conta menos a reserva. Nunca grava e nunca chama o canal: variação sem linha gravada vem
/// marcada quando pode publicar (CA 1), calculado na leitura.
/// </summary>
public sealed class ListingVariationReader(
    IMarketplacesDb db, ConnectorResolver connectors, ListingDraftProducts products, PublishedPriceCalculator prices, IPriceResolver resolver, IMinimumPrices minimums,
    PublishedStockCalculator stock)
{
    public async Task<IReadOnlyDictionary<Guid, DraftVariationState>> LoadAsync(
        ChannelAccount account, IReadOnlyCollection<ListingDraft> drafts, IReadOnlyDictionary<Guid, SpecCategory?> categories, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(categories);
        var result = new Dictionary<Guid, DraftVariationState>();
        var graded = drafts.Where(d => d.HasGrade).ToArray();
        if (graded.Length == 0)
        {
            return result;
        }

        var grades = await products.GradesAsync(graded.Select(d => d.ProductId).Distinct().ToArray(), cancellationToken);
        var variants = grades.Values.SelectMany(g => g.Variants.Take(ListingVariationRules.MaxVariants)).ToList();
        var variantIds = variants.Select(v => v.Product.ProductId).Distinct().ToArray();
        var draftIds = graded.Select(d => d.Id).ToArray();
        var rows = (await db.ListingDraftVariations.AsNoTracking().Where(v => draftIds.Contains(v.DraftId)).ToListAsync(cancellationToken))
            .GroupBy(v => v.DraftId).ToDictionary(g => g.Key, g => g.ToDictionary(v => v.ProductId));
        var categoryIds = graded.Where(d => d.CategoryId is not null).Select(d => d.CategoryId!).Distinct(StringComparer.Ordinal).ToArray();
        var accountId = account.Id;
        var memory = (await db.VariationMemories.AsNoTracking().Where(m => m.AccountId == accountId && categoryIds.Contains(m.CategoryId)).ToListAsync(cancellationToken))
            .GroupBy(m => m.CategoryId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToDictionary(m => m.GradeName, m => m.AttributeId, StringComparer.Ordinal),
                StringComparer.Ordinal);

        var facts = await FactsAsync(account, variants, cancellationToken);
        var shape = account.ReadPublishProfile()?.VariationShape;
        var rules = connectors.VariationRulesOf(account.Channel);
        var usesCategories = connectors.SpecRulesOf(account.Channel).UsesCategories;
        foreach (var draft in graded)
        {
            if (!grades.TryGetValue(draft.ProductId, out var grade))
            {
                continue;
            }

            var category = categories.GetValueOrDefault(draft.Id);
            var checkLinks = usesCategories && category is { DetailLoaded: true };
            var remembered = draft.CategoryId is { } c ? memory.GetValueOrDefault(c) ?? new Dictionary<string, string>() : new Dictionary<string, string>();
            var names = grade.AttributeNames.Take(ListingVariationRules.MaxGradeNames).ToList();
            var links = checkLinks ? ListingVariationRules.LinkAttributes(names, category!.Attributes, remembered)
                : names.ToDictionary(n => n, _ => (SpecFeature?)null, StringComparer.Ordinal);
            var own = rows.GetValueOrDefault(draft.Id) ?? [];
            var views = new List<VariantView>();
            foreach (var variant in grade.Variants.Take(ListingVariationRules.MaxVariants))
            {
                var row = own.GetValueOrDefault(variant.Product.ProductId);
                var fact = facts.GetValueOrDefault(variant.Product.ProductId) ?? new VariantFacts(false, null, null, null);
                var reason = ListingVariationRules.Unpublishable(fact);
                var selected = row?.Selected ?? reason is null;
                if (row is null && draft.Status is not (ListingDraftStatus.Draft or ListingDraftStatus.Ready))
                {
                    selected = false; // variação nova num anúncio já publicado: só é acrescentada pela 06f (CA 10)
                }

                var choices = row?.ReadChoices() ?? [];
                var values = variant.Values.Select(v =>
                {
                    var attribute = links.GetValueOrDefault(v.Name);
                    if (!checkLinks)
                    {
                        return new VariationValueView(v.Name, v.Value, null, null, null, ListingDraftText.Line(v.Value, ListingVariationRules.ValueMax), null);
                    }

                    if (attribute is null)
                    {
                        return new VariationValueView(v.Name, v.Value, null, null, null, null, null); // a pendência é do atributo, uma vez só
                    }

                    var choice = choices.FirstOrDefault(x => string.Equals(x.Name, v.Name, StringComparison.Ordinal) && string.Equals(x.Value, v.Value, StringComparison.Ordinal));
                    var (valueId, value, problem) = ListingVariationRules.MatchValue(v.Value, attribute, choice, attribute.MaxLength ?? ListingVariationRules.ValueMax);
                    return new VariationValueView(v.Name, v.Value, attribute.Id, attribute.Name, valueId, value, problem);
                }).ToList();
                decimal? price = fact.Price is { } p && p > 0m && p <= PublishedPriceMath.ChannelPriceMax ? PublishedPriceMath.Target(p, 1) : null;
                var quantity = fact.PublishedStock is { } s && s > 0m ? (int)Math.Min(Math.Floor(s), ListingPublishPlanner.MaxQuantity) : 0;
                views.Add(new VariantView(variant, row, selected, fact, price, quantity, reason, values, ListingVariationRules.Label(variant.Values.Select(v => v.Value))));
            }

            var unlinked = checkLinks ? links.Where(l => l.Value is null).Select(l => l.Key).ToList() : [];
            var activeCount = views.Count(v => v.Facts.Active);
            var issueFacts = new VariationIssueFacts(shape, rules, category?.MaxVariations, checkLinks, unlinked,
                views.Select(v => new VariationLine(v.Label, v.Selected, v.Reason, v.Problems, v.Price, ListingDraftText.Line(v.Variant.Code, ListingDraftLimits.SkuMax))).ToList(), activeCount);
            var maxPictures = category?.MaxPicturesPerVariation is > 0 ? category.MaxPicturesPerVariation : rules.MaxPicturesPerVariation;
            result[draft.Id] = new DraftVariationState(grade, views, links, checkLinks, shape, rules, category?.MaxVariations, maxPictures,
                ListingVariationRules.Issues(issueFacts));
        }

        return result;
    }

    private async Task<Dictionary<Guid, VariantFacts>> FactsAsync(ChannelAccount account, List<GradeVariant> variants, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, VariantFacts>();
        if (variants.Count == 0)
        {
            return result;
        }

        var ids = variants.Select(v => v.Product.ProductId).Distinct().ToArray();
        var listAvailable = await prices.IsListAvailableAsync(account.PriceListId, cancellationToken);
        var resolved = listAvailable
            ? await resolver.ResolveAsync(ids, new PriceContext(SalesChannel.Marketplace, StoreId: account.StoreId, ChannelPriceListId: account.PriceListId), cancellationToken)
            : new Dictionary<Guid, ResolvedPrice>();
        var itemIds = variants.Select(v => v.Product.ItemId).Distinct().ToArray();
        var floor = await minimums.ForItemsAsync(itemIds, cancellationToken);
        var figures = account.StockLocationId is { } location ? await stock.FiguresAsync(ids, location, cancellationToken) : new Dictionary<Guid, StockFigures>();
        var accountId = account.Id;
        var overrides = await db.SafetyStockOverrides.AsNoTracking().Where(o => o.AccountId == accountId && ids.Contains(o.ProductId))
            .ToDictionaryAsync(o => o.ProductId, o => o.Units, cancellationToken);
        foreach (var variant in variants)
        {
            var id = variant.Product.ProductId;
            decimal? published = figures.TryGetValue(id, out var figure) && figure.Active
                ? PublishedStockMath.Target(figure.Available, overrides.TryGetValue(id, out var units) ? units : account.SafetyStockUnits, 1)
                : account.StockLocationId is null ? null : 0m;
            result[id] = new VariantFacts(variant.Product.IsActive, resolved.GetValueOrDefault(id)?.Price,
                floor.TryGetValue(variant.Product.ItemId, out var min) ? min : null, published);
        }

        return result;
    }
}
