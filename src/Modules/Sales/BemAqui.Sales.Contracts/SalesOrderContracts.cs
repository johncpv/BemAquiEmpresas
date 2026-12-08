using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Sales.Contracts;

/// <summary>
/// Situação do pedido de venda (VND-02a, 04-fluxos §1.12): rascunho, aberto (estoque reservado), aguardando pagamento (cobrança emitida), pago (virou
/// venda) e cancelado. VND-02b-1: separado, enviado e entregue. VND-02b-2: faturado (NF-e autorizada, entre separado e enviado). Valor novo só no fim.
/// <b>Regra para integradores (API v1):</b> a lista de situações pode crescer; valor desconhecido depois de <c>Paid</c> = pedido em andamento (pago).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SalesOrderStatus>))]
public enum SalesOrderStatus
{
    Draft,
    Open,
    AwaitingPayment,
    Paid,
    Cancelled,
    Picked,
    Shipped,
    Delivered,

    /// <summary>VND-02b-2: NF-e autorizada (ou informada por fora); vem de <see cref="Picked"/> e segue para enviado ou entregue no balcão.</summary>
    Invoiced,
}

/// <summary>Forma de entrega do pedido (VND-02b-1 CA 6 e 7): entrega própria, transportadora, correio ou retirada no balcão.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SalesOrderShippingMethod>))]
public enum SalesOrderShippingMethod
{
    OwnDelivery,
    Carrier,
    Mail,
    CounterPickup,
}

/// <summary>
/// De onde o pedido veio (VND-02a CA 2, ADR 0053): sempre do principal autenticado, nunca do corpo. Pessoa = <see cref="Backoffice"/>; aplicativo
/// conectado = a origem do aplicativo (Conecta, marketplace, API); <see cref="Storefront"/> é a loja virtual (Fase 14).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SalesOrderOrigin>))]
public enum SalesOrderOrigin
{
    Backoffice,
    Conecta,
    Marketplace,
    Api,
    Storefront,
}

/// <summary>
/// Pedido para os outros módulos e para a tradução dos avisos (INT-02): só ids, número, origem, situação, total e datas. Sem dado pessoal. MKT-00i1 (aditivo): no
/// pedido pago fora, a fonte, a conta e o número de fora.
/// </summary>
public sealed record SalesOrderSummary(
    Guid Id, string Number, SalesOrderStatus Status, SalesOrderOrigin Origin, Guid? SourceAppId, string? ExternalId, Guid CustomerId, decimal Total, Guid? SaleId, Guid? ReceivableId,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, SalesOrderShippingMethod? ShippingMethod = null, string? ExternalSource = null, Guid? ExternalAccountRef = null,
    string? ExternalNumber = null);

/// <summary>Leitura do pedido pelos consumidores dos eventos (INT-02, VND-02b), sem tocar em <c>sales.orders</c>.</summary>
public interface ISalesOrderLookup
{
    Task<SalesOrderSummary?> FindAsync(Guid orderId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Trava a linha do pedido (FOR UPDATE) na transação de quem chama e devolve a situação de agora (VND-02b-2 B1: a nota informada por fora e o
    /// cancelamento do pedido não gravam ao mesmo tempo). Sem transação aberta, só lê.
    /// </summary>
    Task<SalesOrderSummary?> LockAsync(Guid orderId, CancellationToken cancellationToken = default) => FindAsync(orderId, cancellationToken);

    /// <summary>O pedido de um aplicativo pelo id externo (CA 2: único por origem, aplicativo e id externo).</summary>
    Task<SalesOrderSummary?> FindByExternalAsync(SalesOrderOrigin origin, Guid? sourceAppId, string externalId, CancellationToken cancellationToken = default);

    /// <summary>Pedidos do cliente, do mais novo ao mais antigo, até <paramref name="limit"/> (INT-03 CA 15: <c>GET /customers/{id}/orders</c>).</summary>
    Task<IReadOnlyList<SalesOrderSummary>> ByCustomerAsync(Guid customerId, int limit = 20, CancellationToken cancellationToken = default);
}

/// <summary>Pedido gravado (outbox, CA 27). Sem dado pessoal: o consumidor relê pelo <see cref="ISalesOrderLookup"/>.</summary>
public sealed record OrderCreated(Guid OrderId, string Number, SalesOrderOrigin Origin, Guid? SourceAppId, string? ExternalId, SalesOrderStatus Status, decimal Total, DateTimeOffset At)
    : IIntegrationEvent;

/// <summary>Pedido confirmado: estoque reservado (CA 9).</summary>
public sealed record OrderConfirmed(Guid OrderId, string Number, SalesOrderOrigin Origin, Guid? SourceAppId, string? ExternalId, SalesOrderStatus Status, decimal Total, DateTimeOffset At)
    : IIntegrationEvent;

/// <summary>Pedido pago (CA 18 e 20): virou a venda <c>SaleId</c>.</summary>
public sealed record OrderPaid(
    Guid OrderId, string Number, SalesOrderOrigin Origin, Guid? SourceAppId, string? ExternalId, SalesOrderStatus Status, decimal Total, DateTimeOffset At, Guid SaleId)
    : IIntegrationEvent;

/// <summary>Pedido cancelado (CA 12, 25 e 26): reserva liberada, cobrança cancelada e, se pago, a venda estornada.</summary>
public sealed record OrderCancelled(Guid OrderId, string Number, SalesOrderOrigin Origin, Guid? SourceAppId, string? ExternalId, SalesOrderStatus Status, decimal Total, DateTimeOffset At)
    : IIntegrationEvent;

/// <summary>Pedido separado (VND-02b-1 CA 1): a lista foi reunida; nenhum movimento de estoque (a baixa foi na venda). Sem dado pessoal.</summary>
public sealed record OrderPicked(Guid OrderId, string Number, SalesOrderOrigin Origin, Guid? SourceAppId, string? ExternalId, SalesOrderStatus Status, decimal Total, DateTimeOffset At)
    : IIntegrationEvent;

/// <summary>Envio informado (VND-02b-1 CA 6 e 9): a forma vai; o <b>código de rastreio não</b> (quem precisa lê pela API do pedido, com <c>sales.view</c>).</summary>
public sealed record OrderShipped(
    Guid OrderId, string Number, SalesOrderOrigin Origin, Guid? SourceAppId, string? ExternalId, SalesOrderStatus Status, decimal Total, DateTimeOffset At,
    SalesOrderShippingMethod ShippingMethod)
    : IIntegrationEvent;

/// <summary>VND-02b-2 CA 6 e 23: NF-e autorizada (ou informada por fora) da venda do pedido: separado → faturado. Sem dado pessoal (nem número da nota).</summary>
public sealed record OrderInvoiced(Guid OrderId, string Number, SalesOrderOrigin Origin, Guid? SourceAppId, string? ExternalId, SalesOrderStatus Status, decimal Total, DateTimeOffset At)
    : IIntegrationEvent;

/// <summary>Entrega confirmada ou entrega no balcão (VND-02b-1 CA 6 e 7). Sem dado pessoal e sem rastreio.</summary>
public sealed record OrderDelivered(
    Guid OrderId, string Number, SalesOrderOrigin Origin, Guid? SourceAppId, string? ExternalId, SalesOrderStatus Status, decimal Total, DateTimeOffset At,
    SalesOrderShippingMethod ShippingMethod)
    : IIntegrationEvent;

/// <summary>
/// Cancelamento do pedido pelo <b>caminho de sistema</b> do canal (VND-02b-1 CA 12, MKT-00k1 CA 4): só para o consumidor do canal (nunca exposto em
/// rota), só para pedido de origem <c>Marketplace</c>; sem <c>sales.approve</c> e sem "Já devolvi" (o dinheiro é do canal), com o canal como autor na
/// linha do tempo. <c>sourceAppId</c> tem de ser o do aplicativo do pedido: diferente responde o mesmo 404 de pedido inexistente. Enviado ou entregue responde
/// 409 (é devolução). Em conflito de versão (outra escrita no meio) relê o pedido e tenta uma vez de novo antes de devolver 409. Devolve a situação final.
/// </summary>
public interface ISalesOrderChannelCancellation
{
    Task<Result<SalesOrderStatus>> CancelFromChannelAsync(Guid orderId, Guid? sourceAppId, string reason, string channelLabel, CancellationToken cancellationToken = default);
}
