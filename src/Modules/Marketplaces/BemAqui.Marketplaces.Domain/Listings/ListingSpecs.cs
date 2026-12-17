using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BemAqui.Marketplaces.Domain;

/// <summary>Tipo do valor de um atributo da categoria do canal (MKT-06b CA 7), neutro: o conector traduz o tipo do canal para um destes.</summary>
public enum ChannelAttributeType
{
    Text,
    Number,
    NumberUnit,
    List,
    Boolean,
}

/// <summary>Situação da categoria no cache da plataforma (MKT-06b CA 3).</summary>
public enum ChannelCategoryState
{
    Active,
    Migrated,
    Disabled,
}

/// <summary>De onde veio o valor de um atributo da ficha técnica (MKT-06b, glossário).</summary>
public enum AttributeValueOrigin
{
    /// <summary>"Do produto": calculado do cadastro na hora, nunca gravado (muda quando o produto muda).</summary>
    Product,

    /// <summary>"Lembrado": o que a empresa usou da última vez nessa conta e categoria (CA 10).</summary>
    Remembered,

    /// <summary>"Sugerido pelo canal" (reservado: o canal ainda não devolve valores na sugestão de categoria).</summary>
    Suggested,

    /// <summary>"Digitado": a pessoa escolheu ou mudou; não volta sozinho para o produto.</summary>
    Typed,

    /// <summary>"Do canal" (MKT-06i CA 6): lido do anúncio adotado; vira "Digitado" quando a pessoa muda.</summary>
    Channel,
}

/// <summary>Dado neutro do produto que o conector diz que vai para um atributo do canal (MKT-06b CA 8). O núcleo só aplica a conversão.</summary>
public enum NeutralField
{
    Brand,
    Barcode,
    Sku,
    WeightG,
    HeightCm,
    WidthCm,
    LengthCm,
    Condition,
    WarrantyMonths,
    ManufacturingDays,
}

/// <summary>Unidade de conversão do dado neutro (o produto guarda peso em gramas, medidas em cm, garantia em meses e prazo em dias).</summary>
public enum SpecUnit
{
    Grams,
    Kilograms,
    Centimeters,
    Millimeters,
    Meters,
    Days,
    Months,
}

/// <summary>
/// O mapa declarado pelo conector (MKT-06b CA 8): o dado neutro <see cref="Source"/> vai para o atributo <see cref="AttributeId"/> do canal, convertido para
/// <see cref="Unit"/> e escrito com a unidade do canal <see cref="ChannelUnit"/> (atributo número com unidade). <see cref="RequiredForShipping"/>: exigido pelo
/// envio do canal mesmo sem a etiqueta de obrigatório (as medidas da embalagem).
/// </summary>
public sealed record NeutralFieldMapping(NeutralField Source, string AttributeId, SpecUnit? Unit = null, string? ChannelUnit = null, bool RequiredForShipping = false);

/// <summary>
/// As regras de ficha técnica que o conector declara (MKT-06b CA 8, 11 e 15, R-18): todo número do canal mora aqui ou nos dados da categoria em cache, nunca no
/// núcleo. <see cref="UsesCategories"/> falso: o canal não tem categoria nem ficha técnica (a ficha não ganha essas pendências).
/// </summary>
public sealed record ListingSpecRules(
    bool UsesCategories,
    IReadOnlyList<NeutralFieldMapping> AttributeMap,
    int MaxSuggestions,
    int? RefurbishedMinWarrantyDays,
    int ManufacturingDaysMax,
    int? MaxTitleLength,
    int AttributeValueMax,
    IReadOnlyDictionary<ListingCondition, string> ConditionValueIds,
    bool ListingTypeRequired)
{
    public static ListingSpecRules None { get; } = new(false, [], 0, null, 0, null, 0, new Dictionary<ListingCondition, string>(), false);

    /// <summary>O canal trata o id de categoria sem distinguir maiúscula de minúscula (revisão B4): o núcleo guarda e pede sempre em maiúsculas, sem duplicar.</summary>
    public bool CategoryIdsIgnoreCase { get; init; }

    /// <summary>
    /// Os obrigatórios condicionais só se resolvem no canal (MKT-06h1 CA 5): com isto, a ficha cuja categoria tem atributo
    /// <see cref="ChannelAttributeTags.ConditionalRequired"/> não fica "Pronta" sem uma conferência com o canal que valha para o conteúdo de agora.
    /// </summary>
    public bool ConditionalNeedsChannelCheck { get; init; }

    /// <summary>O id de categoria como o núcleo guarda: em maiúsculas quando o canal não distingue (B4), senão como veio.</summary>
    public string CategoryKey(string categoryId)
    {
        ArgumentNullException.ThrowIfNull(categoryId);
        return CategoryIdsIgnoreCase ? categoryId.ToUpperInvariant() : categoryId;
    }
}

/// <summary>Valor permitido de um atributo (id e nome do canal, já limpos).</summary>
public sealed record SpecValue(string Id, string Name);

/// <summary>Atributo da categoria como o núcleo usa (vindo do cache da plataforma): id, nome, tipo, unidades, tamanho, etiquetas e valores permitidos.</summary>
public sealed record SpecFeature(
    string Id, string Name, ChannelAttributeType Type, IReadOnlyList<string> Units, int? MaxLength, IReadOnlyList<string> Tags, IReadOnlyList<SpecValue> Values)
{
    public bool Has(string tag) => Tags.Contains(tag, StringComparer.Ordinal);
}

/// <summary>A categoria do canal como o núcleo usa (do cache da plataforma). <see cref="DetailLoaded"/> falso: só se conhece o nó da árvore.</summary>
public sealed record SpecCategory(
    string Id, string Name, string Path, bool IsLeaf, bool ListingAllowed, bool CatalogOnly, ChannelCategoryState State, string? MigratedTo, int? MaxTitleLength,
    IReadOnlyList<ListingCondition> Conditions, bool DetailLoaded, DateTimeOffset UpdatedAt, IReadOnlyList<SpecFeature> Attributes)
{
    /// <summary>
    /// Só folha ativa, com publicação permitida e já lida por inteiro é escolhível (CA 4). A só de catálogo também pode ser escolhida: a ficha ganha a pendência
    /// que aponta o canal (CA 5, P6-03).
    /// </summary>
    public bool Choosable => IsLeaf && (ListingAllowed || CatalogOnly) && State == ChannelCategoryState.Active && DetailLoaded;

    /// <summary>Quantas fotos a categoria aceita por anúncio (MKT-06c CA 1 e 2); nulo: a categoria não diz (vale o padrão do conector).</summary>
    public int? MaxPictures { get; init; }

    /// <summary>MKT-06e (R-18): quantas variações a categoria aceita por anúncio; nulo: a categoria não diz (vale o do conector).</summary>
    public int? MaxVariations { get; init; }

    /// <summary>MKT-06e: quantas fotos cada variação leva; nulo: a categoria não diz.</summary>
    public int? MaxPicturesPerVariation { get; init; }
}

/// <summary>O que o produto (e a ficha) sabem para preencher "Do produto" (CA 8): peso em gramas, medidas em cm, garantia em meses e prazo em dias.</summary>
public sealed record SpecProduct(
    string? Brand, string? Gtin, string? Sku, int? WeightG, decimal? HeightCm, decimal? WidthCm, decimal? LengthCm, ListingCondition Condition, int? WarrantyMonths,
    int? ManufacturingDays);

/// <summary>Valor gravado da ficha técnica (só "Lembrado" e "Digitado"; "Do produto" é calculado).</summary>
public sealed record SpecStoredValue(string AttributeId, string? ValueId, string? Value, string? Unit, AttributeValueOrigin Origin);

/// <summary>
/// Um campo da ficha técnica montada (CA 7): o atributo, se é obrigatório, se está travado (o canal infere), o valor, a origem, o problema (texto em PT-BR) e o
/// dado neutro do produto que o preenche, quando há.
/// </summary>
public sealed record SpecField(
    SpecFeature Attribute, bool Required, bool Locked, string? ValueId, string? Value, string? Unit, AttributeValueOrigin? Origin, string? Problem,
    NeutralField? Source)
{
    public bool Filled => !Locked && (ValueId is not null || !string.IsNullOrEmpty(Value)) && Problem is null;
}

/// <summary>A ficha técnica montada: obrigatórios primeiro, depois os recomendados; o contador "12 de 14 obrigatórios".</summary>
public sealed record SpecSheet(IReadOnlyList<SpecField> Fields)
{
    public int RequiredCount => Fields.Count(f => f.Required && !f.Locked);

    public int RequiredFilled => Fields.Count(f => f.Required && !f.Locked && f.Filled);
}

/// <summary>Uma causa da conferência com o canal (CA 12), já limpa: o atributo (quando o canal diz), o código, a mensagem e se bloqueia.</summary>
public sealed record SpecCheckCause(string? AttributeId, string Code, string Message, bool Blocking);

/// <summary>Um tipo de anúncio da conta (CA 11), lido do canal para esta conta: id, nome do canal e a nota de exposição.</summary>
public sealed record SpecListingType(string Id, string Name, string? Note);

/// <summary>Sugestão de categoria do canal para a ficha (CA 4b), só para esta ficha: id, nome e caminho, já limpos.</summary>
public sealed record SpecSuggestion(string Id, string Name, string? Path);

/// <summary>
/// Endereço em texto (achado B5 da 06c): <c>http(s)://</c>, <c>www.</c> e qualquer domínio (rótulos e um final de 2 a 24 letras, não só <c>.com</c> e <c>.br</c>),
/// inclusive escrito para escapar do filtro: <c>site[.]com</c>, <c>site (.) com</c>, <c>site[dot]com</c>, <c>site (ponto) com</c>. Sem volta atrás (sem ReDoS).
/// </summary>
public static class ChannelLinks
{
    private const string Dot = @"(?:\.|\s?[\[\(\{]\s?(?:\.|dot|ponto)\s?[\]\)\}]\s?)";

    public const string Pattern = @"(?i)\b(?:https?://|www" + Dot + @")\S*|\b[a-z0-9][a-z0-9-]*(?:" + Dot + @"[a-z0-9][a-z0-9-]*)*" + Dot + @"[a-z]{2,24}\b(?:/\S*)?";
}

/// <summary>
/// Texto vindo do canal (MKT-06b CA 13, R-03): entrada não confiável. Sem HTML (as marcas saem), sem link (endereço vira nada), sem caractere de controle nem
/// invisível, espaços juntados e cortado no tamanho. Vazio vira <c>null</c>.
/// </summary>
public static partial class ChannelText
{
    public static string? Clean(string? value, int max)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var text = value.Length > max * 4 ? value[..(max * 4)] : value;
        text = Tag().Replace(text, " ");
        text = Link().Replace(text, " ");
        text = text.Replace('<', ' ').Replace('>', ' ');
        return ListingDraftText.Line(text, max);
    }

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Tag();

    [GeneratedRegex(ChannelLinks.Pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Link();
}

/// <summary>Limites do cache e da ficha técnica (MKT-06b CA 1): tetos de segurança do núcleo, não números de canal.</summary>
public static class ListingSpecLimits
{
    public const int NameMax = 120;
    public const int ValueMax = 255;
    public const int UnitMax = 20;
    public const int MaxAttributes = 400;
    public const int MaxValues = 500;
    public const int MaxUnits = 20;
    public const int MaxSuggestions = 8;
    public const int MaxListingTypes = 10;
    public const int MaxCauses = 30;
    public const int NoteMax = 120;
    public const int PathMax = 600;

    /// <summary>Categoria lida há mais disto é relida pela plataforma (CA 2): política de frescor do cache, não número de canal.</summary>
    public static readonly TimeSpan CacheMaxAge = TimeSpan.FromDays(7);
}

/// <summary>
/// O montador da ficha técnica (MKT-06b CA 7, 8 e 10): a partir da categoria em cache, das regras do conector, do produto e dos valores gravados, monta os
/// campos na ordem (obrigatórios primeiro), preenche "Do produto" convertendo a unidade e casando valor de lista por nome normalizado, e confere cada valor
/// pelo tipo. Puro: testado em unidade.
/// </summary>
public static class ListingSpecSheet
{
    public static SpecSheet Build(SpecCategory category, ListingSpecRules rules, SpecProduct product, IReadOnlyList<SpecStoredValue> stored)
    {
        ArgumentNullException.ThrowIfNull(category);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(stored);
        var fields = new List<SpecField>();
        foreach (var attribute in category.Attributes)
        {
            if (attribute.Has(ChannelAttributeTags.Hidden) || attribute.Has(ChannelAttributeTags.ReadOnly))
            {
                continue;
            }

            var mapping = rules.AttributeMap.FirstOrDefault(m => string.Equals(m.AttributeId, attribute.Id, StringComparison.Ordinal));
            var required = attribute.Has(ChannelAttributeTags.Required) || (attribute.Has(ChannelAttributeTags.NewRequired) && product.Condition == ListingCondition.New)
                || mapping?.RequiredForShipping == true;
            if (attribute.Has(ChannelAttributeTags.Inferred))
            {
                fields.Add(new SpecField(attribute, required, true, null, null, null, null, null, mapping?.Source));
                continue;
            }

            var own = stored.FirstOrDefault(v => string.Equals(v.AttributeId, attribute.Id, StringComparison.Ordinal));
            if (own is not null)
            {
                fields.Add(new SpecField(attribute, required, false, own.ValueId, own.Value, own.Unit, own.Origin, Check(attribute, own.ValueId, own.Value, own.Unit, rules),
                    mapping?.Source));
                continue;
            }

            if (mapping is not null)
            {
                var (valueId, value, unit, problem) = FromProduct(attribute, mapping, product, rules);
                var origin = valueId is not null || value is not null ? AttributeValueOrigin.Product : (AttributeValueOrigin?)null;
                fields.Add(new SpecField(attribute, required, false, valueId, value, unit, origin, problem, mapping.Source));
                continue;
            }

            fields.Add(new SpecField(attribute, required, false, null, null, null, null, null, null));
        }

        return new SpecSheet(fields.Where(f => f.Required).Concat(fields.Where(f => !f.Required)).ToList());
    }

    /// <summary>
    /// "Lembrado" (CA 10): só atributo que não vem do produto (sem mapa do conector), que o canal não infere e que não identifica o produto (modelo, código de
    /// barras, SKU: etiqueta <see cref="ChannelAttributeTags.Identifier"/>).
    /// </summary>
    public static bool IsRememberable(SpecFeature attribute, ListingSpecRules rules)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        ArgumentNullException.ThrowIfNull(rules);
        return !attribute.Has(ChannelAttributeTags.Identifier) && !attribute.Has(ChannelAttributeTags.Inferred) && !attribute.Has(ChannelAttributeTags.ReadOnly)
            && !attribute.Has(ChannelAttributeTags.Hidden) && rules.AttributeMap.All(m => !string.Equals(m.AttributeId, attribute.Id, StringComparison.Ordinal));
    }

    /// <summary>Confere um valor pelo tipo do atributo (CA 12, conferência local): lista, número, unidade, sim ou não e tamanho. Nulo: certo (ou vazio).</summary>
    public static string? Check(SpecFeature attribute, string? valueId, string? value, string? unit, ListingSpecRules rules)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        ArgumentNullException.ThrowIfNull(rules);
        if (valueId is null && string.IsNullOrEmpty(value))
        {
            return null;
        }

        var max = Math.Min(attribute.MaxLength ?? int.MaxValue, rules.AttributeValueMax > 0 ? rules.AttributeValueMax : ListingSpecLimits.ValueMax);
        switch (attribute.Type)
        {
            case ChannelAttributeType.List:
                return valueId is not null && attribute.Values.Any(v => string.Equals(v.Id, valueId, StringComparison.Ordinal)) ? null : "Escolha um valor da lista.";
            case ChannelAttributeType.Boolean:
                return value is "true" or "false" ? null : "Escolha Sim ou Não.";
            case ChannelAttributeType.Number:
                return SpecConversions.TryNumber(value, out _) ? null : "Informe um número.";
            case ChannelAttributeType.NumberUnit:
                if (!SpecConversions.TryNumber(value, out _))
                {
                    return "Informe um número.";
                }

                return unit is not null && attribute.Units.Contains(unit, StringComparer.Ordinal) ? null : "Escolha a unidade entre as permitidas.";
            default:
                if (valueId is not null && !attribute.Values.Any(v => string.Equals(v.Id, valueId, StringComparison.Ordinal)))
                {
                    return "Escolha um valor da lista ou digite.";
                }

                return value is not null && value.Length > max ? $"Use até {max} caracteres." : null;
        }
    }

    /// <summary>"Do produto" (CA 8): converte a unidade e casa valor de lista por nome normalizado. Sem casamento: vazio, com o problema dito.</summary>
    public static (string? ValueId, string? Value, string? Unit, string? Problem) FromProduct(
        SpecFeature attribute, NeutralFieldMapping mapping, SpecProduct product, ListingSpecRules rules)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(rules);
        switch (mapping.Source)
        {
            case NeutralField.Condition:
                if (rules.ConditionValueIds.TryGetValue(product.Condition, out var conditionId) && attribute.Values.Any(v => v.Id == conditionId))
                {
                    return (conditionId, null, null, null);
                }

                return (null, null, null, null);
            case NeutralField.Brand:
                return Text(attribute, product.Brand, rules);
            case NeutralField.Barcode:
                return Text(attribute, product.Gtin, rules);
            case NeutralField.Sku:
                return Text(attribute, product.Sku, rules);
        }

        decimal? number = mapping.Source switch
        {
            NeutralField.WeightG => product.WeightG,
            NeutralField.HeightCm => product.HeightCm,
            NeutralField.WidthCm => product.WidthCm,
            NeutralField.LengthCm => product.LengthCm,
            NeutralField.WarrantyMonths => product.WarrantyMonths,
            NeutralField.ManufacturingDays => product.ManufacturingDays,
            _ => null,
        };
        if (number is not { } raw || raw < 0)
        {
            return (null, null, null, null);
        }

        var converted = SpecConversions.Convert(mapping.Source, raw, mapping.Unit);
        if (converted is null)
        {
            return (null, null, null, "A unidade do canal não é conhecida: preencha à mão.");
        }

        var text = SpecConversions.Format(converted.Value);
        if (attribute.Type == ChannelAttributeType.NumberUnit)
        {
            var unit = mapping.ChannelUnit;
            return unit is not null && attribute.Units.Contains(unit, StringComparer.Ordinal)
                ? (null, text, unit, null)
                : (null, null, null, "A unidade do produto não está entre as do canal: preencha à mão.");
        }

        return attribute.Type is ChannelAttributeType.Number or ChannelAttributeType.Text ? (null, text, null, null) : (null, null, null, null);
    }

    private static (string? ValueId, string? Value, string? Unit, string? Problem) Text(SpecFeature attribute, string? text, ListingSpecRules rules)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, null, null, null);
        }

        if (attribute.Values.Count > 0)
        {
            var key = SpecConversions.Normalize(text);
            var match = attribute.Values.FirstOrDefault(v => SpecConversions.Normalize(v.Name) == key);
            if (match is not null)
            {
                return (match.Id, null, null, null);
            }

            if (attribute.Type == ChannelAttributeType.List)
            {
                return (null, null, null, $"O canal não tem '{ListingDraftText.Line(text, 60)}' na lista: escolha um valor");
            }
        }

        if (attribute.Type is not (ChannelAttributeType.Text or ChannelAttributeType.List))
        {
            return (null, null, null, null);
        }

        var max = Math.Min(attribute.MaxLength ?? int.MaxValue, rules.AttributeValueMax > 0 ? rules.AttributeValueMax : ListingSpecLimits.ValueMax);
        var value = ListingDraftText.Line(text, max);
        return (null, value, null, null);
    }
}

/// <summary>Etiquetas de atributo que o núcleo entende (MKT-06b CA 1): lista fechada; o conector traduz as do canal para estas e descarta as outras.</summary>
public static class ChannelAttributeTags
{
    public const string Required = "required";
    public const string NewRequired = "new_required";
    public const string ConditionalRequired = "conditional_required";
    public const string AllowVariations = "allow_variations";
    public const string VariationAttribute = "variation_attribute";
    public const string ReadOnly = "read_only";
    public const string Inferred = "inferred";
    public const string Hidden = "hidden";

    /// <summary>Atributo que identifica o produto (modelo, código de barras, SKU): nunca vem "Lembrado" de outra ficha.</summary>
    public const string Identifier = "identifier";

    public static IReadOnlyList<string> All { get; } = [Required, NewRequired, ConditionalRequired, AllowVariations, VariationAttribute, ReadOnly, Inferred, Hidden, Identifier];

    public static bool IsKnown(string? tag) => tag is not null && All.Contains(tag, StringComparer.Ordinal);
}

/// <summary>Conversões e normalização da ficha técnica (MKT-06b CA 8): unidades do produto para a do canal, número invariante e nome normalizado.</summary>
public static class SpecConversions
{
    public static decimal? Convert(NeutralField source, decimal value, SpecUnit? unit) => (source, unit) switch
    {
        (NeutralField.WeightG, null or SpecUnit.Grams) => decimal.Round(value, 0, MidpointRounding.AwayFromZero),
        (NeutralField.WeightG, SpecUnit.Kilograms) => value / 1000m,
        (NeutralField.HeightCm or NeutralField.WidthCm or NeutralField.LengthCm, null or SpecUnit.Centimeters) => value,
        (NeutralField.HeightCm or NeutralField.WidthCm or NeutralField.LengthCm, SpecUnit.Millimeters) => value * 10m,
        (NeutralField.HeightCm or NeutralField.WidthCm or NeutralField.LengthCm, SpecUnit.Meters) => value / 100m,
        (NeutralField.WarrantyMonths, null or SpecUnit.Months) => value,
        (NeutralField.WarrantyMonths, SpecUnit.Days) => value * 30m,
        (NeutralField.ManufacturingDays, null or SpecUnit.Days) => value,
        _ => null,
    };

    public static string Format(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    public static bool TryNumber(string? value, out decimal number) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number);

    /// <summary>Nome normalizado para casar valor de lista (CA 8): sem acento, minúsculo, espaços juntados. Só igualdade: "Ferrax" não casa com "Ferrax Pro".</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var space = false;
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }

    /// <summary>Impressão digital curta (32 hex) de um texto: o que a leitura do canal valeu (título da sugestão, conteúdo conferido).</summary>
    public static string Fingerprint(string text) => System.Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty)))[..32];
}

/// <summary>
/// As pendências de categoria, ficha técnica e tipo de anúncio (MKT-06b CA 3, 5, 9, 11, 12 e 15). Todo número do canal vem das regras do conector ou da
/// categoria em cache (R-18). Só valem quando o conector declara <see cref="ListingSpecRules.UsesCategories"/>.
/// </summary>
public static class ListingSpecIssues
{
    public static class Actions
    {
        public const string ChooseCategory = "choose_category";
        public const string EditAttributes = "edit_attributes";
        public const string EditTerms = "edit_terms";
        public const string OpenChannel = "open_channel";
        public const string CheckChannel = "check_channel";
    }

    /// <summary>Pendência de quem ainda não tem a conferência dos obrigatórios condicionais com o canal (MKT-06h1 CA 5); a única que a conferência resolve.</summary>
    public const string ConditionalCheckCode = "conditional_check";

    public const string ConditionalCheckMessage = "Não deu para conferir os obrigatórios condicionais: tente de novo.";

    /// <summary>
    /// Causa do canal "falta este atributo para este produto" (MKT-06h1 CA 5): o conector manda só o código e o id; a mensagem é escrita aqui com o nome do cache da
    /// categoria (ou o id, se o cache não tem), nunca com o nome que veio na resposta.
    /// </summary>
    public const string ConditionalRequiredCode = "conditional_required";

    public static string ConditionalRequiredMessage(string name) => "Falta preencher \"" + name + "\": o canal exige para este produto.";

    public static IReadOnlyList<DraftIssue> Compute(SpecIssueFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var issues = new List<DraftIssue>();
        var rules = facts.Rules;
        if (!rules.UsesCategories)
        {
            return issues;
        }

        var maxTitle = facts.Category?.MaxTitleLength ?? rules.MaxTitleLength;
        if (!facts.ChannelAssignsTitle && maxTitle is { } titleMax && facts.Title is { } title && title.Length > titleMax)
        {
            issues.Add(Issue("title", "title_too_long", $"O título passa de {titleMax} caracteres, o máximo desta categoria no canal.", ListingDraftRules.Actions.EditTitle,
                "Encurtar o título"));
        }

        if (facts.CategoryId is null)
        {
            issues.Add(Issue("category", "category_missing", "Escolha a categoria do canal.", Actions.ChooseCategory, "Escolher a categoria"));
        }
        else if (facts.Category is not { } category || !category.DetailLoaded)
        {
            issues.Add(Issue("category", "category_loading", "Os dados da categoria ainda estão chegando do canal. Confira de novo em alguns minutos.", Actions.ChooseCategory,
                "Ver a categoria"));
        }
        else if (category.State != ChannelCategoryState.Active)
        {
            var why = category.State == ChannelCategoryState.Migrated && category.MigratedTo is { } to ? $"Migrada para {to}" : "Não aceita mais anúncios";
            issues.Add(Issue("category", "category_changed", $"A categoria mudou no canal ({why}): escolha de novo.", Actions.ChooseCategory, "Escolher de novo"));
        }
        else if (category.CatalogOnly)
        {
            issues.Add(Issue("category", "category_catalog_only", $"Esta categoria só aceita anúncio de catálogo: publique pelo {facts.ChannelName} (abre em outra aba).",
                Actions.OpenChannel, "Abrir o canal"));
        }
        else if (!category.IsLeaf || !category.ListingAllowed)
        {
            issues.Add(Issue("category", "category_not_allowed", "Esta categoria não aceita anúncio: escolha uma subcategoria.", Actions.ChooseCategory, "Escolher outra"));
        }
        else if (facts.Sheet is { } sheet)
        {
            foreach (var field in sheet.Fields.Where(f => !f.Locked))
            {
                var name = ListingDraftText.Line(field.Attribute.Name, 60) ?? field.Attribute.Id;
                if (field.Problem is not null && (field.Required || field.Origin is not null))
                {
                    issues.Add(field.Origin is null && field.Source is not null
                        ? Issue("attributes", "attribute_unmatched", field.Problem, Actions.EditAttributes, "Escolher o valor")
                        : Issue("attributes", "attribute_invalid", $"\"{name}\": {field.Problem}", Actions.EditAttributes, "Corrigir a ficha técnica"));
                    continue;
                }

                if (field.Required && !field.Filled)
                {
                    issues.Add(field.Source is { } source && field.Origin is null
                        ? Issue("attributes", "product_data_missing", MissingProductData(source), ListingDraftRules.Actions.OpenProduct, "Completar no produto")
                        : Issue("attributes", "attribute_missing", $"Falta preencher \"{name}\" na ficha técnica.", Actions.EditAttributes, "Preencher a ficha técnica"));
                }
            }

            if (category.Conditions.Count > 0 && !category.Conditions.Contains(facts.Condition))
            {
                issues.Add(Issue("condition", "condition_not_allowed", "Esta categoria não aceita a condição escolhida.", Actions.EditTerms, "Escolher a condição"));
            }
        }

        if (rules.ListingTypeRequired && facts.CategoryId is not null)
        {
            if (facts.ListingType is null)
            {
                issues.Add(Issue("listingType", "listing_type_missing", "Escolha o tipo de anúncio.", Actions.EditTerms, "Escolher o tipo"));
            }
            else if (facts.ListingTypes is { } types && types.All(t => !string.Equals(t.Id, facts.ListingType, StringComparison.Ordinal)))
            {
                issues.Add(Issue("listingType", "listing_type_unavailable", "Este tipo de anúncio não está disponível para a conta nesta categoria.", Actions.EditTerms,
                    "Escolher outro tipo"));
            }
        }

        if (facts.Condition == ListingCondition.Refurbished && rules.RefurbishedMinWarrantyDays is { } minDays && (facts.WarrantyMonths ?? 0) * 30 < minDays)
        {
            issues.Add(Issue("warranty", "warranty_too_short", $"Recondicionado exige garantia de {minDays} dias ou mais.", Actions.EditTerms, "Ajustar a garantia"));
        }

        if (facts.ManufacturingDays is { } days && rules.ManufacturingDaysMax > 0 && days > rules.ManufacturingDaysMax)
        {
            issues.Add(Issue("manufacturing", "manufacturing_too_long", $"O canal aceita prazo de fabricação de até {rules.ManufacturingDaysMax} dias.", Actions.EditTerms,
                "Ajustar o prazo"));
        }

        // MKT-06h1 CA 5: sem a resposta do canal para o conteúdo de agora, o obrigatório condicional não está conferido e a ficha não fica "Pronta". Só com o resto
        // da ficha técnica certo (com pendência local, o canal só repetiria o que a ficha já diz).
        if (rules.ConditionalNeedsChannelCheck && !facts.ChannelChecked && issues.Count == 0 && facts.Category is { DetailLoaded: true, State: ChannelCategoryState.Active }
            && facts.Sheet is { } checkedSheet && checkedSheet.Fields.Any(f => !f.Locked && f.Attribute.Has(ChannelAttributeTags.ConditionalRequired)))
        {
            issues.Add(Issue("attributes", ConditionalCheckCode, ConditionalCheckMessage, Actions.CheckChannel, "Conferir com o canal"));
        }

        foreach (var cause in facts.Causes.Where(c => c.Blocking).Take(ListingSpecLimits.MaxCauses))
        {
            var message = cause.Code == ConditionalRequiredCode && cause.AttributeId is { } attributeId
                ? ConditionalRequiredMessage(facts.Category?.Attributes.FirstOrDefault(a => a.Id == attributeId)?.Name ?? attributeId)
                : cause.Message;
            issues.Add(Issue(cause.AttributeId is null ? "category" : "attributes", "channel_check",
                message, cause.AttributeId is null ? Actions.CheckChannel : Actions.EditAttributes, cause.AttributeId is null ? "Conferir de novo" : "Corrigir a ficha técnica"));
        }

        return issues;
    }

    private static string MissingProductData(NeutralField source) => source switch
    {
        NeutralField.Brand => "Falta a marca do produto.",
        NeutralField.Barcode => "Falta o código de barras do produto.",
        NeutralField.Sku => "Falta o código (SKU) do produto.",
        NeutralField.WeightG => "Falta o peso da embalagem.",
        NeutralField.HeightCm => "Falta a altura da embalagem.",
        NeutralField.WidthCm => "Falta a largura da embalagem.",
        NeutralField.LengthCm => "Falta o comprimento da embalagem.",
        NeutralField.WarrantyMonths => "Falta a garantia do produto.",
        NeutralField.ManufacturingDays => "Falta o prazo de fabricação do produto.",
        _ => "Falta um dado do produto.",
    };

    private static DraftIssue Issue(string field, string code, string message, string action, string label) =>
        new(field, code, ListingDraftText.Line(message, ListingDraftRules.MessageMax) ?? code, action, label);
}

/// <summary>O que as pendências da ficha técnica precisam saber (MKT-06b).</summary>
public sealed record SpecIssueFacts(
    ListingSpecRules Rules, string ChannelName, string? CategoryId, SpecCategory? Category, SpecSheet? Sheet, string? Title, bool ChannelAssignsTitle, string? ListingType,
    IReadOnlyList<SpecListingType>? ListingTypes, ListingCondition Condition, int? WarrantyMonths, int? ManufacturingDays, IReadOnlyList<SpecCheckCause> Causes)
{
    /// <summary>Há conferência com o canal que vale para o conteúdo de agora (a impressão digital bate), com ou sem causas (MKT-06h1 CA 5).</summary>
    public bool ChannelChecked { get; init; }
}
