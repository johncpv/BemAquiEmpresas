using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Application.Stock;

namespace BemAqui.Marketplaces.Application.Listings;

public sealed record ListingAttributeDto(string Name, string Value);

/// <summary>Variação de um anúncio, como o canal informou. Nenhum campo de imagem: o sistema não mostra foto de anúncio (revisão §7).</summary>
public sealed record ListingVariationDto(
    Guid Id, string ExternalId, string? SellerSku, string? Barcode, IReadOnlyList<ListingAttributeDto> Attributes, decimal? ChannelPrice, decimal? ChannelQuantity, bool Removed,
    ListingLinkDto? Link, PublishedStockLineDto? Stock = null, BemAqui.Marketplaces.Application.Price.PublishedPriceChipDto? Price = null);

/// <summary>
/// Anúncio da lista (MKT-00e1 CA 15). <c>Url</c> é o "Ver no canal": já conferido (só <c>https</c> e no endereço do canal) e nulo quando não há link válido.
/// Preço e quantidade são os que o canal informou. O texto é sempre mostrado como texto, nunca como HTML. <c>Link</c> é o vínculo do anúncio inteiro: no anúncio com
/// variações ele só aparece quando sobrou de antes (o anúncio ganhou variações) e está "Com erro" (MKT-01c CA 11). <c>StockByOrigin</c>: o estoque é controlado por
/// origem no canal (MKT-01c CA 14), só para mostrar. <c>Stock</c>: o estoque publicado do anúncio sem variações (MKT-00g1 CA 20); na variação, o dela. <c>Price</c>: o chip do preço publicado (MKT-00h CA 21), do mesmo jeito.
/// </summary>
public sealed record ListingDto(
    Guid Id, string ExternalId, string Title, string? SellerSku, string? Barcode, string Status, string Fulfillment, bool IsCatalog, bool HasVariations, decimal? ChannelPrice,
    decimal? ChannelQuantity, string? Url, bool IsNew, bool Removed, DateTimeOffset? RemovedAt, IReadOnlyList<ListingVariationDto> Variations, ListingLinkDto? Link,
    decimal? SoldUnits30d, decimal? SoldAmount30d, bool StockByOrigin = false, PublishedStockLineDto? Stock = null,
    BemAqui.Marketplaces.Application.Price.PublishedPriceChipDto? Price = null)
{
    /// <summary>MKT-06f: <c>Imported</c> (feito no canal) ou <c>PublishedBySystem</c> (com <c>DraftId</c>, a ficha que o publicou).</summary>
    public string Origin { get; init; } = "Imported";

    public Guid? DraftId { get; init; }

    /// <summary>A situação para a pessoa (CA 7): "Ativo", "Pausado por você", "Pausado", "Encerrado", "Em revisão no canal".</summary>
    public string StatusLabel { get; init; } = "";

    /// <summary>O que dá para fazer agora (CA 7 a 9): <c>Pause</c>, <c>Activate</c>, <c>Close</c>; vazio sem suporte do canal ou com pedido a caminho.</summary>
    public IReadOnlyList<string> Actions { get; init; } = [];

    /// <summary>A mudança pedida e ainda não confirmada pelo canal ("Pausando...").</summary>
    public string? RequestedStatus { get; init; }

    /// <summary>O motivo da última recusa do canal (texto do canal, mostrado como texto).</summary>
    public string? StatusNote { get; init; }

    /// <summary>CA 4: o anúncio publicado pelo sistema foi alterado direto no canal (a escolha fica na ficha).</summary>
    public bool ChangedInChannel { get; init; }

    /// <summary>MKT-06i: o importado pode ser adotado agora (vinculado a produto confirmado, sem ficha, nem encerrado). A confirmação confere de novo.</summary>
    public bool Adoptable { get; init; }
}

/// <summary>
/// Cabeçalho da tela de anúncios de uma conta. <c>ImportBlockedReason</c> preenchido = "Importar anúncios de novo" fica indisponível com este motivo (CA 13).
/// <c>CreateListingUrl</c> é o link "Criar anúncio no {canal}", do conector (só <c>https</c> e no endereço do canal).
/// </summary>
public sealed record ListingsHeader(
    Guid AccountId, string ChannelName, string AccountName, string AccountStatus, bool ChannelReleased, DateTimeOffset? LastImportAt, bool Importing, int ImportedSoFar,
    int NewCount, int ActiveTotal, string? CreateListingUrl, string? ImportBlockedReason, LinkTabCounts LinkCounts, UnlinkedWeight? UnlinkedWeight, string? LinkReadOnlyReason);

public sealed record ListingsPageDto(IReadOnlyList<ListingDto> Items, int Page, int PageSize, int Total, ListingsHeader Header);

/// <summary>Filtros da lista (feitos no servidor): busca por título ou SKU do anúncio, situação no canal, só os novos e, opcionalmente, os que sumiram do canal.</summary>
public sealed record ListingFilter(string? Search, string? Status, bool OnlyNew, bool IncludeRemoved, string? Tab = null)
{
    /// <summary>MKT-06i CA 14: só os "Sem ficha e vinculados" (os que dá para adotar).</summary>
    public bool OnlyAdoptable { get; init; }
}

/// <summary>"Importar anúncios": <c>Created</c> = pedido novo; <c>Merged</c> = já havia um esperando (um por conta).</summary>
public sealed record ImportRequestedDto(string Outcome);
