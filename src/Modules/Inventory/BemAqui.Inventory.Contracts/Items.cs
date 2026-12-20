using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Inventory.Contracts;

/// <summary>
/// Tipo do item (CAD-02a, ADR 0016), gravado como texto: Matéria-prima, Componente, Produto acabado, Material de consumo e
/// Serviço. Comanda o NCM obrigatório, o lote e a série sugeridos e a garantia padrão.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ItemType>))]
public enum ItemType
{
    RawMaterial,
    Component,
    Finished,
    Consumable,
    Service,

    /// <summary>
    /// Mercadoria para revenda (CAT-01, aditivo): comprada e vendida sem transformação. NCM não é obrigatório no cadastro (a loja que só
    /// emite cupom não fiscal vende sem ele). Na tela de itens, só aparece para os perfis de comércio.
    /// </summary>
    Merchandise,
}

/// <summary>
/// Como o item é suprido (CFG-05a): <c>Buy</c> (comprado, a falta vira solicitação de compra) ou <c>Make</c> (fabricado aqui, a falta vai
/// para a lista "Fabricados em falta" do PCP). Gravado como texto; todo item existente nasce <c>Buy</c> (nada muda até alguém marcar).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SupplyMode>))]
public enum SupplyMode
{
    Buy,
    Make,
}

/// <summary>Resumo do item para os outros módulos (CA 21).</summary>
public sealed record ItemSummary(
    Guid Id,
    string Code,
    string Name,
    ItemType Type,
    Guid UnitId,
    string UnitCode,
    string? Ncm,
    bool TracksLot,
    bool TracksSerial,
    int? WarrantyMonths,
    bool IsActive,
    bool IsDeleted,
    string? Cest = null,
    int Origin = 0,
    bool IsRecurring = false,
    SupplyMode SupplyMode = SupplyMode.Buy);

/// <summary>
/// Itens para Commercial, Engineering, Purchasing, Production e Fiscal (CA 21): busca só com ativos; resolução por id inclusive
/// de inativos e excluídos (documento antigo continua mostrando o item).
/// </summary>
public interface IItems
{
    Task<IReadOnlyList<ItemSummary>> SearchAsync(ItemType? type, string? term, int limit = 20, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ItemSummary>> FindAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// Itens não excluídos pelo código exato (CAT-02: o código interno é a chave da importação de produtos), ativos e inativos; código que não
    /// existe fica de fora.
    /// </summary>
    Task<IReadOnlyList<ItemSummary>> FindByCodesAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Itens ativos de estoque (fora Serviço) com estoque mínimo &gt; 0, na unidade de estoque (CAD-02a): o job do mínimo da CMP-01 (CA 9).
    /// </summary>
    Task<IReadOnlyList<ItemMinStock>> WithMinStockAsync(CancellationToken cancellationToken = default);
}

/// <summary>Estoque mínimo de um item, na unidade de estoque (CMP-01 CA 9).</summary>
public sealed record ItemMinStock(Guid ItemId, decimal MinStock);

/// <summary>
/// Uso de um item (CA 14, 16 e 17): o EST-01 informa movimento e saldo; BOM (ENG-02), códigos do fornecedor (CAD-02b) e
/// documentos informam o uso. Sem provedores, a resposta é "não".
/// </summary>
public interface IItemUsageProvider
{
    Task<bool> HasMovementAsync(Guid itemId, CancellationToken cancellationToken = default);

    Task<bool> HasBalanceAsync(Guid itemId, CancellationToken cancellationToken = default);

    /// <summary>Descrição curta do uso ("estruturas de produto") ou null se não usa.</summary>
    Task<string?> UsageAsync(Guid itemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Se o item é componente de algum kit (CAT-09, revisão B1): componente não troca tipo, lote ou série nem é inativado. Só o Catálogo responde
    /// "sim"; os demais provedores ficam com o padrão.
    /// </summary>
    Task<bool> IsKitComponentAsync(Guid itemId, CancellationToken cancellationToken = default) => Task.FromResult(false);

    /// <summary>
    /// Aviso ao item que deixa de ser Fabricado (CFG-05b A-4): a Engenharia responde "Este item tem estrutura padrão" quando há estrutura liberada; a
    /// mudança grava assim mesmo e a estrutura é mantida. Os demais provedores ficam com o padrão (sem aviso).
    /// </summary>
    Task<string?> LeavingMakeNoticeAsync(Guid itemId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}

/// <summary>Categoria de item do Estoque para os outros módulos (PRC-01: exceção de preço por categoria).</summary>
public sealed record ItemCategoryOption(Guid Id, string Name, Guid? ParentId, bool IsActive);

/// <summary>Categorias do Estoque (CAD-02a) para a Precificação (PRC-01): a lista toda e a conferência de um id (IDOR, CA 12).</summary>
public interface IItemCategories
{
    Task<IReadOnlyList<ItemCategoryOption>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Categoria do Estoque de cada item (PRC-02: a exceção de preço da categoria vale para a ficha do item), inclusive inativos e excluídos; item
    /// sem categoria vem com nulo e item que não existe fica fora do dicionário.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, Guid?>> CategoryOfAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);
}

/// <summary>
/// Itens que mudaram de "Como é suprido" (CFG-05a CA 6), unitária ou em lote, no outbox: a Compras recompõe a falta das OS que usam os
/// itens (a linha automática de item Fabricado sai, a de item Comprado volta) e avisa quem compra. Só ids (ADR 0037 §2).
/// </summary>
public sealed record ItemSupplyModeChanged(IReadOnlyList<Guid> ItemIds, SupplyMode SupplyMode, Guid? ChangedBy, Guid? ChangeId = null) : IIntegrationEvent;

/// <summary>Linha de solicitação de compra automática que sairia (ou ficaria) ao marcar o item como Fabricado (CFG-05a CA 3).</summary>
public sealed record SupplyModeImpactLine(Guid ItemId, Guid RequestId, string RequestNumber, bool WillLeave);

/// <summary>
/// Quem sofre o efeito de marcar item como Fabricado, para a prévia do lote (CFG-05a CA 3): a Compras informa as linhas de solicitação
/// automática dos itens que ainda não foram canceladas. Sem provedores, a resposta é vazia.
/// </summary>
public interface IItemSupplyImpactProvider
{
    Task<IReadOnlyList<SupplyModeImpactLine>> ImpactOfMakeAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);
}

/// <summary>
/// Códigos de barras de um item (PDV-17): o produto do Catálogo ligado a ele e os GTINs, o da unidade primeiro (embalagem 1) e depois os das
/// embalagens. Lista vazia: o produto existe e ainda não tem código.
/// </summary>
public sealed record ItemBarcodes(Guid ItemId, Guid ProductId, IReadOnlyList<string> Gtins);

/// <summary>
/// Quem sabe o código de barras de um item (PDV-17): o Catálogo, dono dos códigos (o código é do produto). O Estoque mostra o código na lista e no
/// cadastro do item e acha o item por ele na busca. Sem provedor (tenant sem Catálogo), não há código a mostrar.
/// </summary>
public interface IItemBarcodeProvider
{
    /// <summary>Os códigos dos itens pedidos, numa consulta só; item sem produto no Catálogo fica fora da lista.</summary>
    Task<IReadOnlyList<ItemBarcodes>> ForItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);

    /// <summary>Itens dos produtos com este código de barras exato (inclusive o da embalagem); código que não existe devolve lista vazia.</summary>
    Task<IReadOnlyList<Guid>> ItemIdsByGtinAsync(string gtin, CancellationToken cancellationToken = default);
}
