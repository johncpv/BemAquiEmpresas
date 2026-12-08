using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Application.Connectors;

/// <summary>
/// Comprador como o conector o devolve (MKT-00j1 CA 18). Só <see cref="ExternalId"/> e <see cref="Nickname"/> são guardados; nome, documento e endereço ficam em
/// memória e são descartados (a MKT-00j2/00o decidem o resto). <see cref="ToString"/> nunca mostra o dado pessoal, para não vazar em log ou exceção.
/// </summary>
public sealed record ChannelBuyerData(string? ExternalId, string? Nickname, string? Name = null, string? Document = null, string? Address = null)
{
    public override string ToString() => "ChannelBuyerData { ExternalId = " + ExternalId + ", dados pessoais omitidos }";
}

/// <summary>Linha do pedido em tipo neutro: anúncio e variação no canal, quantidade, preço unitário e total da linha (antes do saneamento).</summary>
public sealed record ChannelOrderLineData(string ListingId, string? VariationId, string? Title, decimal Quantity, decimal UnitPrice, decimal LineTotal);

/// <summary>
/// Pedido em tipo neutro (MKT-00j1): o conector traduz situação, logística e carrinho; nenhum nome de canal passa daqui. Entrada não confiável: a base confere a
/// moeda, os valores, o tamanho dos textos e a soma das linhas antes de gravar qualquer coisa (CA 19). <c>SellerId</c> é o vendedor dono do pedido, conferido em
/// toda leitura (pedido de outro vendedor nunca entra).
/// </summary>
public sealed record ChannelOrderData(
    string ExternalId,
    string SellerId,
    ChannelOrderStatus Status,
    ChannelOrderFulfillment Fulfillment,
    string Currency,
    ChannelBuyerData Buyer,
    IReadOnlyList<ChannelOrderLineData> Lines,
    decimal ShippingAmount,
    decimal Total,
    DateTimeOffset OrderedAt,
    DateTimeOffset? PaidAt,
    DateTimeOffset? ShipBy = null,
    string? CartId = null,
    IReadOnlyList<string>? CartMembers = null,
    string? ShipmentMode = null,
    string? ShipmentStatus = null);

/// <summary>Uma página de ids de pedido (varredura); <c>NextCursor</c> nulo ou vazio é a última.</summary>
public sealed record ChannelOrderPage(IReadOnlyList<string> OrderIds, string? NextCursor);
