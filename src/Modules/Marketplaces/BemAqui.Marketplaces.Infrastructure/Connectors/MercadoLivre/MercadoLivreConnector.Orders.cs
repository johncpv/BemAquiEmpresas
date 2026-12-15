using System.Globalization;
using System.Net;
using System.Text.Json;
using BemAqui.Marketplaces.Application.Connectors;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Conector do Mercado Livre, grupo de pedidos (MKT-01e): relê o pedido, o carrinho, o envio e o faturamento do comprador e lista os pedidos alterados para a
/// varredura. <b>Só lê</b> (CA 22): nenhuma chamada confirma, cancela ou altera nada no canal. Sempre com o autenticador da conta dona que a fila entrega; o pedido
/// de outro vendedor é <c>NotFound</c> antes de qualquer outra chamada (CA 18).
/// </summary>
public sealed partial class MercadoLivreConnector
{
    /// <summary>Sigla do selo do pedido na tela (CA 23).</summary>
    public string? ShortName => "ML";

    /// <summary>
    /// O pedido no painel do vendedor (CA 20): modelo fixo do conector mais o id numérico validado pela base; nunca um endereço devolvido pelo canal. A confirmar.
    /// </summary>
    public string? OrderPanelUrlTemplate => "https://www." + ListingHost + "/vendas/{order}/detalhe";

    /// <summary>Até quatro chamadas por releitura (pedido, carrinho, envio e faturamento): a fila desconta antes.</summary>
    public int GetOrderCalls => MercadoLivreLimits.GetOrderCalls;

    /// <summary>A leitura leve do membro do carrinho é só o pedido (revisão M4).</summary>
    public int CartMemberCalls => 1;

    public string DisplayOrderNumber(string externalId) => MercadoLivreOrders.DisplayNumber(externalId);

    public string? ShipmentModeName(string? mode) => mode is not null && MercadoLivreOrders.ShipmentModes.TryGetValue(mode, out var found) ? found.Name : null;

    /// <summary>
    /// Relê um pedido (CA 2 a 9 e 13 a 19): <c>GET /orders/{id}</c>; com <c>pack_id</c>, <c>GET /packs/{id}</c> (os membros do carrinho; a base relê cada um e junta
    /// num espelho só); com envio, <c>GET /shipments/{id}</c>; e <c>GET /orders/{id}/billing_info</c> (faturamento do comprador, só em memória). Recusa do
    /// faturamento (não existe, recusado, fora da forma, canal fora) não barra o pedido: ele segue sem o dado fiscal, com a observação (CA 14); só a credencial
    /// vencida e o limite de chamadas param a releitura, para tentar de novo.
    /// </summary>
    public async Task<ConnectorResult<ChannelOrderData>> GetOrderAsync(ChannelCall call, string orderId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (!MercadoLivreOrders.IsNumericId(orderId) || !IsNumericId(call.Account.SellerId))
        {
            return ConnectorResult<ChannelOrderData>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        var order = await GetJsonAsync(call, "/orders/" + orderId, MercadoLivreOrders.ReadOrder, cancellationToken, forbiddenIsNotFound: true);
        if (!order.IsSuccess)
        {
            return ConnectorResult<ChannelOrderData>.Fail(order.Error!);
        }

        var body = order.Value;
        if (body.Id != orderId || body.SellerId != call.Account.SellerId)
        {
            // CA 18: pedido de outro vendedor (ou outro pedido) vale como "não existe"; nada mais é chamado nem gravado.
            return ConnectorResult<ChannelOrderData>.Fail(ConnectorError.NotFound());
        }

        IReadOnlyList<string>? pack = null;
        if (body.PackId is { } packId)
        {
            var read = await GetJsonAsync(call, "/packs/" + packId, root => MercadoLivreOrders.ReadPack(root, packId) is { } ids ? new PackRead(ids) : null, cancellationToken);
            if (!read.IsSuccess)
            {
                return ConnectorResult<ChannelOrderData>.Fail(read.Error!);
            }

            pack = read.Value.Orders;
        }

        MercadoLivreOrders.ShipmentBody? shipment = null;
        if (body.ShipmentId is { } shipmentId)
        {
            // O envio decide o centro do canal (sem baixa de estoque, D-15): sem ele, a releitura tenta de novo em vez de adivinhar.
            var read = await GetJsonAsync(call, "/shipments/" + shipmentId, MercadoLivreOrders.ReadShipment, cancellationToken);
            if (!read.IsSuccess)
            {
                return ConnectorResult<ChannelOrderData>.Fail(read.Error!);
            }

            shipment = read.Value;
        }

        var billing = await GetJsonAsync(call, "/orders/" + orderId + "/billing_info",
            root => MercadoLivreOrders.ReadBilling(root, body.BuyerId, body.BuyerNickname) is { } data ? new BillingRead(data) : null, cancellationToken);
        if (!billing.IsSuccess && billing.Error is ConnectorError.UnauthorizedError or ConnectorError.RateLimitedError)
        {
            return ConnectorResult<ChannelOrderData>.Fail(billing.Error);
        }

        return MercadoLivreOrders.Compose(body, pack, shipment, billing.IsSuccess ? billing.Value.Buyer : null);
    }

    /// <summary>
    /// Leitura leve de um membro do carrinho (revisão M4): só <c>GET /orders/{id}</c>, sem carrinho, envio nem faturamento (o CPF do comprador não é lido à toa).
    /// Pedido de outro vendedor ou de outro id: <c>NotFound</c> (a base deixa o membro de fora).
    /// </summary>
    public async Task<ConnectorResult<ChannelOrderData>> GetCartMemberAsync(ChannelCall call, string orderId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (!MercadoLivreOrders.IsNumericId(orderId) || !IsNumericId(call.Account.SellerId))
        {
            return ConnectorResult<ChannelOrderData>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        var order = await GetJsonAsync(call, "/orders/" + orderId, MercadoLivreOrders.ReadOrder, cancellationToken, forbiddenIsNotFound: true);
        if (!order.IsSuccess)
        {
            return ConnectorResult<ChannelOrderData>.Fail(order.Error!);
        }

        return order.Value.Id != orderId || order.Value.SellerId != call.Account.SellerId
            ? ConnectorResult<ChannelOrderData>.Fail(ConnectorError.NotFound())
            : MercadoLivreOrders.Compose(order.Value, null, null, null, member: true);
    }

    /// <summary>
    /// Uma página dos pedidos alterados desde <paramref name="since"/> (CA 16): <c>GET /orders/search?seller=…&amp;order.date_last_updated.from=…&amp;sort=date_asc</c>,
    /// com <c>limit</c> e <c>offset</c>. Devolve só os ids; o cursor é do conector e a base o guarda: depois de uma falha, a mesma página é pedida de novo. No teto
    /// de deslocamento, a busca continua com o piso de criação no último lido (<c>order.date_created.from</c>, revisão M5): nenhum pedido da janela fica de fora.
    /// </summary>
    public async Task<ConnectorResult<ChannelOrderPage>> ListOrdersAsync(ChannelCall call, DateTimeOffset since, string? cursor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (!IsNumericId(call.Account.SellerId) || MercadoLivreOrders.ParseCursor(cursor) is not { } position)
        {
            return ConnectorResult<ChannelOrderPage>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        var size = MercadoLivreLimits.OrderSearchPageSize;
        var query = "seller=" + call.Account.SellerId
            + "&order.date_last_updated.from=" + Uri.EscapeDataString(Iso(since))
            + (position.CreatedFrom is { } createdFrom ? "&order.date_created.from=" + Uri.EscapeDataString(Iso(createdFrom)) : string.Empty)
            + "&sort=date_asc&limit=" + size.ToString(CultureInfo.InvariantCulture) + "&offset=" + position.Offset.ToString(CultureInfo.InvariantCulture);
        var page = await GetJsonAsync(call, "/orders/search?" + query,
            root => MercadoLivreOrders.ReadSearch(root, size) is { } found ? new SearchRead(found.Ids, found.Total, found.LastCreated) : null, cancellationToken);
        if (!page.IsSuccess)
        {
            return ConnectorResult<ChannelOrderPage>.Fail(page.Error!);
        }

        var next = MercadoLivreOrders.NextCursor(position, page.Value.Ids.Count, page.Value.Total, page.Value.LastCreated);
        return ConnectorResult<ChannelOrderPage>.Ok(new ChannelOrderPage(page.Value.Ids, next));
    }

    private static string Iso(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>Recusa neutra do 403 em recurso que não é o próprio pedido (revisão M7).</summary>
    public const string ForbiddenCode = "order_resource_forbidden";

    public const string ForbiddenMessage = "O canal negou a leitura de uma parte do pedido (carrinho, envio ou busca).";

    private sealed record PackRead(IReadOnlyList<string> Orders);

    private sealed record BillingRead(ChannelBuyerData Buyer)
    {
        public override string ToString() => "BillingRead { dados pessoais omitidos }";
    }

    private sealed record SearchRead(IReadOnlyList<string> Ids, long Total, DateTimeOffset? LastCreated);

    /// <summary>
    /// Um GET de recurso de pedido: host fixo, autenticador da conta, teto de corpo, JSON com profundidade limitada. 403 no próprio pedido
    /// (<paramref name="forbiddenIsNotFound"/>) é "não é desta conta" (<c>NotFound</c>, CA 18); em carrinho, envio, faturamento e busca, é a recusa neutra
    /// (revisão M7: não some com o pedido). O resto segue o mapa das APIs de recurso. Corpo fora da forma: a recusa neutra, sem repassar nada do canal.
    /// </summary>
    private async Task<ConnectorResult<T>> GetJsonAsync<T>(ChannelCall call, string path, Func<JsonElement, T?> read, CancellationToken cancellationToken, bool forbiddenIsNotFound = false)
        where T : class
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + path);
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        return await SendAsync(request, body =>
        {
            try
            {
                using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = MercadoLivreLimits.OrderJsonDepth });
                if (read(document.RootElement) is { } value)
                {
                    return ConnectorResult<T>.Ok(value);
                }
            }
            catch (JsonException)
            {
                // Corpo que não é JSON: recusado sem repassar nada.
            }

            return ConnectorResult<T>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }, (status, body, retryAfter) => status != HttpStatusCode.Forbidden ? MercadoLivreErrors.FromApiResponse(status, body, retryAfter)
            : forbiddenIsNotFound ? ConnectorError.NotFound() : ConnectorError.Rejected(ForbiddenCode, ForbiddenMessage),
        cancellationToken, MercadoLivreLimits.MaxOrderResponseBytes);
    }
}
