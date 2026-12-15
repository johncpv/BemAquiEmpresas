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
    BemAqui.Marketplaces.Application.Price.PublishedPriceChipDto? Price = null);

/// <summary>
/// Cabeçalho da tela de anúncios de uma conta. <c>ImportBlockedReason</c> preenchido = "Importar anúncios de novo" fica indisponível com este motivo (CA 13).
/// <c>CreateListingUrl</c> é o link "Criar anúncio no {canal}", do conector (só <c>https</c> e no endereço do canal).
/// </summary>
public sealed record ListingsHeader(
    Guid AccountId, string ChannelName, string AccountName, string AccountStatus, bool ChannelReleased, DateTimeOffset? LastImportAt, bool Importing, int ImportedSoFar,
    int NewCount, int ActiveTotal, string? CreateListingUrl, string? ImportBlockedReason, LinkTabCounts LinkCounts, UnlinkedWeight? UnlinkedWeight, string? LinkReadOnlyReason);

public sealed record ListingsPageDto(IReadOnlyList<ListingDto> Items, int Page, int PageSize, int Total, ListingsHeader Header);

/// <summary>Filtros da lista (feitos no servidor): busca por título ou SKU do anúncio, situação no canal, só os novos e, opcionalmente, os que sumiram do canal.</summary>
public sealed record ListingFilter(string? Search, string? Status, bool OnlyNew, bool IncludeRemoved, string? Tab = null);

/// <summary>"Importar anúncios": <c>Created</c> = pedido novo; <c>Merged</c> = já havia um esperando (um por conta).</summary>
public sealed record ImportRequestedDto(string Outcome);
