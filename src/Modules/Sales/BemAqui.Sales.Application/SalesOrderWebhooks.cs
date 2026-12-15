using System.Text.Json;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Sales.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// Tradutor dos eventos do pedido para os avisos públicos <c>sales_order.*</c> (INT-02 CA 7, catálogo v1): só id, número, situação, total e o id do
/// cliente; nunca nome, documento ou contato. Roda na transação do consumidor (outbox + inbox): reentrega da mesma mensagem não duplica. VND-02b-1:
/// <c>picked</c>, <c>shipped</c> e <c>delivered</c> (sem rastreio, CA 9 e 14). VND-02b-2 CA 23: <c>invoiced</c> (sem número nem chave da nota).
/// <para>
/// Dono do aviso (INT-06a-2 CA 18, LGPD): o pedido só vai à inscrição do aplicativo que o criou (<see cref="OutboundWebhookMessage.OwnerAppId"/> =
/// <c>SourceAppId</c>). Pedido do balcão, da loja virtual ou de marketplace não tem aplicativo dono e não gera aviso (falha fechada), em vez de ir a toda
/// inscrição com <c>sales.view</c>.
/// </para>
/// </summary>
public sealed class SalesOrderWebhooks(ISalesDb db, IOutboundWebhookPublisher publisher)
    : IIntegrationEventConsumer<OrderCreated>, IIntegrationEventConsumer<OrderConfirmed>, IIntegrationEventConsumer<OrderPaid>, IIntegrationEventConsumer<OrderCancelled>,
        IIntegrationEventConsumer<OrderPicked>, IIntegrationEventConsumer<OrderShipped>, IIntegrationEventConsumer<OrderDelivered>,
        IIntegrationEventConsumer<OrderInvoiced>
{
    public Task HandleAsync(OrderCreated integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return PublishAsync("sales_order.created", integrationEvent.OrderId, integrationEvent.Number, integrationEvent.Status, integrationEvent.Total, integrationEvent.At, cancellationToken);
    }

    public Task HandleAsync(OrderConfirmed integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return PublishAsync("sales_order.confirmed", integrationEvent.OrderId, integrationEvent.Number, integrationEvent.Status, integrationEvent.Total, integrationEvent.At, cancellationToken);
    }

    public Task HandleAsync(OrderPaid integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return PublishAsync("sales_order.paid", integrationEvent.OrderId, integrationEvent.Number, integrationEvent.Status, integrationEvent.Total, integrationEvent.At, cancellationToken);
    }

    public Task HandleAsync(OrderCancelled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return PublishAsync("sales_order.cancelled", integrationEvent.OrderId, integrationEvent.Number, integrationEvent.Status, integrationEvent.Total, integrationEvent.At, cancellationToken);
    }

    public Task HandleAsync(OrderPicked integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return PublishAsync("sales_order.picked", integrationEvent.OrderId, integrationEvent.Number, integrationEvent.Status, integrationEvent.Total, integrationEvent.At, cancellationToken);
    }

    public Task HandleAsync(OrderShipped integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return PublishAsync("sales_order.shipped", integrationEvent.OrderId, integrationEvent.Number, integrationEvent.Status, integrationEvent.Total, integrationEvent.At, cancellationToken);
    }

    public Task HandleAsync(OrderDelivered integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return PublishAsync("sales_order.delivered", integrationEvent.OrderId, integrationEvent.Number, integrationEvent.Status, integrationEvent.Total, integrationEvent.At, cancellationToken);
    }

    public Task HandleAsync(OrderInvoiced integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return PublishAsync("sales_order.invoiced", integrationEvent.OrderId, integrationEvent.Number, integrationEvent.Status, integrationEvent.Total, integrationEvent.At, cancellationToken);
    }

    private async Task PublishAsync(string type, Guid id, string number, SalesOrderStatus status, decimal total, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var order = await db.SalesOrders.AsNoTracking().Where(o => o.Id == id).Select(o => new { o.CustomerId, o.SourceAppId }).FirstOrDefaultAsync(cancellationToken);
        if (order?.SourceAppId is not { } owner)
        {
            return;
        }

        await publisher.PublishAsync(new OutboundWebhookMessage(type, id, at, new Dictionary<string, object?>
        {
            ["id"] = id,
            ["number"] = number,
            ["status"] = JsonNamingPolicy.SnakeCaseLower.ConvertName(status.ToString()),
            ["total"] = total,
            ["party_id"] = order.CustomerId,
        }, owner), cancellationToken);
    }
}
