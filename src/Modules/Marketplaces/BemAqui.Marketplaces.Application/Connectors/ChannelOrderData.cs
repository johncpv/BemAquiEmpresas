using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Application.Connectors;

/// <summary>
/// Endereço fiscal do comprador como o conector o devolve (entrada não confiável; dado pessoal, exceto cidade, UF e IBGE). Só em memória (MKT-01e CA 21): nunca vai
/// a evento, fila, saúde, webhook de saída nem log; <see cref="ToString"/> não mostra o dado.
/// </summary>
public sealed record ChannelBuyerAddressData(
    [property: PersonalData] string? Zip,
    [property: PersonalData] string? Street,
    [property: PersonalData] string? Number,
    [property: PersonalData] string? Complement,
    [property: PersonalData] string? District,
    string? City,
    string? State,
    string? IbgeCode)
{
    public override string ToString() => "ChannelBuyerAddressData { City = " + City + ", State = " + State + " }";
}

/// <summary>
/// Comprador como o conector o devolve (MKT-00j1 CA 18; MKT-00j2 CA 4 a 6). Seguem o id, o apelido e o dado fiscal (nome, documento e endereço), que a base
/// saneia e grava só nas colunas marcadas; <see cref="Phone"/> e <see cref="Email"/> o canal pode entregar só para a entrega, e <b>nunca</b> são gravados
/// (D-11): a tradução para o domínio os descarta. <see cref="ToString"/> nunca mostra o dado pessoal, para não vazar em log ou exceção.
/// </summary>
public sealed record ChannelBuyerData(
    string? ExternalId,
    [property: PersonalData] string? Nickname,
    [property: PersonalData] string? Name = null,
    [property: PersonalData] string? Document = null,
    ChannelBuyerAddressData? Address = null,
    [property: PersonalData] string? Phone = null,
    [property: PersonalData] string? Email = null)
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
    string? ShipmentStatus = null,
    ChannelCancelOrigin? CancelOrigin = null,
    DateTimeOffset? CancelledAt = null,
    IReadOnlyList<ChannelIncidentData>? Incidents = null,
    decimal? PaidAmount = null,
    IReadOnlyList<ChannelOrderNote>? Notes = null,
    ChannelInvoiceState? InvoiceState = null);

/// <summary>
/// Observação neutra do conector sobre o pedido (MKT-01e): a base registra na saúde e nunca muda o que é gravado por causa dela. <see cref="Code"/> é o código do
/// canal que motivou a observação (por exemplo, a situação desconhecida), entrada não confiável: só vai à mensagem se tiver a forma de id. Nunca dado do comprador.
/// </summary>
public sealed record ChannelOrderNote(string Kind, string? Code = null);

/// <summary>Tipos de <see cref="ChannelOrderNote"/>.</summary>
public static class ChannelOrderNoteKinds
{
    /// <summary>Situação do pedido que o conector não conhece: o pedido vem como não pago (CA 3).</summary>
    public const string UnknownStatus = "unknown_status";

    /// <summary>O canal não entregou os dados de faturamento do comprador (indisponível, incompleto ou recusado): o pedido segue sem eles (CA 14).</summary>
    public const string BuyerBillingMissing = "buyer_billing_missing";

    /// <summary>Cupom de quem financia desconhecido: entrou como desconto do pedido (receita menor) até a MKT-000b confirmar (revisão M2).</summary>
    public const string CouponUnconfirmed = "coupon_unconfirmed";

    /// <summary>Pagamento em outra moeda ignorado (revisão B2); <see cref="ChannelOrderNote.Code"/> é o código da moeda.</summary>
    public const string PaymentOtherCurrency = "payment_other_currency";

    /// <summary>Cancelamento pedido no canal e ainda não decidido: o pedido segue pago (revisão M3).</summary>
    public const string PendingCancel = "pending_cancel";

    /// <summary>Devolução parcial sem o valor devolvido: o pedido segue pago, sem a ocorrência (revisão M3).</summary>
    public const string RefundWithoutAmount = "refund_without_amount";

    /// <summary>
    /// MKT-01i CA 6: ocorrência de tipo ou situação que o conector não conhece; entrou como reclamação aberta com o motivo <c>other</c> (nunca descartada nem dada
    /// como resolvida). <see cref="ChannelOrderNote.Code"/> é o código do canal (só vai à mensagem com a forma de id).
    /// </summary>
    public const string UnknownIncident = "unknown_incident";
}

/// <summary>As ocorrências de um pedido como o conector as devolve (MKT-01i) e as observações dele (tipo ou situação desconhecidos). Entrada não confiável.</summary>
public sealed record ChannelIncidentPage(IReadOnlyList<ChannelIncidentData> Incidents, IReadOnlyList<ChannelOrderNote> Notes);

/// <summary>
/// Ocorrência do pedido em tipo neutro (MKT-00k1 CA 13): tipo (<c>Claim</c>, <c>Return</c>, <c>Mediation</c>, <c>Chargeback</c>, <c>PartialCancellation</c>), id no
/// canal, situação (<c>Open</c>/<c>Closed</c>), resultado e motivo em código, valor, datas e prazo de resposta. O conector nunca traz o texto do comprador; a base
/// confere tudo como não confiável (CA 20) e descarta o que não passa.
/// </summary>
public sealed record ChannelIncidentData(
    string? Kind, string? ExternalId, string? Status, string? Outcome, decimal? Amount, DateTimeOffset? OpenedAt, DateTimeOffset? ClosedAt = null,
    DateTimeOffset? RespondBy = null, string? ReasonCode = null, bool ReturnApproved = false);

/// <summary>Uma página de ids de pedido (varredura); <c>NextCursor</c> nulo ou vazio é a última.</summary>
public sealed record ChannelOrderPage(IReadOnlyList<string> OrderIds, string? NextCursor);

/// <summary>Uma tarifa do pedido em tipo neutro (MKT-00l): o tipo (os de <see cref="ChannelFeeKinds"/>; outro código vira "Outras tarifas"), valor positivo, sentido, origem e a referência no canal.</summary>
public sealed record ChannelFeeData(string Kind, decimal Amount, ChannelFeeDirection Direction, ChannelFeeSource Source, string? ExternalRef = null);

/// <summary>
/// As tarifas de um pedido como o canal as informa (MKT-00l CA 3): moeda, o total do pedido segundo o canal (conferido com o pedido de venda), as tarifas (a comissão
/// é uma delas) e as datas previstas de repasse e de entrega, quando o canal as dá. Entrada não confiável: o núcleo saneia antes de gravar (CA 7).
/// </summary>
public sealed record ChannelFeesData(string Currency, decimal? OrderTotal, IReadOnlyList<ChannelFeeData> Fees, DateOnly? ExpectedPayoutDate = null, DateOnly? ExpectedDeliveryDate = null);

/// <summary>
/// Um passo da leitura do relatório de repasses pelo acesso da conta (MKT-01h CA 7): pronto (<see cref="Report"/>) ou "ainda gerando no canal", com a marca do passo
/// (<see cref="Pending"/>, só letras, dígitos, <c>_</c>, <c>.</c> e <c>-</c>; a base confere antes de guardar na fila) e a espera sugerida. Entrada não confiável.
/// </summary>
public sealed record PayoutReportStep(PayoutReportRaw? Report, string? Pending, TimeSpan? RetryAfter)
{
    public static PayoutReportStep Ready(PayoutReportRaw report) => new(report ?? throw new ArgumentNullException(nameof(report)), null, null);

    public static PayoutReportStep Generating(string pending, TimeSpan? retryAfter = null) => new(null, pending, retryAfter);
}
