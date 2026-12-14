namespace BemAqui.Platform.Contracts;

/// <summary>Um nó da árvore de categorias de um canal no cache da plataforma (MKT-06b): sem dado de empresa.</summary>
public sealed record ChannelCategoryNode(
    string Id, string Name, string Path, string? ParentId, bool IsLeaf, bool ListingAllowed, bool CatalogOnly, string State, string? MigratedTo, bool DetailLoaded,
    DateTimeOffset UpdatedAt);

/// <summary>Valor permitido de um atributo (id e nome).</summary>
public sealed record ChannelAttributeValueInfo(string Id, string Name);

/// <summary>Atributo de uma categoria no cache (tipo neutro em texto: <c>Text</c>, <c>Number</c>, <c>NumberUnit</c>, <c>List</c>, <c>Boolean</c>).</summary>
public sealed record ChannelCategoryAttributeInfo(
    string Id, string Name, string ValueType, IReadOnlyList<string> Units, int? MaxLength, IReadOnlyList<string> Tags, IReadOnlyList<ChannelAttributeValueInfo> Values);

/// <summary>A categoria com o detalhe e os atributos (MKT-06b CA 1).</summary>
public sealed record ChannelCategoryDetail(
    ChannelCategoryNode Node, string Site, int? MaxTitleLength, int? MaxPictures, int? MaxPicturesPerVariation, int? MaxVariations, IReadOnlyList<string> Conditions,
    bool AttributesTruncated, DateTimeOffset? DetailAt, IReadOnlyList<ChannelCategoryAttributeInfo> Attributes);

/// <summary>
/// O cache de categorias dos canais, <b>só leitura</b> para as empresas (MKT-06b CA 2 e 14, R-07). O único verbo que grava é <see cref="RequestAsync"/>, que só
/// pede a leitura ao job de plataforma (um pedido por canal e categoria, coalescido entre empresas): nada que a empresa mande vira dado do cache.
/// </summary>
public interface IChannelCategoryCatalog
{
    /// <summary>Os filhos de um nó (<paramref name="parentId"/> nulo: a raiz), em ordem de nome.</summary>
    Task<IReadOnlyList<ChannelCategoryNode>> ChildrenAsync(string channel, string? parentId, CancellationToken cancellationToken = default);

    /// <summary>Busca por nome nas categorias já conhecidas (folhas primeiro), até <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<ChannelCategoryNode>> SearchAsync(string channel, string text, int limit, CancellationToken cancellationToken = default);

    /// <summary>Os nós pelos ids (os que não estão no cache ficam fora).</summary>
    Task<IReadOnlyDictionary<string, ChannelCategoryNode>> FindAsync(string channel, IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default);

    /// <summary>As categorias pelos ids, com detalhe e atributos (as que não estão no cache ficam fora).</summary>
    Task<IReadOnlyDictionary<string, ChannelCategoryDetail>> DetailsAsync(string channel, IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pede ao job de plataforma a leitura da categoria (<paramref name="categoryId"/> nulo: a raiz). Coalescido: já pedida, nada muda. Com a fila de pedidos
    /// cheia (teto global), não entra (falso) e a próxima leitura pede de novo.
    /// </summary>
    Task<bool> RequestAsync(string channel, string? categoryId, DateTimeOffset now, CancellationToken cancellationToken = default);
}

/// <summary>Um filho visto na árvore (id, nome e se é folha, quando o canal diz).</summary>
public sealed record ChannelCategoryChildWrite(string Id, string Name, bool? IsLeaf);

/// <summary>A categoria lida por inteiro, já limpa e conferida pelo job de plataforma.</summary>
public sealed record ChannelCategoryWrite(
    string Id, string Site, string Name, string Path, string? ParentId, bool IsLeaf, bool ListingAllowed, bool CatalogOnly, int? MaxTitleLength, int? MaxPictures,
    int? MaxPicturesPerVariation, int? MaxVariations, IReadOnlyList<string> Conditions);

/// <summary>Atributo lido, já limpo, com no máximo o teto de valores.</summary>
public sealed record ChannelCategoryAttributeWrite(
    string Id, string Name, string ValueType, IReadOnlyList<string> Units, int? MaxLength, IReadOnlyList<string> Tags, IReadOnlyList<ChannelAttributeValueInfo> Values);

/// <summary>
/// A escrita do cache de categorias (MKT-06b CA 1 a 3, R-07): <b>só o job de plataforma</b> usa (o teste de arquitetura confere). Nunca recebe resposta de conta
/// de empresa: o job lê o canal com a credencial do aplicativo. Não abre banco de empresa.
/// </summary>
public interface IChannelCategoryCacheWriter
{
    /// <summary>Canais com pedido devido agora.</summary>
    Task<IReadOnlyList<string>> ChannelsDueAsync(DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Reserva até <paramref name="max"/> pedidos devidos do canal (dois trabalhadores nunca pegam o mesmo). Nulo na lista = a raiz.</summary>
    Task<IReadOnlyList<string?>> ClaimAsync(string channel, int max, TimeSpan lease, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Grava os filhos de um nó (a raiz com <paramref name="parentId"/> nulo); o que já existe só tem nome e posição atualizados.</summary>
    Task SaveChildrenAsync(
        string channel, string site, string? parentId, string parentPath, IReadOnlyList<ChannelCategoryChildWrite> children, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>Grava a categoria lida por inteiro e troca os atributos dela; <paramref name="truncated"/>: passou do teto e gravou-se só o teto.</summary>
    Task SaveCategoryAsync(
        string channel, ChannelCategoryWrite category, IReadOnlyList<ChannelCategoryAttributeWrite> attributes, bool truncated, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>A categoria sumiu ou deixou de aceitar anúncio no canal: fica "Migrada para {nova}" (<paramref name="migratedTo"/>) ou "Não aceita mais anúncios".</summary>
    Task MarkGoneAsync(string channel, string categoryId, string? migratedTo, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>O pedido foi atendido: sai da fila.</summary>
    Task DoneAsync(string channel, string? categoryId, CancellationToken cancellationToken = default);

    /// <summary>O pedido falhou: volta em <paramref name="retryAt"/> com o código (lista fixa); com <paramref name="drop"/>, sai da fila.</summary>
    Task FailAsync(string channel, string? categoryId, string code, DateTimeOffset retryAt, bool drop, CancellationToken cancellationToken = default);
}
