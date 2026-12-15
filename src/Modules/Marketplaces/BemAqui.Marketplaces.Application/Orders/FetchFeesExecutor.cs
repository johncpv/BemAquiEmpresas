using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// Executor do pedido <c>orders.fees</c> (MKT-00l CA 3 a 7): lê no canal, com a credencial da conta dona, as tarifas de <b>um</b> pedido já importado (a chave é a
/// do espelho; o <c>payload</c> é vazio) e entrega ao <see cref="ChannelOrderFeesService"/>. Pedido que não é da conta, ou que ainda não virou pedido de venda, não é
/// lido. Falha de credencial e "muitas chamadas" ficam com a fila (renova e espera); qualquer outra falha deixa o pedido com "Tarifas a confirmar" e o título com
/// tarifa zero, e a falha passageira ainda volta para a fila tentar de novo.
/// <para>
/// MKT-01h: no carrinho a chave do espelho é a do carrinho (com o tipo na frente), que o canal não aceita como pedido: as tarifas são lidas pelos
/// pedidos do carrinho (os membros), nunca pela chave do espelho. Carrinho sem membros conhecidos não chama o canal (fica "Tarifas a confirmar"). O custo declarado à
/// fila é o de uma leitura (<see cref="IMarketplaceConnector.GetOrderFeesCalls"/>); os pedidos além do primeiro são cobrados depois
/// (<see cref="SyncExecution.CallsExtra"/>), e a execução que não chama devolve o custo.
/// </para>
/// </summary>
public sealed class FetchFeesExecutor(ChannelOrderFeesService fees) : ISyncExecutor
{
    public string Kind => OrderSyncKinds.Fees;

    public SyncPriority Priority => SyncPriority.ChannelOrder;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public int CallCost(IMarketplaceConnector connector) => PerRead(connector);

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!ChannelValues.IsExternalId(context.Key))
        {
            return SyncExecution.NoCall;
        }

        var order = await fees.LoadAsync(context.Call.Account.AccountId, context.Key, cancellationToken);
        if (order is null || order.ImportState != ChannelOrderImportState.Imported)
        {
            return SyncExecution.NoCall;
        }

        if (order.Members.Count == 0 && order.CartId is { } cart && string.Equals(cart, order.ExternalId, StringComparison.Ordinal))
        {
            // Espelho de carrinho sem os pedidos: a chave do carrinho não é um pedido do canal. Nada é inventado; a releitura do pedido traz os membros.
            await fees.UnavailableAsync(order, cancellationToken);
            return SyncExecution.NoCall;
        }

        // Revisão M1: no carrinho, as tarifas são lidas por pedido (o canal não as dá pelo carrinho) e somadas no espelho; o pedido cancelado do carrinho não conta.
        var live = order.Members.Where(m => m.Status is not (ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned)).Select(m => m.ExternalId).ToList();
        var keys = order.Members.Count == 0 ? [context.Key] : (live.Count > 0 ? live : order.Members.Select(m => m.ExternalId).ToList()).Order(StringComparer.Ordinal).ToList();
        var perRead = PerRead(context.Connector);
        var parts = new List<(string Id, ChannelFeesData Data)>(keys.Count);
        for (var i = 0; i < keys.Count; i++)
        {
            var result = await context.Connector.GetOrderFeesAsync(context.Call, keys[i], cancellationToken);
            // A primeira leitura está no custo declarado; as seguintes já aconteceram e são cobradas depois.
            var extra = i * perRead;
            if (result is null || (result.IsSuccess && result.Value is null))
            {
                await fees.UnavailableAsync(order, cancellationToken);
                return SyncExecution.Ok with { CallsExtra = extra };
            }

            if (!result.IsSuccess)
            {
                var error = result.Error!;
                if (error is ConnectorError.UnauthorizedError or ConnectorError.AppUnauthorizedError or ConnectorError.RateLimitedError)
                {
                    return SyncExecution.Fail(error) with { CallsExtra = extra };
                }

                // CA 6: o título nasce com tarifa zero e o pedido mostra "Tarifas a confirmar"; a falha passageira volta para a fila.
                await fees.UnavailableAsync(order, cancellationToken);
                return (error is ConnectorError.TransientError ? SyncExecution.Fail(error) : SyncExecution.Ok) with { CallsExtra = extra };
            }

            parts.Add((keys[i], result.Value!));
        }

        await fees.ApplyAsync(order, order.Members.Count == 0 ? parts[0].Data : ChannelFeesCart.Combine(parts, order.Total), cancellationToken);
        return SyncExecution.Ok with { CallsExtra = (keys.Count - 1) * perRead };
    }

    private static int PerRead(IMarketplaceConnector? connector) => Math.Max(1, connector?.GetOrderFeesCalls ?? 1);
}

/// <summary>
/// Revisão M1: as tarifas dos pedidos de um carrinho, somadas. A referência de cada tarifa ganha o número do pedido (duas comissões não viram uma "tarifa
/// repetida"); o total do canal é o do carrinho no espelho (sem o de algum pedido, fica sem total); repasse e entrega previstos são os mais tardios. Moedas diferentes seguem diferentes e o
/// saneamento recusa.
/// <para>
/// MKT-01h CA 5: o envio do carrinho é um só, e cada pedido do carrinho repete o custo dele. As tarifas que vêm do envio (<see cref="ChannelFeeSource.ShipmentResource"/>)
/// ficam com a referência do envio, sem o número do pedido, e entram <b>uma vez</b>: a repetição idêntica sai; a mesma referência com valor diferente fica (o saneamento
/// recusa como repetida, e o pedido fica "Tarifas a confirmar" — nenhum valor é escolhido calado).
/// </para>
/// </summary>
public static class ChannelFeesCart
{
    /// <param name="cartTotal">O total do carrinho no espelho (frete uma vez): cada pedido do canal repete o frete do envio único, então a soma dos totais não serve.</param>
    public static ChannelFeesData Combine(IReadOnlyList<(string Id, ChannelFeesData Data)> parts, decimal cartTotal)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var currencies = parts.Select(p => p.Data.Currency).Distinct(StringComparer.Ordinal).ToList();
        var fees = new List<ChannelFeeData>();
        foreach (var fee in parts.SelectMany(p => (p.Data.Fees ?? []).Select(f => (p.Id, Fee: f))))
        {
            if (fee.Fee is null)
            {
                fees.Add(null!);
                continue;
            }

            if (fee.Fee.Source == ChannelFeeSource.ShipmentResource)
            {
                var shipment = fee.Fee with { ExternalRef = Clean(fee.Fee.ExternalRef ?? fee.Fee.Kind) };
                if (!fees.Contains(shipment))
                {
                    fees.Add(shipment);
                }

                continue;
            }

            fees.Add(fee.Fee with { ExternalRef = Clean(fee.Id + ":" + (fee.Fee.ExternalRef ?? fee.Fee.Kind)) });
        }

        return new ChannelFeesData(
            currencies.Count == 1 ? currencies[0] : "MIXED",
            parts.All(p => p.Data.OrderTotal is not null) ? cartTotal : null,
            fees,
            parts.Select(p => p.Data.ExpectedPayoutDate).Max(),
            parts.Select(p => p.Data.ExpectedDeliveryDate).Max());
    }

    private static string Clean(string reference)
    {
        var value = new string(reference.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or ':' or '-' ? c : '-').ToArray());
        return value.Length <= ChannelOrderFee.ExternalRefMax ? value : value[..ChannelOrderFee.ExternalRefMax];
    }
}
