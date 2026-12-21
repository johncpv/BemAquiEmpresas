using BemAqui.SharedKernel;

namespace BemAqui.Catalog.Contracts;

/// <summary>
/// Produto vendável para o núcleo de vendas (VND-01), o modelo de leitura do caixa (OFF-01) e a loja virtual (CAT-01, ADR 0006): o Catálogo é
/// o dono; os outros módulos só leem por aqui.
/// <list type="bullet">
/// <item><c>ProductId</c>: o produto que se vende. Numa grade, é a variação (cada variação é um produto com item, código de barras e preço
/// próprios).</item>
/// <item><c>ParentProductId</c>: o produto pai da grade; null quando o produto não é variação.</item>
/// <item><c>Description</c>: o nome de venda (na variação, o nome do pai com os atributos, ex.: "Camiseta básica Azul M").</item>
/// <item><c>UnitId</c> e <c>UnitCode</c>: a unidade de estoque do item (o Estoque é o dono).</item>
/// <item><c>ItemId</c>: o item de estoque ligado (<c>inventory.items</c>), por onde a venda baixa o saldo.</item>
/// <item><c>Price</c>: o preço vigente na tabela padrão (<c>numeric(18,2)</c>); null = produto ainda sem preço (não vendável no caixa).</item>
/// <item><c>PriceListId</c> e <c>PriceListVersion</c>: a tabela padrão e a versão em que o preço foi lido (o aparelho informa a versão em que
/// vendeu).</item>
/// <item><c>IsActive</c>: falso para produto desativado ou excluído (a resolução por id devolve mesmo assim: venda antiga continua mostrando o
/// produto).</item>
/// <item><c>IsWeighable</c> e <c>Plu</c>: vendido por peso na balança e o código curto da balança.</item>
/// <item><c>Brand</c> e <c>BrandNone</c> (CAT-10a): o nome da marca (na variação, a do pai) e se "Sem marca" foi escolhido de propósito.</item>
/// <item><c>Package</c>: a embalagem para envio já resolvida (na variação sem a sua, a do pai); null = não informada.</item>
/// <item><c>ManufacturingDays</c>: prazo de fabricação em dias (0 = pronto); null = não informado. <c>SaleDescription</c>: texto simples, do pai na
/// variação; nunca HTML.</item>
/// <item><c>CategoryId</c> e <c>CategoryName</c> (MKT-06b): a categoria do produto no ERP (na variação, a do pai), para a memória de categoria do canal.
/// <c>Gtin</c> (MKT-06b): o código de barras da unidade (o de embalagem 1, senão o primeiro); null = sem código.</item>
/// </list>
/// </summary>
public sealed record SellableProduct(
    Guid ProductId,
    Guid? ParentProductId,
    string Description,
    Guid UnitId,
    string UnitCode,
    Guid ItemId,
    decimal? Price,
    Guid PriceListId,
    long PriceListVersion,
    bool IsActive,
    bool IsWeighable,
    string? Plu,
    string? Brand = null,
    bool BrandNone = false,
    SellablePackage? Package = null,
    int? ManufacturingDays = null,
    string? SaleDescription = null,
    Guid? CategoryId = null,
    string? CategoryName = null,
    string? Gtin = null);

/// <summary>Embalagem para envio do produto (CAT-10a): peso bruto em gramas e medidas em cm.</summary>
public sealed record SellablePackage(int WeightG, decimal HeightCm, decimal WidthCm, decimal LengthCm);

/// <summary>
/// Leitura dos produtos vendáveis (CAT-01, contrato com a VND-01). Só produto ligado a item de estoque: o pai de uma grade não é vendável (vende-se
/// a variação) e fica fora das respostas. A resolução por id inclui inativos e excluídos, com <c>IsActive</c> falso.
/// </summary>
public interface ISellableProducts
{
    /// <summary>O produto ou a variação pelo id; null se não existe ou é o pai de uma grade.</summary>
    Task<SellableProduct?> FindAsync(Guid productId, CancellationToken cancellationToken = default);

    /// <summary>Lote de ids numa consulta só; os que não existem (ou são pais de grade) ficam fora da lista.</summary>
    Task<IReadOnlyList<SellableProduct>> FindManyAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Item de estoque de cada produto vendável (PDV-05: o saldo da loja desce ao caixa por produto). Pelos produtos (<paramref name="productIds"/>)
    /// ou pelos itens (<paramref name="itemIds"/>, os que tiveram movimento); o outro filtro fica nulo. Sem preço nem nome: só o par.
    /// </summary>
    Task<IReadOnlyList<ProductItemLink>> ItemLinksAsync(IReadOnlyCollection<Guid>? productIds, IReadOnlyCollection<Guid>? itemIds, CancellationToken cancellationToken = default);
}

/// <summary>Como o produto foi achado na consulta rápida (CAT-01 CA 12).</summary>
public enum CatalogLookupMatch
{
    Gtin,
    Plu,
    Name,
}

/// <summary>
/// Resultado da consulta rápida (CA 12): o produto vendável, como achou e, pelo GTIN de embalagem, a quantidade da embalagem
/// (<c>numeric(18,4)</c>; 1 na unidade). O preço é o da tabela pedida (ou da padrão).
/// </summary>
public sealed record CatalogLookupHit(SellableProduct Product, CatalogLookupMatch Match, string? Gtin, decimal PackQuantity);

/// <summary>
/// Consulta rápida do caixa e da retaguarda (CAT-01 CA 12 e 13): por GTIN (inclusive o da embalagem), por PLU da balança ou por trecho do
/// nome. Só produtos ativos e vendáveis. <paramref name="priceListId"/> nulo = tabela padrão.
/// </summary>
public interface ICatalogLookup
{
    Task<CatalogLookupHit?> ByGtinAsync(string gtin, Guid? priceListId = null, CancellationToken cancellationToken = default);

    Task<CatalogLookupHit?> ByPluAsync(string plu, Guid? priceListId = null, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CatalogLookupHit>> SearchAsync(string term, int limit = 20, Guid? priceListId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Vitrine da API de integração (INT-03 CA 4 e 5): produtos ativos e vendáveis por página (a partir de 1, até 100 por página), filtrados pelo
    /// trecho do nome, pelo GTIN ou pelo código interno; preço da tabela padrão. Nunca custo nem margem.
    /// </summary>
    Task<CatalogListingPage> ListAsync(string? term, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>Um produto ativo e vendável da vitrine (INT-03); inativo, excluído ou pai de grade: null.</summary>
    Task<CatalogListing?> ListingAsync(Guid productId, CancellationToken cancellationToken = default);
}

/// <summary>Produto da vitrine: o vendável, o código interno do item e o GTIN da unidade (sem embalagem), quando houver.</summary>
public sealed record CatalogListing(SellableProduct Product, string? Code, string? Gtin);

/// <summary>Página da vitrine e o total do filtro.</summary>
public sealed record CatalogListingPage(IReadOnlyList<CatalogListing> Items, int Total);

/// <summary>
/// Quem usa um produto (CAT-01, regra "produto com venda não é apagado, só desativado"): a venda (VND-01) implementa. Em uso, o produto não é
/// excluído; responde 409 <c>product_in_use</c> e a tela oferece "Desativar".
/// </summary>
public interface IProductUsageProvider
{
    /// <summary>Descrição curta do uso ("vendas") ou null se não usa.</summary>
    Task<string?> UsageAsync(Guid productId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Item de estoque pelo código de barras (PRC-00: a busca do orçamento acha o item pelo GTIN do produto). Só leitura, sem preço nem tabela
/// (o <see cref="ICatalogLookup"/> cria a tabela padrão no primeiro uso; este não grava nada). Só produtos ativos e vendáveis; GTIN que não
/// existe devolve lista vazia.
/// </summary>
public interface IProductBarcodes
{
    Task<IReadOnlyList<Guid>> ItemIdsByGtinAsync(string gtin, CancellationToken cancellationToken = default);
}

/// <summary>
/// Situação do catálogo para o cartão "Primeiros passos" (PERF-04, passo "Importar produtos"): o passo se conclui pelo dado, quando o
/// tenant já tem algum produto cadastrado (pela importação da CAT-02 ou à mão).
/// </summary>
public interface ICatalogStatus
{
    Task<bool> HasProductsAsync(CancellationToken cancellationToken = default);
}

/// <summary>Produto criado, alterado, desativado, excluído ou com código de barras novo: o modelo de leitura do caixa (OFF-01) recarrega.</summary>
public sealed record ProductChanged(Guid ProductId) : IIntegrationEvent;

/// <summary>
/// Preço mudou numa tabela (CA 8): anterior (null = sem preço), novo e a versão da tabela depois da mudança. Sem dado pessoal.
/// </summary>
public sealed record PriceChanged(Guid PriceListId, Guid ProductId, decimal? PreviousPrice, decimal NewPrice, long Version, DateTimeOffset At) : IIntegrationEvent;

/// <summary>
/// A tabela inteira foi reprecificada de uma vez (CAT-03a, revisão de segurança A1): mudança da regra da derivada, cascata da base, geração pelo
/// custo, desativação ou reativação. Um evento por tabela em vez de um <see cref="PriceChanged"/> por produto; o histórico continua por produto.
/// Quem consome relê a tabela inteira da fonte (o caixa das lojas dela).
/// </summary>
public sealed record PriceListRepriced(Guid PriceListId, long Version) : IIntegrationEvent;

/// <summary>
/// Tabela de preço para os seletores dos outros módulos (PDV-01: a tabela padrão da loja). <c>ForStores</c> (CAT-03a CA 11): a padrão e as de canal
/// de loja (PDV, Delivery, Loja virtual); tabela de cliente, promoção, venda direta e aplicativo não servem de tabela da loja. <c>IsMarketplace</c> (MKT-00h):
/// tabela de canal Marketplace, que pode ser a tabela da conta do canal; <c>IsPromotion</c>: promoção (vale para todas as contas do canal).
/// </summary>
public sealed record PriceListOption(
    Guid Id, string Name, bool IsActive, bool IsDefault, bool ForStores = true, bool IsMarketplace = false, bool IsPromotion = false, DateOnly? ValidFrom = null,
    DateOnly? ValidTo = null)
{
    /// <summary>Ativa e dentro da vigência no dia dado (MKT-00h, revisão A3).</summary>
    public bool IsCurrentOn(DateOnly day) => IsActive && (ValidFrom is null || ValidFrom <= day) && (ValidTo is null || ValidTo >= day);
}

/// <summary>
/// Tabelas de preço para os outros módulos (PDV-01 CA 2): a loja guarda só o id. A padrão ("Balcão") nasce no primeiro uso, como na CAT-01.
/// </summary>
public interface IPriceLists
{
    /// <summary>As ativas que servem de tabela da loja (a padrão e as de canal de loja, CAT-03a CA 11), a padrão primeiro. Cria a "Balcão" se ainda não existe.</summary>
    Task<IReadOnlyList<PriceListOption>> ActiveAsync(CancellationToken cancellationToken = default);

    /// <summary>Por id, inclusive inativas.</summary>
    Task<IReadOnlyList<PriceListOption>> FindAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>A tabela padrão ("Balcão"), criada no primeiro uso.</summary>
    Task<PriceListOption> DefaultAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// As ativas que podem ser a tabela de uma conta de canal (MKT-00h CA 4): a padrão (escolhida de forma explícita) e as de canal Marketplace, a padrão primeiro.
    /// A tabela não sabe qual conta a usa: quem guarda a escolha é o módulo de canais.
    /// </summary>
    Task<IReadOnlyList<PriceListOption>> ForMarketplaceAsync(CancellationToken cancellationToken = default);
}

/// <summary>Código de barras do produto para o caixa (OFF-01): GTIN e a quantidade da embalagem (<c>numeric(18,4)</c>; 1 na unidade).</summary>
public sealed record PosFeedBarcode(string Gtin, decimal PackQuantity);

/// <summary>Preço do produto numa tabela (OFF-01): <c>numeric(18,2)</c> e a versão da tabela no momento da leitura.</summary>
public sealed record PosFeedPrice(Guid PriceListId, decimal Price, long PriceListVersion);

/// <summary>
/// Produto como desce para o caixa (OFF-01 CA 10): o que o aparelho precisa para vender e nada mais. <b>Sem custo e sem margem</b> (CA 12): o
/// contrato não os tem, então não há como descerem. <c>SellableAtPos</c> é falso para produto desativado, excluído, fora do canal do caixa ou pai
/// de grade (o aparelho recebe como removido). <c>Prices</c> traz só as tabelas pedidas que têm preço para o produto. <c>Code</c> (PDV-17) é o código
/// interno do item de estoque, para o operador achar o produto por ele quando a etiqueta não lê.
/// </summary>
public sealed record PosFeedProduct(
    Guid ProductId,
    Guid? ParentProductId,
    string Description,
    string UnitCode,
    Guid ItemId,
    bool IsWeighable,
    string? Plu,
    bool SellableAtPos,
    IReadOnlyList<PosFeedBarcode> Barcodes,
    IReadOnlyList<PosFeedPrice> Prices,
    string? Code = null);

/// <summary>
/// Fonte do modelo de leitura do caixa (<c>pos.catalog_items</c>, OFF-01): o Catálogo é o dono; o <c>Pos</c> lê por aqui ao consumir
/// <see cref="ProductChanged"/> e <see cref="PriceChanged"/> e na carga inicial (backfill) de cada loja.
/// </summary>
public interface IPosCatalogFeed
{
    /// <summary>Os produtos pedidos, inclusive desativados e excluídos (com <c>SellableAtPos</c> falso); id inexistente fica fora.</summary>
    Task<IReadOnlyList<PosFeedProduct>> FindAsync(IReadOnlyCollection<Guid> productIds, IReadOnlyCollection<Guid> priceListIds, CancellationToken cancellationToken = default);

    /// <summary>Ids dos produtos vendáveis no caixa, em ordem de id, depois de <paramref name="after"/> (página da carga inicial).</summary>
    Task<IReadOnlyList<Guid>> SellableIdsAsync(Guid? after, int take, CancellationToken cancellationToken = default);
}

/// <summary>Produto vendável e o item de estoque dele (PDV-05).</summary>
public sealed record ProductItemLink(Guid ProductId, Guid ItemId);

/// <summary>Margem ou markup padrão de uma categoria do Catálogo (CAT-01 CA 11), para a cópia na Precificação (PRC-01 CA 13).</summary>
public sealed record CatalogCategoryMargin(string Name, decimal? MarginPercent, decimal? MarkupPercent);

/// <summary>Categorias do Catálogo com margem ou markup padrão (só leitura; nunca cria a categoria "Geral").</summary>
public interface ICatalogCategoryMargins
{
    Task<IReadOnlyList<CatalogCategoryMargin>> ListAsync(CancellationToken cancellationToken = default);
}

/// <summary>Canal em que o preço é pedido ao resolvedor (CAT-03a): o mesmo conjunto dos canais das tabelas.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<SalesChannel>))]
public enum SalesChannel
{
    Pos,
    Online,
    Delivery,
    DirectSale,
    Marketplace,
    ConnectedApp,
}

/// <summary>De onde veio o preço resolvido (CAT-03a CA 7).</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<PriceOrigin>))]
public enum PriceOrigin
{
    Default,
    Channel,
    Customer,
    Promotion,
}

/// <summary>
/// Contexto da resolução (CAT-03a CA 7): canal, cliente (nulo = sem tabela de cliente), loja do canal PDV, aplicativo do canal Aplicativo conectado
/// e a data (nula = hoje em America/Sao_Paulo). <c>ChannelPriceListId</c> (MKT-00h, no fim da lista para nenhum chamador mudar): a tabela da conta do canal
/// Marketplace. Com <c>Channel = Marketplace</c>, tabela de canal Marketplace <b>só</b> vale se for esta, e tabela de cliente não entra; sem ela, o canal
/// Marketplace resolve promoção &gt; padrão, como antes.
/// </summary>
public sealed record PriceContext(SalesChannel Channel, Guid? CustomerId = null, Guid? StoreId = null, Guid? AppId = null, DateOnly? On = null, Guid? ChannelPriceListId = null);

/// <summary>
/// Preço resolvido de um produto: preço (<c>numeric(18,2)</c>), a tabela, o nome e a versão dela no momento (o documento grava os três), se é a
/// padrão e a origem.
/// </summary>
public sealed record ResolvedPrice(Guid ProductId, decimal Price, Guid PriceListId, string PriceListName, long PriceListVersion, bool IsDefaultList, PriceOrigin Origin);

/// <summary>
/// Resolvedor de preço (CAT-03a, dono: Catálogo). Usado pelo orçamento (Venda direta), pelo pedido de venda (Venda direta ou Aplicativo conectado),
/// pela API de integração e, adiante, pela PRC-04 (mínimo e alçada), pelo PDV e pelos marketplaces. Ordem: promoção vigente do canal (ou de todos;
/// o menor preço) &gt; tabela do cliente &gt; tabela do canal (da loja/aplicativo antes da geral) &gt; padrão. Só tabelas ativas e vigentes com preço
/// para o produto; produto sem preço em nenhuma fica fora do resultado. Só leitura: nunca cria a "Balcão".
/// </summary>
public interface IPriceResolver
{
    Task<IReadOnlyDictionary<Guid, ResolvedPrice>> ResolveAsync(IReadOnlyCollection<Guid> productIds, PriceContext context, CancellationToken cancellationToken = default);
}
