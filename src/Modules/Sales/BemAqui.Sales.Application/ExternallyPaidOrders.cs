using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Sales.Application;

/// <summary>Contrato neutro do pedido pago fora (MKT-00i1) sobre o <see cref="SalesOrderService"/>. Sem rota HTTP: só os módulos da lista permitida o usam.</summary>
public sealed class ExternallyPaidOrders(SalesOrderService orders) : IExternallyPaidOrders
{
    public Task<Result<ExternallyPaidOrderImported>> ImportAsync(ExternallyPaidOrderImport order, CancellationToken cancellationToken = default) =>
        orders.ImportExternalAsync(order, cancellationToken);

    public Task<Result<ExternallyPaidOrderImported>> MarkPaidAsync(SalesOrderOrigin origin, string externalKey, string actorLabel, CancellationToken cancellationToken = default) =>
        orders.MarkPaidExternalAsync(origin, externalKey, actorLabel, cancellationToken);

    public Task<Result<ExternallyPaidOrderImported>> UpdateDeliveryAsync(SalesOrderOrigin origin, string externalKey, ExternallyPaidDeliveryUpdate update, string actorLabel,
        CancellationToken cancellationToken = default) =>
        orders.UpdateDeliveryExternalAsync(origin, externalKey, update, actorLabel, cancellationToken);

    public Task<Result<ExternallyPaidStockCheck>> CompleteReservationAsync(SalesOrderOrigin origin, string externalKey, string externalSource, Guid? externalAccountRef,
        CancellationToken cancellationToken = default) =>
        orders.CompleteReservationExternalAsync(origin, externalKey, externalSource, externalAccountRef, cancellationToken);

    public Task<Result<ExternallyPaidCancelResult>> CancelFromSourceAsync(Guid orderId, ExternallyPaidCancel cancel, CancellationToken cancellationToken = default) =>
        orders.CancelFromSourceAsync(orderId, cancel, cancellationToken);

    public Task<Result<ExternallyPaidDelivery>> GetDeliveryAsync(SalesOrderOrigin origin, string externalKey, string externalSource, Guid? externalAccountRef,
        CancellationToken cancellationToken = default) =>
        orders.GetDeliveryExternalAsync(origin, externalKey, externalSource, externalAccountRef, cancellationToken);

    public Task<int> PurgeDeliveryDataAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken = default) =>
        orders.PurgeDeliveryDataExternalAsync(orderIds, cancellationToken);

    public Task<IReadOnlySet<Guid>> CustomersWithOtherSalesAsync(IReadOnlyCollection<Guid> customerIds, SalesOrderOrigin origin, CancellationToken cancellationToken = default) =>
        orders.CustomersWithOtherSalesAsync(customerIds, origin, cancellationToken);
}
