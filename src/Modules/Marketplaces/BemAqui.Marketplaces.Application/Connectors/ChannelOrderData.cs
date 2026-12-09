using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Application.Connectors;

/// <summary>Endereço fiscal do comprador como o conector o devolve (entrada não confiável; dado pessoal, exceto cidade, UF e IBGE).</summary>
public sealed record ChannelBuyerAddressData(string? Zip, string? Street, string? Number, string? Complement, string? District, string? City, string? State, string? IbgeCode)
{
    public override string ToString() => "ChannelBuyerAddressData { City = " + City + ", State = " + State + " }";
}

/// <summary>
/// Comprador como o conector o devolve (MKT-00j1 CA 18; MKT-00j2 CA 4 a 6). Seguem o id, o apelido e o dado fiscal (nome, documento e endereço), que a base
/// saneia e grava só nas colunas marcadas; <see cref="Phone"/> e <see cref="Email"/> o canal pode entregar só para a entrega, e <b>nunca</b> são gravados
/// (D-11): a tradução para o domínio os descarta. <see cref="ToString"/> nunca mostra o dado pessoal, para não vazar em log ou exceção.
/// </summary>
public sealed record ChannelBuyerData(
    string? ExternalId, string? Nickname, string? Name = null, string? Document = null, ChannelBuyerAddressData? Address = null, string? Phone = null, string? Email = null)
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
