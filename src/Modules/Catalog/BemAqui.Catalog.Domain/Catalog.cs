using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Catalog.Domain;

/// <summary>
/// Categoria de produto (<c>catalog_products.categories</c>, CAT-01 CA 14): nome, pai opcional, ordem e, opcionalmente, margem ou markup padrão
/// (um dos dois). Todo produto tem uma; a "Geral" (<c>seed_key = geral</c>) é a padrão. Com produto, não é excluída, só desativada.
/// </summary>
public sealed class ProductCategory : Entity, IAuditable, ISoftDeletable
{
    public const string GeneralSeedKey = "geral";

    public string Name { get; set; } = string.Empty;

    public Guid? ParentId { get; set; }

    public int SortOrder { get; set; }

    /// <summary>Margem sobre o preço, em % (<c>numeric(9,4)</c>); exclusiva com o markup.</summary>
    public decimal? DefaultMarginPercent { get; set; }

    /// <summary>Markup sobre o custo, em % (<c>numeric(9,4)</c>); exclusivo com a margem.</summary>
    public decimal? DefaultMarkupPercent { get; set; }

    public bool IsActive { get; set; } = true;

    public string? SeedKey { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public bool IsDeleted { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public void MarkDeleted(DateTimeOffset at)
    {
        IsDeleted = true;
        DeletedAt = at;
        IsActive = false;
    }
}

/// <summary>
/// Produto vendável (<c>catalog_products.products</c>, CAT-01): um por item do Estoque (o Estoque segue dono de unidade, NCM, custo e saldo; o
/// Catálogo é dono do nome de venda, da foto, dos códigos de barras e do preço). <b>Grade:</b> o pai agrupa; cada variação é um produto com
/// item, código de barras e preço próprios, <see cref="VariantOfProductId"/> apontando para o pai e os <see cref="VariantAttributes"/>
/// (ex.: Cor = Azul, Tamanho = M). Nome, categoria e foto da variação vêm do pai (CA 16). Pai com variação não é vendido: vende-se a variação.
/// </summary>
[DocumentName("Produto")]
public sealed class Product : Entity, IAuditable, ISoftDeletable, IConcurrencyVersioned
{
    private string _saleName = string.Empty;
    private string? _plu;

    public Guid ItemId { get; set; }

    public Guid CategoryId { get; set; }

    public string SaleName
    {
        get => _saleName;
        set { _saleName = value; SearchText = BuildSearch(); }
    }

    /// <summary>Nome de venda e PLU em minúsculas e sem acento, para a busca por trecho com pg_trgm (CA 12 e 13).</summary>
    public string SearchText { get; private set; } = string.Empty;

    public bool SellablePos { get; set; } = true;

    public bool SellableOnline { get; set; }

    /// <summary>Vendido por peso na balança (usa o PLU).</summary>
    public bool IsWeighable { get; set; }

    /// <summary>Código curto da balança (1 a 6 dígitos), único entre os não excluídos.</summary>
    public string? Plu
    {
        get => _plu;
        set { _plu = value; SearchText = BuildSearch(); }
    }

    public Guid? VariantOfProductId { get; set; }

    /// <summary>Atributos da variação (jsonb), na ordem da grade: nome → valor.</summary>
    public Dictionary<string, string>? VariantAttributes { get; set; }

    /// <summary>Pai de grade (tem ao menos uma variação não excluída): não é vendido nem achado pela consulta rápida.</summary>
    public bool HasVariants { get; set; }

    /// <summary>
    /// Kit (CAT-09): vendido como conjunto dos componentes (<see cref="KitComponent"/>); a venda baixa os componentes e o item do kit não tem estoque
    /// próprio. Sem grade e sem venda por peso.
    /// </summary>
    public bool IsKit { get; set; }

    /// <summary>Marca (CAT-10a, P6-09): da tabela de marcas; null com <see cref="BrandNone"/> falso = não informada. Na variação, vale a do pai.</summary>
    public Guid? BrandId { get; set; }

    /// <summary>"Sem marca" escolhido de propósito (não é marca cadastrada).</summary>
    public bool BrandNone { get; set; }

    /// <summary>Peso bruto da embalagem para envio, em gramas inteiros (CAT-10a). Os quatro campos da embalagem vêm juntos ou nenhum.</summary>
    public int? PackageWeightG { get; set; }

    /// <summary>Altura da embalagem em cm (<c>numeric(7,1)</c>).</summary>
    public decimal? PackageHeightCm { get; set; }

    /// <summary>Largura da embalagem em cm (<c>numeric(7,1)</c>).</summary>
    public decimal? PackageWidthCm { get; set; }

    /// <summary>Comprimento da embalagem em cm (<c>numeric(7,1)</c>).</summary>
    public decimal? PackageLengthCm { get; set; }

    /// <summary>Prazo de fabricação em dias (0 = pronto na hora; <c>smallint</c>); null = não informado.</summary>
    public short? ManufacturingDays { get; set; }

    /// <summary>Descrição de venda em texto simples (até 5.000 caracteres), nunca interpretada como HTML. Na variação, vale a do pai.</summary>
    public string? SaleDescription { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; init; }

    public bool IsDeleted { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public uint Version { get; set; }

    public void MarkDeleted(DateTimeOffset at)
    {
        IsDeleted = true;
        DeletedAt = at;
        IsActive = false;
    }

    private string BuildSearch() => BemAqui.SharedKernel.SearchText.Normalize(_saleName + (_plu is null ? string.Empty : " " + _plu));
}

/// <summary>
/// Marca (<c>catalog_products.brands</c>, CAT-10a, P6-09): tabela simples por empresa, criada no próprio campo do produto. Nome único entre as não
/// excluídas sem diferença de maiúsculas, acentos e espaços (<see cref="NormalizedName"/>). Com produto, não é excluída, só desativada; desativada
/// não aparece para escolha nova, mas continua nos produtos.
/// </summary>
[DocumentName("Marca")]
public sealed class Brand : Entity, IAuditable, ISoftDeletable
{
    private string _name = string.Empty;

    public string Name
    {
        get => _name;
        set { _name = value; NormalizedName = BrandRules.Normalize(value); }
    }

    public string NormalizedName { get; private set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; init; }

    public bool IsDeleted { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public void MarkDeleted(DateTimeOffset at)
    {
        IsDeleted = true;
        DeletedAt = at;
        IsActive = false;
    }
}

/// <summary>
/// Código de barras do produto (<c>catalog_products.product_barcodes</c>, CA 5 a 7): vários por produto, cada um com a quantidade da embalagem
/// (<c>numeric(18,4)</c>; 1 na unidade, 12 na caixa com 12). GTIN único no tenant, com o dígito verificador conferido.
/// </summary>
public sealed class ProductBarcode : Entity, IAuditable
{
    public Guid ProductId { get; init; }

    public string Gtin { get; init; } = string.Empty;

    public decimal PackQuantity { get; init; } = 1m;

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// Canal da tabela de preço (CAT-03a): PDV, loja virtual, delivery, venda direta (orçamento e pedido do ERP), marketplace (reservado ao MKT-00)
/// e aplicativo conectado (por aplicativo).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<PriceChannel>))]
public enum PriceChannel
{
    Pos,
    Online,
    Delivery,
    DirectSale,
    Marketplace,
    ConnectedApp,
}

/// <summary>Tipo da tabela (CAT-03a): a padrão ("Balcão"), por canal, por cliente ou promoção com vigência.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PriceListKind>))]
public enum PriceListKind
{
    Default,
    Channel,
    Customer,
    Promotion,
}

/// <summary>
/// Regra da tabela (CAT-03a): preço próprio por produto (<c>Fixed</c>), derivada de outra tabela com ± % ou ± R$ (<c>BaseList</c>, calculada na
/// leitura, acompanha a base) ou pelo custo de referência com margem (<c>ReferenceCost</c>, gerada sob confirmação, não muda sozinha).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<PriceRuleKind>))]
public enum PriceRuleKind
{
    Fixed,
    BaseList,
    ReferenceCost,
}

/// <summary>
/// Tabela de preço (<c>catalog_products.price_lists</c>, CA 8 e CAT-03a). A padrão "Balcão" (<c>seed_key = balcao</c>) nasce no primeiro uso; as
/// outras são de canal, cliente ou promoção, com vigência opcional e regra (fixa, derivada da base ou pelo custo). <see cref="Version"/> sobe a cada
/// mudança de preço efetivo (o aparelho informa a versão em que vendeu; a derivada sobe junto com a base); a gravação trava a linha da tabela
/// (<c>FOR UPDATE</c>), então duas mudanças simultâneas não perdem versão.
/// </summary>
public sealed class PriceList : Entity, IAuditable
{
    public const string DefaultSeedKey = "balcao";

    public string Name { get; set; } = string.Empty;

    public PriceListKind Kind { get; set; } = PriceListKind.Channel;

    /// <summary>Loja da tabela (canal PDV); null = todas.</summary>
    public Guid? StoreId { get; set; }

    public PriceChannel Channel { get; set; } = PriceChannel.Pos;

    /// <summary>Promoção de todos os canais (CAT-03a); nas outras, falso.</summary>
    public bool AllChannels { get; set; }

    /// <summary>Aplicativo da tabela (canal <see cref="PriceChannel.ConnectedApp"/>): o aplicativo, não a conexão (reconectar não perde a tabela).</summary>
    public Guid? AppId { get; set; }

    public DateOnly? ValidFrom { get; set; }

    public DateOnly? ValidTo { get; set; }

    public PriceRuleKind RuleKind { get; set; } = PriceRuleKind.Fixed;

    /// <summary>Tabela base da derivada (<see cref="PriceRuleKind.BaseList"/>).</summary>
    public Guid? BaseListId { get; set; }

    /// <summary>Acréscimo (+) ou desconto (−) em % sobre a base (<c>numeric(9,4)</c>); exclusivo com <see cref="AdjustAmount"/>.</summary>
    public decimal? AdjustPct { get; set; }

    /// <summary>Acréscimo (+) ou desconto (−) em R$ sobre a base (<c>numeric(18,2)</c>); exclusivo com <see cref="AdjustPct"/>.</summary>
    public decimal? AdjustAmount { get; set; }

    /// <summary>Margem de contribuição da tabela pelo custo (<see cref="PriceRuleKind.ReferenceCost"/>), em % (<c>numeric(9,4)</c>).</summary>
    public decimal? MarginPct { get; set; }

    /// <summary>Arredondamento do preço calculado (derivada e pelo custo); nunca do preço digitado.</summary>
    public PriceRounding Rounding { get; set; } = PriceRounding.Cent;

    public long Version { get; private set; }

    public bool IsDefault { get; init; }

    public bool IsActive { get; set; } = true;

    public string? SeedKey { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public long Bump() => ++Version;
}

/// <summary>
/// Cliente → tabela (<c>catalog_products.customer_price_lists</c>, CAT-03a): um cliente tem no máximo uma tabela do tipo Cliente. A chave é o
/// <c>party_id</c> (o Parties não depende do Catálogo); o cliente é conferido pelo contrato <c>IParties</c>.
/// </summary>
public sealed class CustomerPriceList : Entity, IAuditable
{
    public Guid PartyId { get; init; }

    public Guid PriceListId { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? CreatedBy { get; init; }
}

/// <summary>Preço de um produto numa tabela (<c>catalog_products.price_list_items</c>, CA 8): <c>numeric(18,2)</c>; a faixa de quantidade é da Fase 12.</summary>
public sealed class PriceListItem : Entity, IAuditable
{
    public Guid PriceListId { get; init; }

    public Guid ProductId { get; init; }

    public decimal Price { get; set; }

    /// <summary>A partir de quantas unidades vale (atacado, Fase 12); 1 nesta story.</summary>
    public decimal MinQuantity { get; init; } = 1m;

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }

    /// <summary>
    /// Exceção da regra (CAT-03a): preço fixo numa tabela derivada (vence a base) ou digitado numa tabela pelo custo (a geração não sobrescreve).
    /// Falso nas linhas geradas pelo custo; irrelevante nas tabelas fixas.
    /// </summary>
    public bool IsException { get; set; }
}

/// <summary>
/// Histórico do preço (<c>catalog_products.price_changes</c>, CA 8): preço anterior (null = sem preço), novo, a versão da tabela depois da
/// mudança, quem e quando. Só inclusão; nunca alterado.
/// </summary>
public sealed class PriceChange : Entity
{
    public Guid PriceListId { get; init; }

    public Guid ProductId { get; init; }

    public decimal? PreviousPrice { get; init; }

    public decimal NewPrice { get; init; }

    public long ListVersion { get; init; }

    public DateTimeOffset ChangedAt { get; init; }

    public Guid? ChangedBy { get; init; }
}
