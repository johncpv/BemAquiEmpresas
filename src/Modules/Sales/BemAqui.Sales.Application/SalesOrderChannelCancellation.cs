using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Sales.Application;

/// <summary>Contrato do cancelamento vindo do canal (VND-02b-1 CA 12) sobre o <see cref="SalesOrderService.CancelFromChannelAsync"/>.</summary>
public sealed class SalesOrderChannelCancellation(SalesOrderService orders) : ISalesOrderChannelCancellation
{
    public async Task<Result<SalesOrderStatus>> CancelFromChannelAsync(Guid orderId, Guid? sourceAppId, string reason, string channelLabel, CancellationToken cancellationToken = default)
    {
        var result = await orders.CancelFromChannelAsync(orderId, sourceAppId, reason, channelLabel, cancellationToken);
        return result.IsSuccess ? result.Value.Status : result.Error!;
    }
}
