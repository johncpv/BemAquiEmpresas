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

        // Revisão M1: no carrinho, as tarifas são lidas por pedido (o canal não as dá pelo carrinho) e somadas no espelho; o pedido cancelado do carrinho não conta.
        var live = order.Members.Where(m => m.Status is not (ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned)).Select(m => m.ExternalId).ToList();
        var keys = order.Members.Count == 0 ? [context.Key] : (live.Count > 0 ? live : order.Members.Select(m => m.ExternalId).ToList()).Order(StringComparer.Ordinal).ToList();
        var parts = new List<(string Id, ChannelFeesData Data)>(keys.Count);
        foreach (var key in keys)
        {
            var result = await context.Connector.GetOrderFeesAsync(context.Call, key, cancellationToken);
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

            parts.Add((key, result.Value!));
        }

        await fees.ApplyAsync(order, order.Members.Count == 0 ? parts[0].Data : ChannelFeesCart.Combine(parts, order.Total), cancellationToken);
        return SyncExecution.Ok;
    }
}

/// <summary>
/// Revisão M1: as tarifas dos pedidos de um carrinho, somadas. A referência de cada tarifa ganha o número do pedido (duas comissões não viram uma "tarifa
/// repetida"); o total do canal é o do carrinho no espelho (sem o de algum pedido, fica sem total); repasse e entrega previstos são os mais tardios. Moedas diferentes seguem diferentes e o
/// saneamento recusa.
/// </summary>
public static class ChannelFeesCart
{
    /// <param name="cartTotal">O total do carrinho no espelho (frete uma vez): cada pedido do canal repete o frete do envio único, então a soma dos totais não serve.</param>
    public static ChannelFeesData Combine(IReadOnlyList<(string Id, ChannelFeesData Data)> parts, decimal cartTotal)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var currencies = parts.Select(p => p.Data.Currency).Distinct(StringComparer.Ordinal).ToList();
        var fees = parts.SelectMany(p => (p.Data.Fees ?? []).Select(f => f is null ? null! : f with { ExternalRef = Ref(p.Id, f.ExternalRef ?? f.Kind) })).ToList();
        return new ChannelFeesData(
            currencies.Count == 1 ? currencies[0] : "MIXED",
            parts.All(p => p.Data.OrderTotal is not null) ? cartTotal : null,
            fees,
            parts.Select(p => p.Data.ExpectedPayoutDate).Max(),
            parts.Select(p => p.Data.ExpectedDeliveryDate).Max());
    }

    private static string Ref(string orderId, string reference)
    {
        var value = new string((orderId + ":" + reference).Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or ':' or '-' ? c : '-').ToArray());
        return value.Length <= ChannelOrderFee.ExternalRefMax ? value : value[..ChannelOrderFee.ExternalRefMax];
    }
}
