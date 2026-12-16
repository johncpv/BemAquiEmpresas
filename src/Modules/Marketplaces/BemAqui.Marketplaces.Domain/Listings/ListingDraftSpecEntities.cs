using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Valor da ficha técnica gravado (<c>marketplaces.listing_draft_attributes</c>, MKT-06b): só o que a pessoa escolheu ("Digitado") ou o que veio de outra ficha
/// ("Lembrado"). O que vem do produto é calculado na hora e não é gravado: muda sozinho quando o produto muda. Auditado.
/// </summary>
[DocumentName("Ficha técnica do anúncio")]
public sealed class ListingDraftSpecValue : Entity, IAuditable
{
    public const string DraftAttributeIndex = "ux_listing_draft_attributes_draft_attribute";

    public Guid DraftId { get; private set; }

    public string AttributeId { get; private set; } = string.Empty;

    public string? ValueId { get; private set; }

    public string? Value { get; private set; }

    public string? Unit { get; private set; }

    public AttributeValueOrigin Origin { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static ListingDraftSpecValue Create(Guid draftId, string attributeId, string? valueId, string? value, string? unit, AttributeValueOrigin origin, DateTimeOffset at) =>
        new()
        {
            DraftId = draftId,
            AttributeId = attributeId,
            ValueId = valueId,
            Value = ListingDraftText.Line(value, ListingSpecLimits.ValueMax),
            Unit = ListingDraftText.Line(unit, ListingSpecLimits.UnitMax),
            Origin = origin,
            UpdatedAt = at,
        };

    /// <summary>A pessoa mudou o valor: vira "Digitado" (CA 8) e não volta sozinho. Sem mudança, nada (falso).</summary>
    public bool Set(string? valueId, string? value, string? unit, DateTimeOffset at)
    {
        var cleanValue = ListingDraftText.Line(value, ListingSpecLimits.ValueMax);
        var cleanUnit = ListingDraftText.Line(unit, ListingSpecLimits.UnitMax);
        if (ValueId == valueId && Value == cleanValue && Unit == cleanUnit && Origin == AttributeValueOrigin.Typed)
        {
            return false;
        }

        ValueId = valueId;
        Value = cleanValue;
        Unit = cleanUnit;
        Origin = AttributeValueOrigin.Typed;
        UpdatedAt = at;
        return true;
    }

    public SpecStoredValue ToStored() => new(AttributeId, ValueId, Value, Unit, Origin);
}

/// <summary>
/// Memória de categoria (<c>marketplaces.category_memory</c>, MKT-06b CA 6): por conta, a categoria do ERP → a última categoria do canal usada, quando e por quem.
/// Auditada.
/// </summary>
[DocumentName("Memória de categoria do canal")]
public sealed class CategoryMemory : Entity, IAuditable
{
    public const string AccountCategoryIndex = "ux_category_memory_account_category";

    public Guid AccountId { get; private set; }

    public Guid ErpCategoryId { get; private set; }

    public string ChannelCategoryId { get; private set; } = string.Empty;

    public DateTimeOffset UsedAt { get; private set; }

    public Guid? UsedBy { get; private set; }

    public static CategoryMemory Create(Guid accountId, Guid erpCategoryId, string channelCategoryId, Guid? by, DateTimeOffset at) =>
        new() { AccountId = accountId, ErpCategoryId = erpCategoryId, ChannelCategoryId = channelCategoryId, UsedBy = by, UsedAt = at };

    /// <summary>Lembra a categoria escolhida agora. A mesma de antes não muda a linha (nada a auditar).</summary>
    public bool Remember(string channelCategoryId, Guid? by, DateTimeOffset at)
    {
        if (ChannelCategoryId == channelCategoryId)
        {
            return false;
        }

        ChannelCategoryId = channelCategoryId;
        UsedBy = by;
        UsedAt = at;
        return true;
    }
}

/// <summary>O que uma leitura por conta do canal guardou para a ficha (MKT-06b): sugestões pelo título, tipos de anúncio da conta e a conferência com o canal.</summary>
public enum ListingDraftReadKind
{
    Suggestions,
    ListingTypes,
    Check,

    /// <summary>MKT-06d CA 2: a tarifa estimada pelo canal por tipo de anúncio, para o preço e a categoria da prévia.</summary>
    Fees,

    /// <summary>MKT-06d CA 7: os anúncios que a conferência achou quando pode haver anúncio em dobro ("Ver no canal").</summary>
    Matches,

    /// <summary>MKT-06f: o conteúdo que o ERP publicou (ou trouxe do canal) e a impressão digital do produto na publicação, para "o que muda no canal".</summary>
    Published,

    /// <summary>MKT-06f CA 1 e 4: o conteúdo lido do canal (limpo) e as travas do anúncio (<c>EditRules</c>).</summary>
    ChannelContent,
}

/// <summary>
/// Resultado de uma leitura <b>por conta</b> do canal para uma ficha (<c>marketplaces.listing_draft_channel_reads</c>, MKT-06b CA 4b, 11 e 12): uma linha por
/// (ficha, tipo). Nunca vai ao cache comum da plataforma (R-07): é desta conta e desta ficha. <see cref="InputKey"/> diz para o que a leitura vale (o título,
/// a categoria ou o conteúdo conferido); mudou, a leitura não vale mais. Só texto já limpo; não é auditada (é cópia do canal, regravada a cada leitura).
/// </summary>
public sealed class ListingDraftChannelRead : Entity
{
    public const string DraftKindIndex = "ux_listing_draft_channel_reads_draft_kind";
    public const int InputKeyMax = 64;
    public const int DataMax = 60_000;

    public Guid DraftId { get; private set; }

    public ListingDraftReadKind Kind { get; private set; }

    public string InputKey { get; private set; } = string.Empty;

    /// <summary>O resultado em JSON pequeno e fechado (lido e conferido em C#; nada de consulta dentro dele).</summary>
    public string Data { get; private set; } = "[]";

    public DateTimeOffset ReadAt { get; private set; }

    public static ListingDraftChannelRead Create(Guid draftId, ListingDraftReadKind kind, string inputKey, string data, DateTimeOffset at) =>
        new() { DraftId = draftId, Kind = kind, InputKey = inputKey, Data = data, ReadAt = at };

    public void Replace(string inputKey, string data, DateTimeOffset at)
    {
        InputKey = inputKey;
        Data = data;
        ReadAt = at;
    }
}
