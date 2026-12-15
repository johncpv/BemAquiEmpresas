using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Leitura e preparo da publicação no Mercado Livre (MKT-06h1), puro: as regras da ficha técnica e das fotos que o conector declara (com os números da tabela de
/// limites), as formas dos ids, a tradução das respostas de categoria, atributos, condições de venda, preditor, tipos de anúncio, perfil da conta, conferência
/// dos obrigatórios condicionais e envio de foto. Toda resposta é entrada não confiável: campo ausente ou de tipo errado recusa a resposta inteira; id fora da
/// forma vira id vazio (o núcleo descarta e conta: o registro); todo texto sai limpo e cortado (nome 120, valor 255, mensagem 500), sem HTML nem link; nenhuma
/// URL do canal sai daqui. Campos e caminhos lidos na documentação pública (08-achados), a confirmar na MKT-06z com usuário de teste.
/// </summary>
public static partial class MercadoLivrePublish
{
    /// <summary>Forma do id de categoria do Brasil (CA 3).</summary>
    [GeneratedRegex("^MLB[0-9]{1,12}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CategoryIdPattern();

    /// <summary>Forma do id de atributo e de condição de venda (CA 3).</summary>
    [GeneratedRegex("^[A-Z0-9_]{1,40}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex AttributeIdPattern();

    /// <summary>Forma do id do valor de um atributo (números no canal).</summary>
    [GeneratedRegex("^[0-9]{1,20}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ValueIdPattern();

    /// <summary>Forma do id da foto devolvido pelo envio direto (ex.: <c>123456-MLB12345678901_122026</c>); a confirmar na MKT-06z.</summary>
    [GeneratedRegex("^[0-9]{1,15}-[A-Z]{3}[0-9]{1,20}(_[0-9]{1,10})?$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PictureIdPattern();

    /// <summary>Forma do id do tipo de anúncio (<c>gold_special</c>, <c>gold_pro</c>, <c>free</c>).</summary>
    [GeneratedRegex("^[a-z_]{1,30}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ListingTypePattern();

    public static bool IsCategoryId(string? value) => value is not null && CategoryIdPattern().IsMatch(value);

    public static bool IsAttributeId(string? value) => value is not null && AttributeIdPattern().IsMatch(value);

    public static bool IsPictureId(string? value) => value is { Length: <= 40 } && PictureIdPattern().IsMatch(value) && ChannelValues.IsExternalId(value);

    // ---- atributos neutros (CA 7)

    public const string SkuAttribute = "SELLER_SKU";
    public const string GtinAttribute = "GTIN";
    public const string BrandAttribute = "BRAND";
    public const string ModelAttribute = "MODEL";
    public const string WeightAttribute = "SELLER_PACKAGE_WEIGHT";
    public const string HeightAttribute = "SELLER_PACKAGE_HEIGHT";
    public const string WidthAttribute = "SELLER_PACKAGE_WIDTH";
    public const string LengthAttribute = "SELLER_PACKAGE_LENGTH";
    public const string ConditionAttribute = "ITEM_CONDITION";
    public const string WarrantyTypeTerm = "WARRANTY_TYPE";
    public const string WarrantyTimeTerm = "WARRANTY_TIME";
    public const string ManufacturingTerm = "MANUFACTURING_TIME";

    /// <summary>Unidades do canal nas condições de venda (a confirmar na MKT-06z: a página não traz a lista).</summary>
    public const string MonthsUnit = "meses";
    public const string DaysUnit = "dias";

    /// <summary>As condições de venda que a ficha usa (garantia e prazo); o resto da lista de <c>/sale_terms</c> fica fora.</summary>
    public static IReadOnlyList<string> SaleTerms { get; } = [WarrantyTypeTerm, WarrantyTimeTerm, ManufacturingTerm];

    /// <summary>As medidas da embalagem vão como texto numérico sem unidade (cm e gramas inteiros), mesmo que a categoria as descreva com unidade (08 §3).</summary>
    public static IReadOnlyList<string> PackageAttributes { get; } = [WeightAttribute, HeightAttribute, WidthAttribute, LengthAttribute];

    /// <summary>Atributos que identificam o produto: nunca vêm "Lembrados" de outra ficha (MKT-06b CA 10).</summary>
    public static IReadOnlyList<string> IdentifierAttributes { get; } = [SkuAttribute, GtinAttribute, ModelAttribute, "MPN", "ALPHANUMERIC_MODEL"];

    /// <summary>
    /// Os ids dos valores do atributo <c>ITEM_CONDITION</c> (novo, usado, recondicionado). A confirmar na MKT-06z; se a categoria tiver outros, o núcleo não
    /// preenche "Do produto" e a pessoa escolhe na lista (nunca um valor que a categoria não tem).
    /// </summary>
    public static IReadOnlyDictionary<ListingCondition, string> ConditionValueIds { get; } = new Dictionary<ListingCondition, string>
    {
        [ListingCondition.New] = "2230284",
        [ListingCondition.Used] = "2230581",
        [ListingCondition.Refurbished] = "2230582",
    };

    /// <summary>
    /// O mapa e as regras da ficha técnica (MKT-06b CA 8, 11 e 15; MKT-06h1 CA 7): SKU no <c>SELLER_SKU</c> (nunca <c>seller_custom_field</c>), código de barras
    /// no <c>GTIN</c>, marca no <c>BRAND</c>, embalagem nos <c>SELLER_PACKAGE_*</c> (gramas inteiros e cm, exigidas pelo envio do canal mesmo sem a etiqueta),
    /// condição no <c>ITEM_CONDITION</c>, garantia no <c>WARRANTY_TIME</c> (meses) e prazo no <c>MANUFACTURING_TIME</c> (dias, sempre enviado). Três sugestões,
    /// recondicionado com 90 dias de garantia, prazo de 0 a 60, valor até 255; tipo de anúncio obrigatório; obrigatórios condicionais conferidos no canal.
    /// </summary>
    public static ListingSpecRules Rules { get; } = new(
        true,
        [
            new NeutralFieldMapping(NeutralField.Brand, BrandAttribute),
            new NeutralFieldMapping(NeutralField.Barcode, GtinAttribute),
            new NeutralFieldMapping(NeutralField.Sku, SkuAttribute),
            new NeutralFieldMapping(NeutralField.WeightG, WeightAttribute, SpecUnit.Grams, RequiredForShipping: true),
            new NeutralFieldMapping(NeutralField.HeightCm, HeightAttribute, SpecUnit.Centimeters, RequiredForShipping: true),
            new NeutralFieldMapping(NeutralField.WidthCm, WidthAttribute, SpecUnit.Centimeters, RequiredForShipping: true),
            new NeutralFieldMapping(NeutralField.LengthCm, LengthAttribute, SpecUnit.Centimeters, RequiredForShipping: true),
            new NeutralFieldMapping(NeutralField.Condition, ConditionAttribute),
            new NeutralFieldMapping(NeutralField.WarrantyMonths, WarrantyTimeTerm, SpecUnit.Months, MonthsUnit),
            new NeutralFieldMapping(NeutralField.ManufacturingDays, ManufacturingTerm, SpecUnit.Days, DaysUnit, RequiredForShipping: true),
        ],
        MercadoLivreLimits.PredictSuggestions,
        MercadoLivreLimits.RefurbishedMinWarrantyDays,
        MercadoLivreLimits.ManufacturingDaysMax,
        null,
        MercadoLivreLimits.AttributeValueMax,
        ConditionValueIds,
        true)
    {
        ConditionalNeedsChannelCheck = true,
    };

    /// <summary>As regras de fotos e descrição (MKT-06c CA 2 e 8; MKT-06h1 CA 1): JPEG e PNG até 10 MB, menor lado de 500 px, foto exigida no Clássico, descrição em texto simples e "estoque" proibido no título.</summary>
    public static ListingMediaRules MediaRules { get; } = new(
        0,
        MercadoLivreLimits.DefaultMaxPictures,
        MercadoLivreLimits.PictureMinSidePx,
        MercadoLivreLimits.PictureMaxBytes,
        MercadoLivreLimits.PictureContentTypes,
        MercadoLivreLimits.ListingTypesRequiringPicture,
        MercadoLivreLimits.DescriptionMax,
        false,
        MercadoLivreLimits.TitleForbiddenTerms);

    // ---- tipos de anúncio (CA 6)

    /// <summary>Nome de tela dos tipos de anúncio (o do canal nunca é mostrado): Clássico, Premium e Grátis. Tipo fora da lista não é oferecido.</summary>
    public static IReadOnlyDictionary<string, string> ListingTypeNames { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["gold_special"] = "Clássico",
        ["gold_pro"] = "Premium",
        ["free"] = "Grátis",
    };

    // ---- leituras

    /// <summary>Nó da árvore com id fora da forma: id vazio (o núcleo descarta e conta).</summary>
    private static ChannelCategoryNodeData Node(JsonElement element, bool? isLeaf)
    {
        var id = Text(element, "id");
        var name = ChannelText.Clean(Text(element, "name"), ListingSpecLimits.NameMax) ?? string.Empty;
        return new ChannelCategoryNodeData(IsCategoryId(id) ? id! : string.Empty, name, isLeaf);
    }

    /// <summary>A raiz da árvore (<c>GET /sites/MLB/categories</c>): lista de <c>{ id, name }</c>. Fora de lista: nulo.</summary>
    public static IReadOnlyList<ChannelCategoryNodeData>? ReadRoots(JsonElement root) =>
        root.ValueKind != JsonValueKind.Array ? null
            : root.EnumerateArray().Take(MercadoLivreLimits.MaxTreeNodes).Select(e => e.ValueKind == JsonValueKind.Object ? Node(e, null) : new ChannelCategoryNodeData(string.Empty, string.Empty, null))
                .ToList();

    /// <summary>
    /// A categoria (<c>GET /categories/{id}</c>, CA 3): <c>id</c> igual ao pedido, <c>name</c>, <c>path_from_root</c>, <c>children_categories</c> e
    /// <c>settings</c> (<c>listing_allowed</c>, <c>status</c>, <c>max_title_length</c>, <c>max_pictures_per_item</c>, <c>max_pictures_per_item_var</c>,
    /// <c>max_variations_allowed</c>, <c>item_conditions</c>). Publicação permitida = <c>listing_allowed</c> e <c>status = enabled</c>; só de catálogo pelas
    /// etiquetas <c>catalog_only_restricted</c> e <c>opt_obey</c> (nas etiquetas da categoria ou dos ajustes). A migração não é documentada: nula até a MKT-06z.
    /// </summary>
    public static ChannelCategoryData? ReadCategory(JsonElement root, string categoryId)
    {
        if (root.ValueKind != JsonValueKind.Object || Text(root, "id") is not { } id || !string.Equals(id, categoryId, StringComparison.Ordinal)
            || !root.TryGetProperty("settings", out var settings) || settings.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var name = ChannelText.Clean(Text(root, "name"), ListingSpecLimits.NameMax) ?? categoryId;
        var path = Array(root, "path_from_root").Take(MercadoLivreLimits.MaxTreeNodes).Where(e => e.ValueKind == JsonValueKind.Object).Select(e => Node(e, false)).ToList();
        var children = Array(root, "children_categories").Take(MercadoLivreLimits.MaxTreeNodes)
            .Select(e => e.ValueKind == JsonValueKind.Object ? Node(e, null) : new ChannelCategoryNodeData(string.Empty, string.Empty, null)).ToList();
        var enabled = string.Equals(Text(settings, "status"), "enabled", StringComparison.Ordinal);
        var allowed = Bool(settings, "listing_allowed") == true && enabled;
        var tags = Strings(root, "tags").Concat(Strings(settings, "tags")).ToHashSet(StringComparer.Ordinal);
        var catalogOnly = tags.Contains("catalog_only_restricted") || tags.Contains("opt_obey");
        var conditions = Strings(settings, "item_conditions").Select(c => c switch
        {
            "new" => (ListingCondition?)ListingCondition.New,
            "used" => ListingCondition.Used,
            "refurbished" => ListingCondition.Refurbished,
            _ => null,
        }).OfType<ListingCondition>().Distinct().ToList();
        return new ChannelCategoryData(id, name, path, children, allowed, catalogOnly, enabled, null, Positive(settings, "max_title_length"), Positive(settings, "max_pictures_per_item"),
            Positive(settings, "max_pictures_per_item_var"), Positive(settings, "max_variations_allowed"), conditions, MercadoLivreLimits.BrazilSite);
    }

    /// <summary>
    /// Atributos (<c>GET /categories/{id}/attributes</c>) ou condições de venda (<c>/sale_terms</c>), CA 3: lista de <c>{ id, name, value_type, tags,
    /// value_max_length, values, allowed_units }</c>. <c>read_only</c> sai (não se envia); <c>hidden</c> e <c>inferred</c> ficam marcados; as etiquetas viram a lista
    /// fechada do núcleo; id fora da forma ou tipo desconhecido vira id vazio (descartado e contado). <paramref name="only"/>: só estes ids (as condições de venda).
    /// </summary>
    public static IReadOnlyList<ChannelAttributeData>? ReadAttributes(JsonElement root, IReadOnlyCollection<string>? only = null)
    {
        if (root.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var list = new List<ChannelAttributeData>();
        foreach (var element in root.EnumerateArray().Take(MercadoLivreLimits.MaxAttributesRead))
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                list.Add(Discarded);
                continue;
            }

            var id = Text(element, "id");
            if (only is not null && (id is null || !only.Contains(id)))
            {
                continue;
            }

            var tags = Tags(element);
            if (tags.Contains("read_only"))
            {
                continue;
            }

            var type = Text(element, "value_type") switch
            {
                "string" => (ChannelAttributeType?)ChannelAttributeType.Text,
                "number" => ChannelAttributeType.Number,
                "number_unit" => ChannelAttributeType.NumberUnit,
                "list" => ChannelAttributeType.List,
                "boolean" => ChannelAttributeType.Boolean,
                _ => null,
            };
            var name = ChannelText.Clean(Text(element, "name"), ListingSpecLimits.NameMax);
            if (!IsAttributeId(id) || type is null || name is null)
            {
                list.Add(Discarded);
                continue;
            }

            var units = Array(element, "allowed_units").Take(ListingSpecLimits.MaxUnits).Select(u => ChannelText.Clean(Text(u, "id"), ListingSpecLimits.UnitMax))
                .OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            if (PackageAttributes.Contains(id!))
            {
                // 08 §3: as medidas da embalagem vão como texto numérico sem unidade (cm e gramas inteiros).
                type = ChannelAttributeType.Number;
                units = [];
            }

            var values = Array(element, "values").Take(ListingSpecLimits.MaxValues + 1).Select(v =>
            {
                var valueId = v.ValueKind == JsonValueKind.Object && v.TryGetProperty("id", out var raw)
                    ? raw.ValueKind == JsonValueKind.String ? raw.GetString() : raw.ValueKind == JsonValueKind.Number ? raw.GetRawText() : null
                    : null;
                return new ChannelAttributeValueData(valueId is not null && ValueIdPattern().IsMatch(valueId) ? valueId : string.Empty,
                    ChannelText.Clean(Text(v, "name"), ListingSpecLimits.ValueMax) ?? string.Empty);
            }).ToList();
            var neutral = new List<string>();
            foreach (var (channelTag, coreTag) in TagMap)
            {
                if (tags.Contains(channelTag))
                {
                    neutral.Add(coreTag);
                }
            }

            if (IdentifierAttributes.Contains(id!))
            {
                neutral.Add(ChannelAttributeTags.Identifier);
            }

            list.Add(new ChannelAttributeData(id!, name, type.Value, units, Positive(element, "value_max_length") is { } max && max <= ListingSpecLimits.ValueMax ? max : null,
                neutral, values));
        }

        return list;
    }

    /// <summary>As etiquetas do canal que o núcleo entende (lista fechada); as outras são descartadas.</summary>
    private static readonly (string Channel, string Core)[] TagMap =
    [
        ("required", ChannelAttributeTags.Required),
        ("new_required", ChannelAttributeTags.NewRequired),
        ("conditional_required", ChannelAttributeTags.ConditionalRequired),
        ("allow_variations", ChannelAttributeTags.AllowVariations),
        ("variation_attribute", ChannelAttributeTags.VariationAttribute),
        ("hidden", ChannelAttributeTags.Hidden),
        ("inferred", ChannelAttributeTags.Inferred),
    ];

    /// <summary>Item fora da forma: id vazio, que o núcleo descarta e conta.</summary>
    private static readonly ChannelAttributeData Discarded = new(string.Empty, string.Empty, ChannelAttributeType.Text, [], null, [], []);

    /// <summary>
    /// O preditor (<c>GET /sites/MLB/domain_discovery/search</c>, CA 4): lista de <c>{ domain_id, domain_name, category_id, category_name }</c>. Devolve a categoria
    /// e o nome; o caminho completo vem do cache (o núcleo pede a categoria ao job de plataforma), nunca da resposta da conta.
    /// </summary>
    public static IReadOnlyList<CategoryPredictionData>? ReadPredictions(JsonElement root, int limit) =>
        root.ValueKind != JsonValueKind.Array ? null
            : root.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object)
                .Select(e => (Id: Text(e, "category_id"), Name: ChannelText.Clean(Text(e, "category_name"), ListingSpecLimits.NameMax)))
                .Where(p => IsCategoryId(p.Id) && p.Name is not null).DistinctBy(p => p.Id, StringComparer.Ordinal).Take(limit)
                .Select(p => new CategoryPredictionData(p.Id!, p.Name!, null)).ToList();

    /// <summary>
    /// Os tipos de anúncio da conta na categoria (<c>GET /users/{id}/available_listing_types?category_id=</c>, CA 6): lista de <c>{ id, name }</c> (ou o objeto com
    /// <c>available</c>). Só os tipos conhecidos, com o nome de tela do ERP.
    /// </summary>
    public static IReadOnlyList<ListingTypeData>? ReadListingTypes(JsonElement root)
    {
        var items = root.ValueKind == JsonValueKind.Array ? root : root.ValueKind == JsonValueKind.Object && root.TryGetProperty("available", out var available)
            && available.ValueKind == JsonValueKind.Array ? available : (JsonElement?)null;
        if (items is not { } array)
        {
            return null;
        }

        return array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => Text(e, "id"))
            .Where(id => id is not null && ListingTypePattern().IsMatch(id) && ListingTypeNames.ContainsKey(id)).Distinct(StringComparer.Ordinal)
            .Select(id => new ListingTypeData(id!, ListingTypeNames[id!], null)).ToList();
    }

    /// <summary>
    /// O perfil de publicação (<c>GET /users/{id}</c>, CA 2, R-19): <c>id</c> igual ao vendedor da conta; a etiqueta <c>user_product_seller</c> é o modelo novo (um
    /// anúncio por variação e título montado pelo canal); sem ela, ou sem a lista de etiquetas, o modelo antigo (a recusa por formato fica na 06h2).
    /// </summary>
    public static PublishProfile? ReadProfile(JsonElement root, string sellerId)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var number)
            || number.ToString(CultureInfo.InvariantCulture) != sellerId)
        {
            return null;
        }

        return Strings(root, "tags").Contains(MercadoLivreLimits.UserProductSellerTag, StringComparer.Ordinal)
            ? new PublishProfile(VariationShape.ListingPerVariation, true, null)
            : new PublishProfile(VariationShape.InListing, false, null);
    }

    /// <summary>
    /// Os obrigatórios condicionais (<c>POST /categories/{id}/attributes/conditional</c>, CA 5): <c>required_attributes</c> (objetos com <c>id</c> e <c>name</c>, ou
    /// ids). Cada um que a ficha não preencheu vira causa que bloqueia, com a mensagem montada pelo ERP; preenchidos não viram causa.
    /// </summary>
    public static IReadOnlyList<ListingCheckCauseData>? ReadConditional(JsonElement root, IReadOnlyList<ListingDraftFeature> filled)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("required_attributes", out var required) || required.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var has = filled.Where(f => f.ValueId is not null || !string.IsNullOrWhiteSpace(f.Value)).Select(f => f.AttributeId).ToHashSet(StringComparer.Ordinal);
        var causes = new List<ListingCheckCauseData>();
        foreach (var element in required.EnumerateArray().Take(ListingSpecLimits.MaxCauses * 2))
        {
            var id = element.ValueKind == JsonValueKind.String ? element.GetString() : element.ValueKind == JsonValueKind.Object ? Text(element, "id") : null;
            if (!IsAttributeId(id) || has.Contains(id!) || causes.Any(c => c.AttributeId == id))
            {
                continue;
            }

            var name = element.ValueKind == JsonValueKind.Object ? ChannelText.Clean(Text(element, "name"), 60) : null;
            causes.Add(new ListingCheckCauseData(id, "conditional_required",
                ChannelText.Clean("Falta preencher \"" + (name ?? id) + "\": o canal exige para este produto.", MercadoLivreLimits.MessageMax)!, true));
        }

        return causes.Take(ListingSpecLimits.MaxCauses).ToList();
    }

    /// <summary>O corpo da conferência: só os atributos com id na forma e valor (id do valor ou texto até 255), sem preço, SKU nem texto livre da ficha.</summary>
    public static string ConditionalBody(IReadOnlyList<ListingDraftFeature> features)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("attributes");
            foreach (var feature in features.Where(f => IsAttributeId(f.AttributeId)).DistinctBy(f => f.AttributeId, StringComparer.Ordinal).Take(ListingSpecLimits.MaxAttributes))
            {
                var valueId = feature.ValueId is not null && ValueIdPattern().IsMatch(feature.ValueId) ? feature.ValueId : null;
                var value = ListingDraftText.Line(feature.Value, ListingSpecLimits.ValueMax);
                if (valueId is null && value is null)
                {
                    continue;
                }

                writer.WriteStartObject();
                writer.WriteString("id", feature.AttributeId);
                if (valueId is not null)
                {
                    writer.WriteString("value_id", valueId);
                }
                else
                {
                    writer.WriteString("value_name", value);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>O envio da foto (<c>POST /pictures/items/upload</c>, CA 8): só o <c>id</c>, na forma conferida; as URLs devolvidas são descartadas aqui.</summary>
    public static ChannelPictureData? ReadPicture(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && Text(root, "id") is { } id && IsPictureId(id) ? new ChannelPictureData(id) : null;

    /// <summary>O conteúdo bate com o tipo declarado (JPEG ou PNG, pela assinatura do arquivo) e cabe no limite: senão a foto é recusada antes da chamada.</summary>
    public static bool IsAcceptedPicture(ReadOnlySpan<byte> content, string? contentType) =>
        content.Length > 0 && content.Length <= MercadoLivreLimits.PictureMaxBytes && contentType switch
        {
            "image/jpeg" => content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF,
            "image/png" => content.Length >= PngSignature.Length && content[..PngSignature.Length].SequenceEqual(PngSignature),
            _ => false,
        };

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// O título para o preditor (CA 4): sem caractere de controle nem invisível, espaços juntados e cortado a 200. Vazio: nulo (a chamada não sai).
    /// </summary>
    public static string? PredictTitle(string? title) => ListingDraftText.Line(title, MercadoLivreLimits.PredictTitleMax);

    /// <summary>A descrição em texto simples (CA 9): quebras como <c>\n</c>, sem outro caractere de controle, cortada no limite. Vazia: nula.</summary>
    public static string? PlainText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(text.Length, MercadoLivreLimits.DescriptionMax));
        foreach (var c in text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'))
        {
            if (builder.Length >= MercadoLivreLimits.DescriptionMax)
            {
                break;
            }

            if (c == '\n' || (!char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format))
            {
                builder.Append(c);
            }
        }

        var result = builder.ToString().Trim();
        return result.Length == 0 ? null : result;
    }

    /// <summary>O corpo da descrição: só <c>plain_text</c>.</summary>
    public static string DescriptionBody(string text)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("plain_text", text);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// A recusa do <c>POST</c> da descrição diz que ela já existe (o caminho é o <c>PUT</c>): pelo código de erro ou de causa com "already" ou "exist". O texto do
    /// canal só é lido para decidir, nunca repassado. A confirmar na MKT-06z.
    /// </summary>
    public static bool DescriptionExists(byte[]? body)
    {
        if (body is not { Length: > 0 })
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var codes = new List<string?> { Text(root, "error") };
            codes.AddRange(Array(root, "cause").Take(20).Select(c => Text(c, "code")));
            return codes.OfType<string>().Any(c => c.Length <= 80 && (c.Contains("already", StringComparison.OrdinalIgnoreCase) || c.Contains("exist", StringComparison.OrdinalIgnoreCase)));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // ---- leitura de JSON

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool? Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    private static int? Positive(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number > 0 ? number : null;

    private static IEnumerable<JsonElement> Array(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var item in value.EnumerateArray())
        {
            yield return item;
        }
    }

    private static IEnumerable<string> Strings(JsonElement element, string name) =>
        Array(element, name).Take(100).Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!);

    /// <summary>Etiquetas do atributo: objeto de verdadeiro ou falso (<c>{"required": true}</c>) ou lista de textos.</summary>
    private static HashSet<string> Tags(JsonElement element)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        if (!element.TryGetProperty("tags", out var value))
        {
            return tags;
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in value.EnumerateObject().Take(50))
            {
                if (property.Value.ValueKind == JsonValueKind.True)
                {
                    tags.Add(property.Name);
                }
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray().Take(50))
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } tag)
                {
                    tags.Add(tag);
                }
            }
        }

        return tags;
    }
}
