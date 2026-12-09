using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// Executor do pedido <c>orders.fees</c> (MKT-00l CA 3 a 7): lê no canal, com a credencial da conta dona, as tarifas de <b>um</b> pedido já importado (a chave é o
/// id do pedido no canal; o <c>payload</c> é vazio) e entrega ao <see cref="ChannelOrderFeesService"/>. Pedido que não é da conta, ou que ainda não virou pedido de
/// venda, não é lido. Falha de credencial e "muitas chamadas" ficam com a fila (renova e espera); qualquer outra falha deixa o pedido com "Tarifas a confirmar" e o
/// título com tarifa zero, e a falha passageira ainda volta para a fila tentar de novo.
/// </summary>
public sealed class FetchFeesExecutor(ChannelOrderFeesService fees) : ISyncExecutor
{
    public string Kind => OrderSyncKinds.Fees;

    public SyncPriority Priority => SyncPriority.ChannelOrder;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!ChannelValues.IsExternalId(context.Key))
        {
            return SyncExecution.Ok;
        }

        var order = await fees.LoadAsync(context.Call.Account.AccountId, context.Key, cancellationToken);
        if (order is null || order.ImportState != ChannelOrderImportState.Imported)
        {
            return SyncExecution.Ok;
        }

        var result = await context.Connector.GetOrderFeesAsync(context.Call, context.Key, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value is null))
        {
            await fees.UnavailableAsync(order, cancellationToken);
            return SyncExecution.Ok;
        }

        if (!result.IsSuccess)
        {
            var error = result.Error!;
            if (error is ConnectorError.UnauthorizedError or ConnectorError.AppUnauthorizedError or ConnectorError.RateLimitedError)
            {
                return SyncExecution.Fail(error);
            }

            // CA 6: o título nasce com tarifa zero e o pedido mostra "Tarifas a confirmar"; a falha passageira volta para a fila.
            await fees.UnavailableAsync(order, cancellationToken);
            return error is ConnectorError.TransientError ? SyncExecution.Fail(error) : SyncExecution.Ok;
        }

        await fees.ApplyAsync(order, result.Value, cancellationToken);
        return SyncExecution.Ok;
    }
}
