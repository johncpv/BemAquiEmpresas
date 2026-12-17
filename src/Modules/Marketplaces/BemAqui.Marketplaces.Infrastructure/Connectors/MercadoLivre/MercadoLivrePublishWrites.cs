using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Escrita da publicação no Mercado Livre (MKT-06h2), funções puras: o corpo da criação nos dois modelos (variações num anúncio e um anúncio por variação), as
/// causas da validação traduzidas, a recusa por formato da conta, o anúncio criado e os achados da procura conferidos, a revisão do canal (situação, motivo,
/// como corrigir e a parte da ficha), o custo de vender e o corpo da edição. Não chamam o canal, não gravam, não logam. Tudo o que vem do canal é entrada não
/// confiável: texto limpo e cortado, id com forma conferida, anúncio de outro vendedor recusado. Caminhos e campos da leitura pública (08-achados §1, §7 e §8 e
/// a página "Custos por vender"), a confirmar na MKT-06z.
/// </summary>
public static partial class MercadoLivrePublishWrites
{
    public const string Currency = "BRL";

    public const string BuyingMode = "buy_it_now";

    /// <summary>Chave da revisão do anúncio (<c>{id}-ITM</c>, P9).</summary>
    public const string ModerationSuffix = "-ITM";

    // ---- códigos e mensagens neutras (PT-BR)

    public const string CreateRefusedCode = "listing_create_refused";

    public const string UpdateRefusedCode = "listing_update_refused";

    public const string FieldIgnoredCode = "listing_field_ignored";

    public const string ListingTypeRefusedCode = "listing_type_refused";

    public const string ListingTypeRefusedMessage = "O canal recusou a troca do tipo de anúncio (o tipo só pode ser trocado uma vez).";

    public const string StatusRefusedCode = "listing_status_refused";

    public const string StatusRefusedMessage = "O canal recusou a mudança de situação.";

    public const string ClosedCode = "listing_closed";

    public const string ClosedMessage = "Anúncio encerrado não volta a ativo no canal: crie outra ficha a partir desta.";

    public const string ClosedEditMessage = "Anúncio encerrado no canal não aceita alterações.";

    public const string TitleLockedCode = "listing_title_locked";

    public const string TitleLockedMessage = "O título não muda depois da primeira venda no canal.";

    public const string DraftInvalidCode = "listing_draft_invalid";

    public const string PriceInvalidMessage = "O preço precisa ser maior que zero e ter no máximo 2 casas decimais.";

    public const string DraftInvalidMessage = "A ficha não tem o que o canal exige para publicar (título ou nome do grupo, categoria, tipo de anúncio e SKU).";

    public const string GenericCauseMessage = "O canal apontou um problema na ficha.";

    public const string PriceAutomationMessage = "O anúncio tem automatização de preço no canal: o preço não muda pelo sistema.";

    public const string ClosedByChannelReason = "O anúncio foi encerrado no canal.";

    /// <summary>
    /// As causas conhecidas da validação (P6, "Validações", atualizada em 29/12/2025): o id da causa, o código do canal e a mensagem em PT-BR do ERP (a do canal vem
    /// em inglês). <c>{0}</c> é o atributo, quando a mensagem do canal o traz entre colchetes. Causa fora da tabela usa a mensagem do canal, limpa e cortada.
    /// </summary>
    public static IReadOnlyDictionary<int, (string Code, string Message)> KnownCauses { get; } = new Dictionary<int, (string, string)>
    {
        [101] = ("body.invalid_field_types", "Um campo da ficha tem valor que o canal não aceita: confira os valores da categoria."),
        [109] = ("item.price.invalid", "O preço está abaixo do mínimo que o canal aceita nesta categoria."),
        [126] = ("item.category_id.invalid", "O canal não aceita anúncio nesta categoria: escolha uma categoria final."),
        [129] = ("item.price.invalid", "O preço passa do máximo que o canal aceita."),
        [147] = ("item.attributes.missing_required", "Falta preencher \"{0}\": o canal exige para esta categoria."),
        [154] = ("item.attributes.invalid_length", "O valor de \"{0}\" passa do tamanho que o canal aceita."),
        [173] = ("item.listing_type_id.requiresPictures", "Este tipo de anúncio exige pelo menos uma foto."),
        [201] = ("item.pictures.max", "As fotos passam da quantidade que o canal aceita nesta categoria."),
        [204] = ("item.pictures.picture_not_found", "Uma das fotos não existe mais no canal: envie as fotos de novo."),
        [369] = ("body.required_fields", "Falta \"{0}\" nas variações: o canal exige este atributo em cada variação."),
        [372] = ("item.attributes.non_existent.limit_exceded", "Um atributo das variações não existe na categoria ou está repetido."),
        [382] = ("item.category_id.migrated", "A categoria mudou no canal: o canal usará a nova categoria."),
        [394] = ("item.attribute.values.name.invalid", "O valor de \"{0}\" passa do tamanho que o canal aceita."),
    };

    /// <summary>Causas sobre falta de foto: na conferência da ficha sem fotos (MKT-06b, antes de subir as fotos), a pendência de foto é da 06c.</summary>
    public static IReadOnlySet<int> PictureMissingCauses { get; } = new HashSet<int> { 173 };

    // ---- formas

    [GeneratedRegex("^[a-z_]{1,30}\\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ListingTypePattern();

    [GeneratedRegex("^[0-9]{1,20}\\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ValueIdPattern();

    [GeneratedRegex("\\[(?:[^\\]\\[]{0,200}?[ ,])?([A-Z][A-Z0-9_]{0,39})[\\],]", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BracketAttribute();

    [GeneratedRegex("^-?[0-9]{1,9}([.,][0-9]{1,4})?", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LeadingNumber();

    public static bool IsListingType(string? value) => value is not null && ListingTypePattern().IsMatch(value);

    /// <summary>SKU que vai à procura: de 1 a 100 caracteres, sem controle nem invisível.</summary>
    public static string? SearchSku(string? sku) => ListingDraftText.Line(sku, 100) is { } clean && clean == sku ? clean : null;

    // ---- corpo da criação (CA 2 e 3)

    /// <summary>O draft é do formato "um anúncio por variação": o canal dá o título e o vendedor manda o nome do grupo (<c>family_name</c>).</summary>
    public static bool IsFamily(ListingDraftData draft) => draft.Title is null && !string.IsNullOrWhiteSpace(draft.GroupName);

    /// <summary>
    /// O corpo de <c>POST /items</c> e de <c>POST /items/validate</c>. Modelo antigo: <c>title</c>, preço, quantidade e, com variações, <c>variations[]</c>
    /// (<c>attribute_combinations</c>, preço, quantidade, <c>picture_ids</c> e o <c>SELLER_SKU</c> de cada uma). Modelo novo: <c>family_name</c> (nunca
    /// <c>title</c>), sem <c>variations[]</c>. Sempre <c>currency_id = BRL</c>, <c>buying_mode = buy_it_now</c>, fotos só por <c>id</c>, <c>SELLER_SKU</c>,
    /// <c>ITEM_CONDITION</c>, a embalagem e <c>sale_terms</c> (garantia e prazo). O preço vai como veio (nunca arredondado nem ajustado): com mais de 2 casas, ou
    /// zero, nada sai. Nulo com o motivo: a chamada nem sai.
    /// </summary>
    public static string? CreateBody(ListingDraftData draft, out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(draft);
        refusal = DraftInvalidMessage;
        var family = IsFamily(draft);
        var title = family ? ListingDraftText.Line(draft.GroupName, ListingDraftLimits.TitleMax) : ListingDraftText.Line(draft.Title, ListingDraftLimits.TitleMax);
        if (title is null || !MercadoLivrePublish.IsCategoryId(draft.CategoryId) || !IsListingType(draft.ListingType) || SearchSku(draft.Sku) is null)
        {
            return null;
        }

        IReadOnlyList<ListingDraftVariationData> variations = family ? [] : draft.Variations ?? [];
        if (!IsPrice(draft.Price) || variations.Any(v => v is null || !IsPrice(v.Price) || v.Quantity < 0 || SearchSku(v.Sku) is null)
            || draft.Quantity < 0)
        {
            refusal = PriceInvalidMessage;
            return null;
        }

        var body = new JsonObject
        {
            [family ? "family_name" : "title"] = title,
            ["category_id"] = draft.CategoryId,
            ["price"] = draft.Price,
            ["currency_id"] = Currency,
            ["buying_mode"] = BuyingMode,
            ["listing_type_id"] = draft.ListingType,
        };
        if (variations.Count == 0)
        {
            body["available_quantity"] = draft.Quantity;
        }

        // As fotos do anúncio: as do pai e as das variações (o canal exige que picture_ids da variação estejam na lista do anúncio), na ordem, sem repetir.
        var pictures = (draft.PictureIds ?? []).Concat(variations.SelectMany(v => v.PictureIds ?? [])).Where(MercadoLivrePublish.IsPictureId)
            .Distinct(StringComparer.Ordinal).ToList();
        body["pictures"] = new JsonArray(pictures.Select(p => (JsonNode)new JsonObject { ["id"] = p }).ToArray());

        var (attributes, saleTerms) = Features(draft.Attributes ?? [], draft.Sku, draft.Condition, draft.Barcode, draft.Package, draft.WarrantyMonths, draft.ManufacturingDays);
        body["attributes"] = attributes;
        if (saleTerms.Count > 0)
        {
            body["sale_terms"] = saleTerms;
        }

        if (variations.Count > 0)
        {
            body["variations"] = new JsonArray(variations.Select(v => (JsonNode)Variation(v)).ToArray());
        }

        refusal = null;
        return body.ToJsonString();
    }

    private static bool IsPrice(decimal price) => price > 0 && price <= 99_999_999m && decimal.Round(price, 2) == price;

    private static JsonObject Variation(ListingDraftVariationData v)
    {
        var combinations = new JsonArray();
        foreach (var a in (v.Attributes ?? []).Where(a => MercadoLivrePublish.IsAttributeId(a.AttributeId)).DistinctBy(a => a.AttributeId, StringComparer.Ordinal))
        {
            if (Value(a) is { } value)
            {
                combinations.Add(value);
            }
        }

        var attributes = new JsonArray(Named(MercadoLivrePublish.SkuAttribute, v.Sku));
        if (v.Barcode is { } barcode && ChannelValues.IsExternalId(barcode))
        {
            attributes.Add(Named(MercadoLivrePublish.GtinAttribute, barcode));
        }

        return new JsonObject
        {
            ["attribute_combinations"] = combinations,
            ["price"] = v.Price,
            ["available_quantity"] = v.Quantity,
            ["picture_ids"] = new JsonArray((v.PictureIds ?? []).Where(MercadoLivrePublish.IsPictureId).Distinct(StringComparer.Ordinal).Select(p => (JsonNode)p).ToArray()),
            ["attributes"] = attributes,
        };
    }

    /// <summary>
    /// Separa a ficha técnica em atributos e condições de venda. O SKU, a condição, o código de barras e a embalagem da ficha dão lugar aos do anúncio (no formato
    /// família cada anúncio leva os da sua variação); a embalagem vai como número sem unidade; a garantia e o prazo vêm da ficha técnica ou dos campos da ficha.
    /// </summary>
    internal static (JsonArray Attributes, JsonArray SaleTerms) Features(
        IReadOnlyList<ListingDraftFeature> features, string? sku, ListingCondition condition, string? barcode, ListingDraftPackage? package, int? warrantyMonths, int? manufacturingDays)
    {
        var attributes = new JsonArray();
        var terms = new JsonArray();
        var own = new HashSet<string>(StringComparer.Ordinal) { MercadoLivrePublish.SkuAttribute };
        if (barcode is not null && ChannelValues.IsExternalId(barcode))
        {
            own.Add(MercadoLivrePublish.GtinAttribute);
        }

        if (package is not null)
        {
            own.UnionWith(MercadoLivrePublish.PackageAttributes);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var feature in features.Where(f => f is not null && MercadoLivrePublish.IsAttributeId(f.AttributeId)).Take(ListingSpecLimits.MaxAttributes))
        {
            if (own.Contains(feature.AttributeId) || !seen.Add(feature.AttributeId))
            {
                continue;
            }

            var normalized = MercadoLivrePublish.PackageAttributes.Contains(feature.AttributeId) ? feature with { ValueId = null, Value = Number(feature.Value) } : feature;
            if (Value(normalized) is not { } value)
            {
                continue;
            }

            (MercadoLivrePublish.SaleTerms.Contains(feature.AttributeId) ? terms : attributes).Add(value);
        }

        // Revisão B5: sem SKU (anúncio do canal sem SELLER_SKU), o atributo não vai; vazio apagaria o SKU no canal.
        if (!string.IsNullOrWhiteSpace(sku))
        {
            attributes.Add(Named(MercadoLivrePublish.SkuAttribute, sku));
        }

        if (!seen.Contains(MercadoLivrePublish.ConditionAttribute) && MercadoLivrePublish.ConditionValueIds.TryGetValue(condition, out var conditionId))
        {
            attributes.Add(new JsonObject { ["id"] = MercadoLivrePublish.ConditionAttribute, ["value_id"] = conditionId });
        }

        if (own.Contains(MercadoLivrePublish.GtinAttribute))
        {
            attributes.Add(Named(MercadoLivrePublish.GtinAttribute, barcode!));
        }

        if (package is not null)
        {
            attributes.Add(Named(MercadoLivrePublish.WeightAttribute, package.WeightG.ToString(CultureInfo.InvariantCulture)));
            attributes.Add(Named(MercadoLivrePublish.HeightAttribute, Plain(package.HeightCm)));
            attributes.Add(Named(MercadoLivrePublish.WidthAttribute, Plain(package.WidthCm)));
            attributes.Add(Named(MercadoLivrePublish.LengthAttribute, Plain(package.LengthCm)));
        }

        if (!seen.Contains(MercadoLivrePublish.WarrantyTimeTerm) && warrantyMonths is > 0 and <= 120)
        {
            terms.Add(Named(MercadoLivrePublish.WarrantyTimeTerm, warrantyMonths.Value.ToString(CultureInfo.InvariantCulture) + " " + MercadoLivrePublish.MonthsUnit));
        }

        if (!seen.Contains(MercadoLivrePublish.ManufacturingTerm) && manufacturingDays is >= 0 and <= MercadoLivreLimits.ManufacturingDaysMax)
        {
            terms.Add(Named(MercadoLivrePublish.ManufacturingTerm, manufacturingDays.Value.ToString(CultureInfo.InvariantCulture) + " " + MercadoLivrePublish.DaysUnit));
        }

        return (attributes, terms);
    }

    private static string Plain(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string? Number(string? value) =>
        value is null ? null : LeadingNumber().Match(value.Trim()) is { Success: true } m ? m.Value.Replace(',', '.') : null;

    private static JsonObject Named(string id, string value) => new() { ["id"] = id, ["value_name"] = value };

    private static JsonObject? Value(ListingDraftFeature feature)
    {
        var valueId = feature.ValueId is not null && ValueIdPattern().IsMatch(feature.ValueId) ? feature.ValueId : null;
        var value = ListingDraftText.Line(feature.Value, ListingSpecLimits.ValueMax);
        if (valueId is null && value is null)
        {
            return null;
        }

        var node = new JsonObject { ["id"] = feature.AttributeId };
        if (valueId is not null)
        {
            node["value_id"] = valueId;
        }
        else
        {
            node["value_name"] = value;
        }

        return node;
    }

    // ---- causas da validação e da recusa (CA 1, 4 e 5)

    /// <summary>Uma causa do canal lida: o id, se é erro, o código e a mensagem (já em PT-BR ou limpa), e o atributo apontado.</summary>
    public sealed record Cause(int? Id, bool Error, string Code, string Message, string? AttributeId, string RawCode, string RawMessage);

    /// <summary>
    /// <c>cause[]</c> de uma recusa (400 da validação ou da criação): cada causa com <c>cause_id</c>, <c>type</c> (<c>error</c> bloqueia, <c>warning</c> só avisa),
    /// <c>code</c>, <c>references</c> e <c>message</c>. Nulo: o corpo não é JSON de recusa.
    /// </summary>
    public static IReadOnlyList<Cause>? ReadCauses(byte[]? body)
    {
        if (body is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var causes = new List<Cause>();
            if (root.TryGetProperty("cause", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in list.EnumerateArray().Take(ListingSpecLimits.MaxCauses * 2))
                {
                    if (c.ValueKind == JsonValueKind.Object && ReadCause(c) is { } cause)
                    {
                        causes.Add(cause);
                    }
                }
            }

            if (causes.Count == 0 && (Text(root, "error") is not null || Text(root, "message") is not null))
            {
                // Recusa sem causas: o código e a mensagem do topo.
                var topMessage = IsAutomation(Text(root, "error")) || IsAutomation(Text(root, "message") is { } m && m.Length > 500 ? m[..500] : Text(root, "message"))
                    ? PriceAutomationMessage : Clean(Text(root, "message")) ?? GenericCauseMessage;
                causes.Add(new Cause(null, true, CodeOf(null, Text(root, "error")), topMessage, null,
                    Text(root, "error") ?? string.Empty, Text(root, "message") ?? string.Empty));
            }

            return causes.Take(ListingSpecLimits.MaxCauses).ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Cause? ReadCause(JsonElement c)
    {
        int? id = c.TryGetProperty("cause_id", out var raw) && raw.ValueKind == JsonValueKind.Number && raw.TryGetInt32(out var n) && n is > 0 and < 1_000_000 ? n : null;
        var code = Text(c, "code");
        var message = Text(c, "message") ?? string.Empty;
        var error = !string.Equals(Text(c, "type"), "warning", StringComparison.Ordinal);
        var references = c.TryGetProperty("references", out var refs) && refs.ValueKind == JsonValueKind.Array
            ? refs.EnumerateArray().Take(20).Where(r => r.ValueKind == JsonValueKind.String).Select(r => r.GetString()!).ToList()
            : [];
        string? attribute = null;
        if (references.Any(r => r.Contains("attribute", StringComparison.OrdinalIgnoreCase)) || id is 147 or 154 or 369 or 394)
        {
            var cut = message.Length > 2000 ? message[..2000] : message;
            attribute = BracketAttribute().Match(cut) is { Success: true } m && MercadoLivrePublish.IsAttributeId(m.Groups[1].Value) ? m.Groups[1].Value : null;
        }

        string text;
        if (id is { } known && KnownCauses.TryGetValue(known, out var entry))
        {
            text = string.Format(CultureInfo.InvariantCulture, entry.Message, attribute ?? "um atributo");
        }
        else if (IsAutomation(code) || IsAutomation(message.Length > 500 ? message[..500] : message))
        {
            text = PriceAutomationMessage;
        }
        else
        {
            text = Clean(message) ?? GenericCauseMessage;
        }

        return new Cause(id, error, CodeOf(id, code), text, attribute, code ?? string.Empty, message.Length > 2000 ? message[..2000] : message);
    }

    private static bool IsAutomation(string? text) => text is not null && text.Contains("automat", StringComparison.OrdinalIgnoreCase);

    /// <summary>Código neutro da causa: <c>cause_{id}</c>, ou o código do canal com pontos trocados por sublinhado (só se tiver a forma de id), ou <c>channel</c>.</summary>
    private static string CodeOf(int? id, string? code)
    {
        if (id is { } n)
        {
            return "cause_" + n.ToString(CultureInfo.InvariantCulture);
        }

        var replaced = code?.Replace('.', '_');
        return ChannelValues.IsExternalId(replaced) ? replaced! : "channel";
    }

    /// <summary>As causas como a ficha as guarda (CA 1): erro vira pendência, aviso vira "Atenção".</summary>
    public static IReadOnlyList<ListingCheckCauseData> ToCheckCauses(IEnumerable<Cause> causes) =>
        causes.Select(c => new ListingCheckCauseData(c.AttributeId, c.Code, c.Message, c.Error)).ToList();

    /// <summary>
    /// Os códigos de causa que dizem que o formato da conta mudou (vendedor no modelo novo que mandou o antigo, ou o contrário). Revisão M4: só estes; outra causa
    /// que cite <c>family_name</c> ou <c>user_product</c> (nome do grupo longo demais, por exemplo) segue com a mensagem dela. A confirmar na MKT-06z.
    /// </summary>
    public static IReadOnlySet<string> ShapeCauseCodes { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "item.user_product.not_allowed",
        "item.user_product.required",
        "item.family_name.required",
        "item.family_name.missing",
        "item.family_name.not_allowed",
    };

    /// <summary>A recusa diz que o formato da conta mudou (CA 3, R-19, 08 §8): alguma causa com código de formato (<see cref="ShapeCauseCodes"/>).</summary>
    public static bool IsShapeRefusal(IReadOnlyList<Cause> causes) =>
        causes.Any(c => ShapeCauseCodes.Contains(c.RawCode.Trim()));

    /// <summary>A mensagem segura de uma recusa (até 300, sem controle): a primeira causa que bloqueia, ou a primeira.</summary>
    public static string RefusalMessage(string prefix, IReadOnlyList<Cause>? causes)
    {
        var cause = causes?.FirstOrDefault(c => c.Error) ?? (causes is { Count: > 0 } ? causes[0] : null);
        var text = prefix + (cause?.Message ?? GenericCauseMessage);
        return ListingDraftText.Line(text, ChannelValues.SafeMessageMax) ?? prefix.Trim();
    }

    private static string? Clean(string? text) => ChannelText.Clean(text, MercadoLivreLimits.MessageMax);

    // ---- anúncio criado e achados (CA 2, 3, 6 e 13)

    /// <summary>
    /// O anúncio criado (resposta de <c>POST /items</c>): lido como na importação, com o id na forma, o vendedor da conta e o link só <c>https</c> no domínio do canal;
    /// a variação sem SKU na resposta recebe o SKU enviado na mesma posição. Nulo: fora do esperado (o núcleo procura antes de qualquer nova tentativa).
    /// </summary>
    public static ListingData? ReadCreated(byte[]? body, ListingDraftData draft, string seller)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (body is not { Length: > 0 } || MercadoLivreListings.ReadSingle(body) is not { } listing || listing.ExternalId.Length == 0 || listing.SellerId != seller)
        {
            return null;
        }

        IReadOnlyList<ListingDraftVariationData> sent = IsFamily(draft) ? [] : draft.Variations ?? [];
        if (listing.Variations.Count != sent.Count)
        {
            return null;
        }

        var variations = listing.Variations.Select((v, i) => v.SellerSku is null ? v with { SellerSku = sent[i].Sku } : v).ToList();
        return listing with { Variations = variations, Permalink = SafeLink(listing.Permalink) };
    }

    /// <summary>Link do anúncio só <c>https</c>, porta padrão, sem usuário, no domínio do canal (S-11); senão nulo.</summary>
    public static string? SafeLink(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo)
        && (uri.IdnHost.Equals(MercadoLivreConnector.ListingHost, StringComparison.OrdinalIgnoreCase)
            || uri.IdnHost.EndsWith("." + MercadoLivreConnector.ListingHost, StringComparison.OrdinalIgnoreCase))
        && link!.Length <= 500
            ? link
            : null;

    /// <summary>
    /// Revisão M2: os ids das buscas sem repetir, do mais novo ao mais antigo pelo número do anúncio (o canal numera os anúncios em sequência; a MKT-06z confere),
    /// para o corte no teto do lote manter o recém-criado.
    /// </summary>
    public static IEnumerable<string> NewestFirst(IEnumerable<string> ids) =>
        ids.Distinct(StringComparer.Ordinal).Select((id, i) => (Id: id, Number: IdNumber(id), Index: i))
            .OrderByDescending(x => x.Number).ThenBy(x => x.Index).Select(x => x.Id);

    private static long IdNumber(string id)
    {
        var start = 0;
        while (start < id.Length && char.IsAsciiLetter(id[start]))
        {
            start++;
        }

        return long.TryParse(id.AsSpan(start), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
    }

    /// <summary>
    /// Os achados da procura (CA 6), do lote <c>/items/bulk</c>: só os do vendedor da conta, com <c>date_created</c> legível e desde <paramref name="since"/> (com
    /// a tolerância de relógio), com o tipo de anúncio. A chave da tentativa não existe no canal (nula). Nulo: a resposta inteira é ilegível.
    /// Revisão M2: anúncio com variações sem <c>SELLER_SKU</c> no pai, com uma variação do SKU procurado, volta com esse SKU (o núcleo confere o SKU do anúncio).
    /// </summary>
    public static IReadOnlyList<ChannelListingMatch>? ReadMatches(byte[]? body, IReadOnlyList<string> ids, string seller, DateTimeOffset since, string? sku = null)
    {
        if (body is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = MercadoLivreLimits.ListingJsonDepth });
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() > ids.Count * 2)
            {
                return null;
            }

            var matches = new List<ChannelListingMatch>();
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("body", out var item) || item.ValueKind != JsonValueKind.Object
                    || !(entry.TryGetProperty("code", out var code) || entry.TryGetProperty("status_code", out code)) || code.ValueKind != JsonValueKind.Number
                    || !code.TryGetInt32(out var status) || status != 200)
                {
                    continue;
                }

                var listing = MercadoLivreListings.ReadItem(item);
                if (listing.ExternalId.Length == 0 || !ids.Contains(listing.ExternalId, StringComparer.Ordinal) || listing.SellerId != seller
                    || Text(item, "date_created") is not { } raw
                    || !DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var created)
                    || created < since - MercadoLivreLimits.SearchClockSkew
                    || matches.Any(m => m.Listing.ExternalId == listing.ExternalId))
                {
                    continue;
                }

                var type = Text(item, "listing_type_id") is { } t && IsListingType(t) ? t : null;
                var own = listing.SellerSku is null && sku is not null
                    && listing.Variations.Any(v => string.Equals(v.SellerSku?.Trim(), sku, StringComparison.OrdinalIgnoreCase))
                        ? sku
                        : listing.SellerSku;
                matches.Add(new ChannelListingMatch(listing with { SellerSku = own, Permalink = SafeLink(listing.Permalink) }, created, type, null));
            }

            return matches;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ---- revisão do canal (CA 7)

    /// <summary>A situação e as subsituações do anúncio, lidas do corpo de <c>GET /items/{id}</c> (id e vendedor conferidos por quem chamou).</summary>
    public sealed record ItemState(string Id, string Seller, string Status, IReadOnlySet<string> SubStatus, bool Family, int SoldQuantity, ListingData Listing);

    /// <summary>Lê o estado do anúncio; nulo: fora do esperado.</summary>
    public static ItemState? ReadState(byte[]? body)
    {
        if (body is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = MercadoLivreLimits.ListingJsonDepth });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var listing = MercadoLivreListings.ReadItem(root);
            if (listing.ExternalId.Length == 0 || Text(root, "status") is not { Length: > 0 and <= 64 } status)
            {
                return null;
            }

            var sold = root.TryGetProperty("sold_quantity", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var q) && q > 0 ? q : 0;
            return new ItemState(listing.ExternalId, listing.SellerId, status, MercadoLivreListings.SubStatus(root), MercadoLivreListings.IsFamilyItem(root), sold, listing);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A situação neutra da revisão (CA 7, P9): <c>warning</c> e <c>moderation_penalty</c> pedem correção; <c>waiting_for_patch</c> esconde até corrigir;
    /// <c>held</c>, <c>suspended</c> e <c>picture_downloading_pending</c> aguardam o canal; <c>pending_documentation</c> pede documentação (correção com o motivo
    /// "Documentação pedida pelo canal"); <c>forbidden</c> e o encerrado são sem volta. Ativo e pausado pelo vendedor ou sem estoque: aprovado.
    /// </summary>
    public static ChannelModerationState StateOf(string status, IReadOnlySet<string> sub)
    {
        if (sub.Contains("forbidden") || status == "closed")
        {
            return ChannelModerationState.Cancelled;
        }

        if (sub.Contains("waiting_for_patch"))
        {
            return ChannelModerationState.Hidden;
        }

        if (sub.Contains("warning") || sub.Contains("moderation_penalty") || sub.Contains("pending_documentation"))
        {
            return ChannelModerationState.NeedsChange;
        }

        return status is "active" or "paused" && !sub.Contains("picture_downloading_pending") ? ChannelModerationState.Approved : ChannelModerationState.Pending;
    }

    /// <summary>A leitura do motivo vale a chamada: o canal pede correção, escondeu ou encerrou.</summary>
    public static bool NeedsReason(ChannelModerationState state) =>
        state is ChannelModerationState.NeedsChange or ChannelModerationState.Hidden or ChannelModerationState.Cancelled;

    /// <summary>
    /// <c>GET /moderations/last_moderation/{id}-ITM</c> (P9): lista com <c>wordings[]</c> (<c>type</c> <c>REASON</c> ou <c>REMEDY</c>, <c>value</c>) e
    /// <c>evidences[].section_name</c> (pictures, category, title, ...). Texto limpo e cortado a 500. Nulo: fora do esperado.
    /// </summary>
    public static ChannelModerationData? ReadModeration(byte[]? body, ChannelModerationState state)
    {
        if (body is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            var first = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().FirstOrDefault() : root;
            if (first.ValueKind != JsonValueKind.Object)
            {
                return root.ValueKind == JsonValueKind.Array ? new ChannelModerationData(state, null, null, null) : null;
            }

            string? reason = null;
            string? remedy = null;
            if (first.TryGetProperty("wordings", out var wordings) && wordings.ValueKind == JsonValueKind.Array)
            {
                foreach (var w in wordings.EnumerateArray().Take(20).Where(w => w.ValueKind == JsonValueKind.Object))
                {
                    var value = Clean(Text(w, "value"));
                    switch (Text(w, "type"))
                    {
                        case "REASON":
                            reason ??= value;
                            break;
                        case "REMEDY":
                            remedy ??= value;
                            break;
                    }
                }
            }

            ListingModerationSection? section = null;
            if (first.TryGetProperty("evidences", out var evidences) && evidences.ValueKind == JsonValueKind.Array)
            {
                section = evidences.EnumerateArray().Take(20).Where(e => e.ValueKind == JsonValueKind.Object).Select(e => SectionOf(Text(e, "section_name")))
                    .FirstOrDefault(s => s is not null);
            }

            return new ChannelModerationData(state, reason, remedy, section);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static ListingModerationSection? SectionOf(string? name) => name switch
    {
        null or "" => null,
        "pictures" or "picture" or "thumbnail" => ListingModerationSection.Pictures,
        "category" => ListingModerationSection.Category,
        "attributes" or "technical_specs" => ListingModerationSection.Attributes,
        "title" => ListingModerationSection.Title,
        "description" => ListingModerationSection.Description,
        _ => ListingModerationSection.Other,
    };

    // ---- custo de vender (CA 9)

    /// <summary>
    /// <c>GET /sites/MLB/listing_prices</c> ("Custos por vender", atualizada em 03/09/2026): lista de objetos (o exemplo da página mostra também a lista dentro de
    /// lista) com <c>listing_type_id</c>, <c>currency_id</c> e <c>sale_fee_amount</c> (custo por vender, por unidade). Só real, não negativo; em reais com 2
    /// casas. Só os tipos pedidos. Nulo: fora do esperado.
    /// </summary>
    public static IReadOnlyList<ChannelFeeEstimate>? ReadFees(byte[]? body, IReadOnlyCollection<string> types)
    {
        if (body is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var entries = root.EnumerateArray().Take(50).SelectMany(e => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().Take(50).ToArray() : new[] { e }).ToList();
            var fees = new List<ChannelFeeEstimate>();
            foreach (var e in entries.Where(e => e.ValueKind == JsonValueKind.Object))
            {
                if (Text(e, "listing_type_id") is not { } type || !IsListingType(type) || (types.Count > 0 && !types.Contains(type))
                    || !string.Equals(Text(e, "currency_id"), Currency, StringComparison.Ordinal)
                    || !e.TryGetProperty("sale_fee_amount", out var amount) || amount.ValueKind != JsonValueKind.Number || !amount.TryGetDecimal(out var fee) || fee < 0
                    || fees.Any(f => f.ListingType == type))
                {
                    continue;
                }

                fees.Add(new ChannelFeeEstimate(type, decimal.Round(fee, 2, MidpointRounding.AwayFromZero), Currency));
            }

            return fees;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ---- edição (CA 10 e 11)

    /// <summary>
    /// O corpo de <c>PUT /items/{id}</c> só com o que mudou (CA 11): título (no formato família, o nome do grupo em <c>family_name</c>), fotos por <c>id</c> na ordem
    /// nova e a ficha técnica (atributos e condições de venda). <b>Nunca</b> <c>price</c> (o preço vai pela API de preços, MKT-01d). Nulo: nada a enviar por aqui.
    /// <paramref name="fields"/> diz o que foi (para conferir o aviso de campo ignorado).
    /// </summary>
    public static string? UpdateBody(ListingChanges changes, bool family, string? sku, out IReadOnlyList<string> fields)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var body = new JsonObject();
        var sent = new List<string>();
        if (changes.Title is not null && ListingDraftText.Line(changes.Title, ListingDraftLimits.TitleMax) is { } title)
        {
            body[family ? "family_name" : "title"] = title;
            sent.Add(ListingContentFields.Title);
        }

        if (changes.PictureIds is { } pictures)
        {
            body["pictures"] = new JsonArray(pictures.Where(MercadoLivrePublish.IsPictureId).Distinct(StringComparer.Ordinal).Select(p => (JsonNode)new JsonObject { ["id"] = p }).ToArray());
            sent.Add(ListingContentFields.Pictures);
        }

        if (changes.Attributes is { } features)
        {
            var (attributes, terms) = Features(features, sku, ListingCondition.New, null, null, null, null);
            // A condição vem da ficha técnica quando ela a traz; sem ela, a do anúncio fica como está.
            if (!features.Any(f => f?.AttributeId == MercadoLivrePublish.ConditionAttribute))
            {
                var condition = attributes.FirstOrDefault(a => (string?)a?["id"] == MercadoLivrePublish.ConditionAttribute);
                if (condition is not null)
                {
                    attributes.Remove(condition);
                }
            }

            body["attributes"] = attributes;
            if (terms.Count > 0)
            {
                body["sale_terms"] = terms;
            }

            sent.Add(ListingContentFields.Attributes);
        }

        fields = sent;
        return body.Count == 0 ? null : body.ToJsonString();
    }

    /// <summary>
    /// A resposta 200 trouxe aviso de campo ignorado (CA 11, P8: "junto com outros campos, o preço é ignorado com aviso"): <c>warnings[]</c> com <c>code</c>,
    /// <c>message</c> e <c>references</c>. Devolve o campo neutro enviado que o canal ignorou, ou nulo.
    /// </summary>
    public static string? IgnoredField(byte[]? body, IReadOnlyList<string> fields)
    {
        if (body is not { Length: > 0 } || fields.Count == 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = MercadoLivreLimits.ListingJsonDepth });
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("warnings", out var warnings)
                || warnings.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var w in warnings.EnumerateArray().Take(20).Where(w => w.ValueKind == JsonValueKind.Object))
            {
                var text = string.Join(' ', new[] { Text(w, "code"), Text(w, "message") }.OfType<string>()
                    .Concat(w.TryGetProperty("references", out var r) && r.ValueKind == JsonValueKind.Array
                        ? r.EnumerateArray().Take(10).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!) : Enumerable.Empty<string>()));
                if (text.Length > 2000)
                {
                    text = text[..2000];
                }

                if (!text.Contains("ignor", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (var field in fields)
                {
                    var keys = field switch
                    {
                        ListingContentFields.Title => new[] { "title", "family_name" },
                        ListingContentFields.Pictures => new[] { "picture" },
                        _ => new[] { "attribute", "sale_terms" },
                    };
                    if (keys.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    {
                        return field;
                    }
                }
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>O corpo da situação (CA 12): <c>paused</c>, <c>active</c> ou <c>closed</c>.</summary>
    public static string StatusBody(ListingStatusChange change) => new JsonObject
    {
        ["status"] = change switch
        {
            ListingStatusChange.Pause => "paused",
            ListingStatusChange.Activate => "active",
            _ => "closed",
        },
    }.ToJsonString();

    /// <summary>O corpo da troca do tipo de anúncio (<c>POST /items/{id}/listing_type</c>, P10: troca uma vez).</summary>
    public static string ListingTypeBody(string type) => new JsonObject { ["id"] = type }.ToJsonString();

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
