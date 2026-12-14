using BemAqui.SharedKernel;

namespace BemAqui.Platform.Domain;

/// <summary>
/// Categoria de um canal de venda no cache da plataforma (<c>catalog.channel_categories</c>, MKT-06b CA 1, R-07): o que o canal publica para todos, <b>sem
/// nenhum dado de empresa</b>. Escrita só pelo job de plataforma <c>channel.categories</c>, com a credencial do aplicativo, nunca a partir da resposta de uma conta
/// de empresa; as empresas só leem. Textos já limpos e cortados. <see cref="DetailAt"/> nulo: o nó só foi visto na árvore (o detalhe e os atributos vêm depois).
/// </summary>
public sealed class ChannelCategory : Entity
{
    public const string KeyIndex = "ux_channel_categories_channel_category";
    public const int ChannelMax = 32;
    public const int SiteMax = 16;
    public const int IdMax = 40;
    public const int NameMax = 120;
    public const int PathMax = 600;
    public const int StateMax = 16;

    public required string Channel { get; init; }

    public required string CategoryId { get; init; }

    public string Site { get; set; } = string.Empty;

    public string? ParentId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>O caminho completo para a tela ("Casa > Ferramentas > Furadeiras").</summary>
    public string Path { get; set; } = string.Empty;

    public bool IsLeaf { get; set; }

    public bool ListingAllowed { get; set; }

    /// <summary>Domínio só de catálogo (P6-03): a ficha não publica nela.</summary>
    public bool CatalogOnly { get; set; }

    public int? MaxTitleLength { get; set; }

    public int? MaxPictures { get; set; }

    public int? MaxPicturesPerVariation { get; set; }

    public int? MaxVariations { get; set; }

    /// <summary>Condições que a categoria aceita, em nome neutro (<c>New</c>, <c>Used</c>, <c>Refurbished</c>); vazio = o canal não restringe.</summary>
    public string[] Conditions { get; set; } = [];

    /// <summary><c>Active</c>, <c>Migrated</c> ("Migrada para {nova}") ou <c>Disabled</c> ("Não aceita mais anúncios").</summary>
    public string State { get; set; } = "Active";

    public string? MigratedTo { get; set; }

    /// <summary>A categoria tinha mais atributos (ou valores) que o teto: gravou-se só o teto (CA 1).</summary>
    public bool AttributesTruncated { get; set; }

    public DateTimeOffset ListedAt { get; set; }

    public DateTimeOffset? DetailAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Atributo de uma categoria no cache da plataforma (<c>catalog.channel_category_attributes</c>, MKT-06b CA 1): id, nome, tipo neutro, unidades, tamanho
/// máximo, etiquetas de lista fechada e até 500 valores permitidos (ids e nomes em paralelo). Sem dado de empresa.
/// </summary>
public sealed class ChannelCategoryFeature : Entity
{
    public const string KeyIndex = "ux_channel_category_attributes_key";
    public const int TypeMax = 16;

    public required string Channel { get; init; }

    public required string CategoryId { get; init; }

    public required string AttributeId { get; init; }

    public string Name { get; set; } = string.Empty;

    public string ValueType { get; set; } = "Text";

    public string[] Units { get; set; } = [];

    public int? MaxLength { get; set; }

    public string[] Tags { get; set; } = [];

    public string[] ValueIds { get; set; } = [];

    public string[] ValueNames { get; set; } = [];

    /// <summary>Ordem do canal (a tela mostra nessa ordem, obrigatórios primeiro).</summary>
    public int Position { get; set; }
}

/// <summary>
/// Pedido de leitura de uma categoria (<c>catalog.channel_category_requests</c>, MKT-06b CA 2): <b>um</b> por (canal, categoria), coalescido entre empresas pelo
/// índice único; a raiz da árvore usa <see cref="RootKey"/>. Só canal, id e controle da execução: nunca empresa nem conta.
/// </summary>
public sealed class ChannelCategoryRequest : Entity
{
    public const string KeyIndex = "ux_channel_category_requests_key";

    /// <summary>A raiz da árvore do canal (fora da forma de id de categoria: nunca colide).</summary>
    public const string RootKey = "~root";

    public const int ErrorMax = 40;

    public required string Channel { get; init; }

    public required string CategoryId { get; init; }

    public DateTimeOffset RequestedAt { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }

    public DateTimeOffset? RunningUntil { get; set; }

    public int Attempts { get; set; }

    public string? LastError { get; set; }

    /// <summary>
    /// A empresa que abriu o pedido (revisão M1): só para o teto de pedidos pendentes por empresa, para uma empresa não esgotar a fila e a cota do aplicativo das
    /// outras. Nulo: pedido vindo do canal (sugestão) ou da plataforma. Nunca é lido pelo job nem vai ao cache.
    /// </summary>
    public Guid? TenantId { get; set; }
}
