using System.Text.Json;
using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// Tudo o que a ficha técnica de uma ficha precisa (MKT-06b), montado de uma vez: as regras do conector, a categoria em cache, o produto, a ficha técnica
/// montada, as leituras por conta do canal ainda válidas (sugestões, tipos de anúncio, conferência), a impressão digital do conteúdo e as pendências.
/// </summary>
public sealed record DraftSpecState(
    ListingSpecRules Rules, SpecCategory? Category, SpecSheet? Sheet, SellableProduct? Product, IReadOnlyList<SpecSuggestion> Suggestions, bool SuggestionsCurrent,
    IReadOnlyList<SpecListingType>? ListingTypes, IReadOnlyList<SpecCheckCause> Causes, DateTimeOffset? CheckedAt, string Fingerprint, IReadOnlyList<DraftIssue> Issues)
{
    public static DraftSpecState Empty(ListingSpecRules rules) => new(rules, null, null, null, [], false, null, [], null, string.Empty, []);
}

/// <summary>
/// Leitura da ficha técnica (MKT-06b) só pelos contratos: o produto pelo Catálogo, a categoria pelo cache da plataforma (<see cref="IChannelCategoryCatalog"/>,
/// só leitura) e as regras pelo conector. Nunca chama o canal e nunca grava no banco da empresa. A categoria ausente ou com mais de 7 dias é pedida ao job de
/// plataforma (um pedido por canal e categoria, coalescido entre empresas, CA 2).
/// </summary>
public sealed class ListingSpecReader(
    IMarketplacesDb db, ConnectorResolver connectors, ListingDraftProducts sellable, IChannelCategoryCatalog categories, BemAqui.BuildingBlocks.Tenancy.ITenantContext tenant,
    TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public ListingSpecRules RulesOf(ChannelAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return connectors.SpecRulesOf(account.Channel);
    }

    public async Task<DraftSpecState> LoadAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken = default) =>
        (await LoadAsync(account, [draft], cancellationToken))[draft.Id];

    public async Task<IReadOnlyDictionary<Guid, DraftSpecState>> LoadAsync(ChannelAccount account, IReadOnlyCollection<ListingDraft> drafts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(drafts);
        var rules = connectors.SpecRulesOf(account.Channel);
        if (!rules.UsesCategories || drafts.Count == 0)
        {
            return drafts.ToDictionary(d => d.Id, _ => DraftSpecState.Empty(rules));
        }

        var draftIds = drafts.Select(d => d.Id).ToArray();
        var products = (await sellable.FindManyAsync(drafts.Select(d => d.ProductId).Distinct().ToArray(), cancellationToken)).ToDictionary(p => p.ProductId);
        var categoryIds = drafts.Where(d => d.CategoryId is not null).Select(d => d.CategoryId!).Distinct(StringComparer.Ordinal).ToArray();
        var details = await CategoriesAsync(account, categoryIds, cancellationToken);
        var stored = (await db.ListingDraftAttributes.AsNoTracking().Where(a => draftIds.Contains(a.DraftId)).ToListAsync(cancellationToken))
            .GroupBy(a => a.DraftId).ToDictionary(g => g.Key, g => g.Select(a => a.ToStored()).ToList());
        var reads = (await db.ListingDraftChannelReads.AsNoTracking().Where(r => draftIds.Contains(r.DraftId)).ToListAsync(cancellationToken))
            .GroupBy(r => r.DraftId).ToDictionary(g => g.Key, g => g.ToList());
        var assignsTitle = account.ReadPublishProfile()?.ChannelAssignsTitle == true;
        var channelName = connectors.NameOf(account.Channel);
        var varying = await VaryingAsync(account, drafts, details, cancellationToken);

        var result = new Dictionary<Guid, DraftSpecState>();
        foreach (var draft in drafts)
        {
            var product = products.GetValueOrDefault(draft.ProductId);
            var category = draft.CategoryId is { } id ? details.GetValueOrDefault(id) : null;
            // MKT-06e CA 4: o atributo que a grade usa vai por variação, nunca na ficha técnica do pai (a categoria inteira fica no estado, para a ligação).
            var sheetCategory = category is not null && varying.TryGetValue(draft.Id, out var linked) && linked.Count > 0
                ? category with { Attributes = category.Attributes.Where(a => !linked.Contains(a.Id)).ToList() }
                : category;
            var sheet = sheetCategory is { DetailLoaded: true } ? ListingSpecSheet.Build(sheetCategory, rules, ProductFacts(draft, product), stored.GetValueOrDefault(draft.Id) ?? []) : null;
            var fingerprint = Fingerprint(draft, sheet);
            var own = reads.GetValueOrDefault(draft.Id) ?? [];
            var suggestionsRead = own.FirstOrDefault(r => r.Kind == ListingDraftReadKind.Suggestions);
            var suggestionsCurrent = suggestionsRead is not null && suggestionsRead.InputKey == SuggestionKey(draft);
            var typesRead = own.FirstOrDefault(r => r.Kind == ListingDraftReadKind.ListingTypes && r.InputKey == draft.CategoryId);
            var checkRead = own.FirstOrDefault(r => r.Kind == ListingDraftReadKind.Check && r.InputKey == fingerprint);
            var types = typesRead is null ? null : Parse<SpecListingType>(typesRead.Data, ListingSpecLimits.MaxListingTypes);
            var causes = checkRead is null ? [] : Parse<SpecCheckCause>(checkRead.Data, ListingSpecLimits.MaxCauses);
            var facts = new SpecIssueFacts(rules, channelName, draft.CategoryId, sheetCategory, sheet, draft.Title, assignsTitle, draft.ListingType, types, draft.Condition,
                draft.WarrantyMonths, draft.ManufacturingDays, causes) { ChannelChecked = checkRead is not null };
            result[draft.Id] = new DraftSpecState(rules, category, sheet, product,
                suggestionsRead is null ? [] : Parse<SpecSuggestion>(suggestionsRead.Data, ListingSpecLimits.MaxSuggestions), suggestionsCurrent, types, causes,
                checkRead?.ReadAt, fingerprint, ListingSpecIssues.Compute(facts));
        }

        return result;
    }

    /// <summary>
    /// As categorias do cache, já no tipo do núcleo. A ausente ou com mais de 7 dias é pedida ao job de plataforma (coalescido; o que houver é devolvido como está,
    /// com "atualizado em"). Revisão M1 e B3: só pede com a conta Conectada e o canal liberado, e só id que o cache já conhece (o resto é ignorado); a idade é a
    /// da última leitura (<c>DetailAt</c>), não a da última mudança.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, SpecCategory>> CategoriesAsync(ChannelAccount account, IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        var channel = account.Channel;
        var wanted = ids.Where(ChannelValues.IsExternalId).Distinct(StringComparer.Ordinal).ToArray();
        if (wanted.Length == 0)
        {
            return new Dictionary<string, SpecCategory>();
        }

        var found = await categories.DetailsAsync(channel, wanted, cancellationToken);
        var now = clock.GetUtcNow();
        if (account.Status == ChannelAccountStatus.Connected && connectors.IsChannelReleased(channel))
        {
            foreach (var id in wanted.Where(i => found.TryGetValue(i, out var d) && (d.DetailAt is null || now - d.DetailAt.Value > ListingSpecLimits.CacheMaxAge)))
            {
                await categories.RequestAsync(channel, id, tenant.Tenant?.Id, fromChannel: false, now, cancellationToken);
            }
        }

        return found.ToDictionary(p => p.Key, p => ToSpec(p.Value), StringComparer.Ordinal);
    }

    /// <summary>
    /// MKT-06e: os atributos do canal que a grade de cada ficha de pai de grade usa (memória da conta por categoria, depois o nome normalizado), para tirá-los
    /// da ficha técnica do pai. Os mesmos que o <see cref="ListingVariationReader"/> liga.
    /// </summary>
    private async Task<Dictionary<Guid, IReadOnlySet<string>>> VaryingAsync(
        ChannelAccount account, IReadOnlyCollection<ListingDraft> drafts, IReadOnlyDictionary<string, SpecCategory> details, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, IReadOnlySet<string>>();
        var graded = drafts.Where(d => d.HasGrade && d.CategoryId is not null && details.ContainsKey(d.CategoryId)).ToArray();
        if (graded.Length == 0)
        {
            return result;
        }

        var grades = await sellable.GradesAsync(graded.Select(d => d.ProductId).Distinct().ToArray(), cancellationToken);
        var categoryIds = graded.Select(d => d.CategoryId!).Distinct(StringComparer.Ordinal).ToArray();
        var accountId = account.Id;
        var memory = (await db.VariationMemories.AsNoTracking().Where(m => m.AccountId == accountId && categoryIds.Contains(m.CategoryId)).ToListAsync(cancellationToken))
            .GroupBy(m => m.CategoryId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToDictionary(m => m.GradeName, m => m.AttributeId, StringComparer.Ordinal),
                StringComparer.Ordinal);
        foreach (var draft in graded)
        {
            if (grades.TryGetValue(draft.ProductId, out var grade))
            {
                var links = ListingVariationRules.LinkAttributes(grade.AttributeNames.Take(ListingVariationRules.MaxGradeNames).ToList(), details[draft.CategoryId!].Attributes,
                    memory.GetValueOrDefault(draft.CategoryId!) ?? new Dictionary<string, string>());
                result[draft.Id] = links.Values.Where(a => a is not null).Select(a => a!.Id).ToHashSet(StringComparer.Ordinal);
            }
        }

        return result;
    }

    /// <summary>O produto como a ficha técnica usa (CA 8): marca ("Sem marca" fica vazio), código de barras, SKU da ficha, embalagem, condição, garantia e prazo.</summary>
    public static SpecProduct ProductFacts(ListingDraft draft, SellableProduct? product)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var package = product?.Package;
        return new SpecProduct(product?.BrandNone == true ? null : product?.Brand, product?.Gtin, string.IsNullOrEmpty(draft.Sku) ? null : draft.Sku, package?.WeightG,
            package?.HeightCm, package?.WidthCm, package?.LengthCm, draft.Condition, draft.WarrantyMonths, draft.ManufacturingDays);
    }

    /// <summary>Para que título valem as sugestões do canal (mudou o título, pede de novo).</summary>
    public static string SuggestionKey(ListingDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SpecConversions.Fingerprint("t|" + (draft.Title ?? draft.GroupName ?? string.Empty));
    }

    /// <summary>
    /// Impressão digital do conteúdo que vai ao canal (CA 12): categoria, tipo, condição, garantia, prazo, título e cada valor da ficha técnica. A conferência com o
    /// canal só vale para o conteúdo conferido; mudou, ela não conta mais.
    /// </summary>
    public static string Fingerprint(ListingDraft draft, SpecSheet? sheet)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var parts = new List<string>
        {
            draft.CategoryId ?? "-", draft.ListingType ?? "-", draft.Condition.ToString(), draft.WarrantyMonths?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-",
            draft.ManufacturingDays?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-", draft.Title ?? "-", draft.GroupName ?? "-",
        };
        if (sheet is not null)
        {
            parts.AddRange(sheet.Fields.Where(f => !f.Locked).OrderBy(f => f.Attribute.Id, StringComparer.Ordinal)
                .Select(f => f.Attribute.Id + "=" + (f.ValueId ?? string.Empty) + "|" + (f.Value ?? string.Empty) + "|" + (f.Unit ?? string.Empty)));
        }

        return SpecConversions.Fingerprint(string.Join('\n', parts));
    }

    /// <summary>Os atributos que vão ao canal (os preenchidos e não travados), no tipo neutro do contrato do conector.</summary>
    public static IReadOnlyList<ListingDraftFeature> Features(SpecSheet? sheet) =>
        sheet is null ? []
            : sheet.Fields.Where(f => f.Filled).Select(f => new ListingDraftFeature(f.Attribute.Id, f.ValueId,
                f.Unit is null ? f.Value : f.Value + " " + f.Unit)).ToList();

    public static string Serialize<T>(IEnumerable<T> items) => JsonSerializer.Serialize(items, Json);

    public static IReadOnlyList<T> Parse<T>(string? data, int max)
    {
        if (string.IsNullOrWhiteSpace(data) || data.Length > ListingDraftChannelRead.DataMax)
        {
            return [];
        }

        try
        {
            return (JsonSerializer.Deserialize<List<T>>(data, Json) ?? []).Where(i => i is not null).Take(max).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static SpecCategory ToSpec(ChannelCategoryDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var node = detail.Node;
        var state = Enum.TryParse<ChannelCategoryState>(node.State, false, out var s) ? s : ChannelCategoryState.Disabled;
        var conditions = detail.Conditions.Select(c => Enum.TryParse<ListingCondition>(c, false, out var v) ? (ListingCondition?)v : null).Where(c => c is not null)
            .Select(c => c!.Value).ToList();
        var attributes = detail.Attributes.Select(a => new SpecFeature(a.Id, a.Name,
            Enum.TryParse<ChannelAttributeType>(a.ValueType, false, out var t) ? t : ChannelAttributeType.Text, a.Units, a.MaxLength,
            a.Tags.Where(ChannelAttributeTags.IsKnown).ToList(), a.Values.Select(v => new SpecValue(v.Id, v.Name)).ToList())).ToList();
        return new SpecCategory(node.Id, node.Name, node.Path, node.IsLeaf, node.ListingAllowed, node.CatalogOnly, state, node.MigratedTo, detail.MaxTitleLength, conditions,
            node.DetailLoaded, node.DetailAt ?? node.ListedAt, attributes)
        {
            MaxPictures = detail.MaxPictures is > 0 ? detail.MaxPictures : null,
            MaxVariations = detail.MaxVariations is > 0 ? detail.MaxVariations : null,
            MaxPicturesPerVariation = detail.MaxPicturesPerVariation is > 0 ? detail.MaxPicturesPerVariation : null,
        };
    }
}
