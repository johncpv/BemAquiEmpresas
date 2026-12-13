using System.Net;
using System.Text;
using BemAqui.Marketplaces.Application.Connectors;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Estoque e preço no Mercado Livre (MKT-01d). O conector traduz e não decide: alvo, mínimo, quando chamar e quando repetir são do núcleo (MKT-00g2 e 00h). Envia
/// sempre o <b>valor absoluto</b>. Dois caminhos de estoque: anúncio comum (quantidade do anúncio ou da variação) e anúncio com <b>estoque por origem</b>
/// (<c>/user-products/{id}/stock</c>, com a versão lida antes), escolhido pelos dados guardados na importação (o anúncio que passou a estoque por origem é recusado até a próxima importação).
/// Recusa por regra do canal vira <c>Rejected</c> com o código neutro e a mensagem fixa (estado, nunca nova tentativa); 409, 5xx e tempo esgotado são passageiros.
/// No estoque por origem, o núcleo lê antes a quantidade da origem (<see cref="ReadStockAsync"/>) e decide; a gravação usa a mesma leitura.
/// Caminhos, campos e códigos a confirmar na documentação logada (D-01) e na homologação (MKT-01z).
/// </summary>
public sealed partial class MercadoLivreConnector
{
    /// <summary>Teto de chamadas de uma gravação de estoque (<see cref="MercadoLivreLimits.SetStockCalls"/>). A fila desconta isto antes e devolve o que não foi usado.</summary>
    public int SetStockCalls => MercadoLivreLimits.SetStockCalls;

    /// <summary>Uma chamada por gravação de preço.</summary>
    public int SetPriceCalls => 1;

    /// <summary>A origem do estoque é o id numérico do depósito do vendedor no canal (<c>store_id</c>, F11; a confirmar).</summary>
    public bool IsValidSetting(string key, string value) =>
        key == ConnectorSettingKeys.StockOriginId && IsNumericId(value);

    private string PricePath => options?.Value.PricePath == MercadoLivrePricePaths.PricesApi ? MercadoLivrePricePaths.PricesApi : MercadoLivrePricePaths.Item;

    // ---- estoque

    public Task<ConnectorResult<ChannelStockWrite>> SetStockAsync(ChannelCall call, string listingId, string? variationId, int quantity, CancellationToken cancellationToken = default) =>
        SetStockAsync(call, new ChannelWriteTarget(listingId, variationId), quantity, cancellationToken);

    public async Task<ConnectorResult<ChannelStockWrite>> SetStockAsync(ChannelCall call, ChannelWriteTarget target, int quantity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(target);
        if (quantity < 0 || !IsValidTarget(target))
        {
            return StockFail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        var listing = MercadoLivreWrites.ReadStored(target.ListingData);
        if (string.Equals(listing.Logistic, MercadoLivreListings.ChannelLogistic, StringComparison.Ordinal))
        {
            // CA 6 e D-15: o estoque do centro do canal (Full) é dele; nenhuma chamada sai.
            return StockFail(MercadoLivreWrites.Refused(MercadoLivreWrites.ChannelFulfillmentCode));
        }

        if (listing.StockByOrigin)
        {
            // A leitura feita antes pelo núcleo (ReadStockAsync) já tem a versão e a origem; sem ela, lê agora.
            var plan = target.Read?.State as OriginPlan;
            if (plan is null)
            {
                var planned = await PlanOriginAsync(call, target, cancellationToken);
                if (!planned.IsSuccess)
                {
                    return StockFail(planned.Error!);
                }

                plan = planned.Value;
            }

            return await WriteOriginAsync(call, target, quantity, plan, cancellationToken);
        }

        // CA 2 e 3: anúncio comum. Com variação, só ela muda (recurso da variação, nunca a lista inteira, que apagaria as outras).
        var path = target.VariationId is { } variationId
            ? "/items/" + target.ListingId + "/variations/" + variationId
            : "/items/" + target.ListingId;
        using var request = Json(HttpMethod.Put, path, MercadoLivreWrites.QuantityBody(quantity));
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        var sent = await ExchangeAsync(request, target.Meter, cancellationToken);
        if (sent.Error is not null)
        {
            return StockFail(sent.Error);
        }

        if (sent.IsSuccess)
        {
            return ConnectorResult<ChannelStockWrite>.Ok(new ChannelStockWrite(MercadoLivreWrites.Echo(sent.Body!, "available_quantity", target.VariationId, wholeNumber: true)));
        }

        if (!sent.IsRefusal)
        {
            return StockFail(MercadoLivreErrors.FromApiResponse(sent.Status, sent.Body, sent.RetryAfter));
        }

        // CA 4 e 6: recusado. Relê o anúncio para dizer o motivo: encerrado, pausado, em revisão, no Full, ou passou a estoque por origem.
        var reread = await ReadListingAsync(call, target, cancellationToken);
        if (!reread.IsSuccess)
        {
            return StockFail(reread.Error!);
        }

        var current = reread.Value;
        if (current.Fulfillment != Domain.ListingFulfillment.Channel && ListingConnectorDataKeys.IsStockByOrigin(current.ConnectorData))
        {
            // Revisão M1: o caminho mudou, mas a base comparou com a quantidade do anúncio (a soma das origens). Nada é gravado: a próxima importação guarda a
            // marca e o envio passa pela leitura da origem antes de decidir.
            return StockFail(MercadoLivreWrites.Refused(MercadoLivreWrites.StockPathChangedCode));
        }

        return StockFail(MercadoLivreWrites.StockRefusal(current));
    }

    /// <summary>
    /// Lê o estoque da origem que vai receber o envio (revisão M1), para o núcleo comparar e decidir antes de gravar: a quantidade da origem escolhida (ou da única
    /// origem do vendedor, ou do endereço de venda) e, guardada só para o conector, a versão e o caminho da escrita. Anúncio comum: nulo (a base usa a quantidade
    /// do anúncio).
    /// </summary>
    public async Task<ConnectorResult<ChannelStockRead>?> ReadStockAsync(ChannelCall call, ChannelWriteTarget target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(target);
        if (!IsValidTarget(target))
        {
            return ConnectorResult<ChannelStockRead>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        var listing = MercadoLivreWrites.ReadStored(target.ListingData);
        if (string.Equals(listing.Logistic, MercadoLivreListings.ChannelLogistic, StringComparison.Ordinal))
        {
            return ConnectorResult<ChannelStockRead>.Fail(MercadoLivreWrites.Refused(MercadoLivreWrites.ChannelFulfillmentCode));
        }

        if (!listing.StockByOrigin)
        {
            return null;
        }

        var planned = await PlanOriginAsync(call, target, cancellationToken);
        return planned.IsSuccess
            ? ConnectorResult<ChannelStockRead>.Ok(new ChannelStockRead(planned.Value.Quantity) { State = planned.Value })
            : ConnectorResult<ChannelStockRead>.Fail(planned.Error!);
    }

    /// <summary>Limite próprio da leitura do estoque por origem, somado de todas as empresas (revisão M3).</summary>
    public int StockReadsPerMinutePerApp => MercadoLivreLimits.StockReadsPerMinutePerApp;

    private static bool IsValidTarget(ChannelWriteTarget target) =>
        MercadoLivreListings.IsListingId(target.ListingId) && (target.VariationId is not { } v || IsNumericId(v));

    /// <summary>O que a escrita do estoque por origem precisa, lido antes: o User Product, a versão, o tipo da localização, a origem e a quantidade dela.</summary>
    private sealed record OriginPlan(string UserProduct, string Version, string Type, string? StoreId, int? Quantity);

    /// <summary>
    /// Estoque por origem (CA 4 e 5): lê o estoque do User Product (a versão vem no cabeçalho) e escolhe a origem. Só o centro do canal: recusa. Mais de um depósito
    /// do vendedor sem a origem escolhida na conta: recusa. Com variação, só o User Product da variação (revisão M2); sem ele guardado, relê o anúncio.
    /// </summary>
    private async Task<ConnectorResult<OriginPlan>> PlanOriginAsync(ChannelCall call, ChannelWriteTarget target, CancellationToken cancellationToken)
    {
        var userProduct = MercadoLivreWrites.ReadStored(target.VariationId is null ? target.ListingData : target.VariationData).UserProduct;
        if (userProduct is null)
        {
            // Importado antes de o conector guardar o User Product: relê para achá-lo.
            var read = await ReadListingAsync(call, target, cancellationToken);
            if (!read.IsSuccess)
            {
                return ConnectorResult<OriginPlan>.Fail(read.Error!);
            }

            userProduct = MercadoLivreWrites.UserProductOf(read.Value, target.VariationId);
            if (userProduct is null)
            {
                return ConnectorResult<OriginPlan>.Fail(MercadoLivreWrites.Refused(MercadoLivreWrites.StockOriginUnknownCode));
            }
        }

        using var get = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + "/user-products/" + userProduct + "/stock");
        await call.Authenticator.ApplyAsync(get, cancellationToken);
        var stock = await ExchangeAsync(get, target.Meter, cancellationToken, resourceLimited: true);
        if (stock.Error is not null)
        {
            return ConnectorResult<OriginPlan>.Fail(stock.Error);
        }

        if (!stock.IsSuccess)
        {
            return ConnectorResult<OriginPlan>.Fail(stock.IsRefusal
                ? MercadoLivreWrites.Refused(MercadoLivreWrites.StockRefusedCode)
                : MercadoLivreErrors.FromApiResponse(stock.Status, stock.Body, stock.RetryAfter));
        }

        if (MercadoLivreWrites.ReadOriginStock(stock.Body!) is not { } origins || stock.Version is not { } version)
        {
            return ConnectorResult<OriginPlan>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (origins.Owner is { } owner && owner != call.Account.SellerId)
        {
            // CA 11: o estoque é de outro vendedor; nada é escrito.
            return ConnectorResult<OriginPlan>.Fail(MercadoLivreWrites.Refused(MercadoLivreWrites.NotAccountListingCode));
        }

        var warehouses = origins.Locations.Where(l => l.Type == MercadoLivreWrites.SellerWarehouse).ToList();
        if (warehouses.Count > 0)
        {
            var chosen = ConnectorSettingKeys.Read(target.AccountSettings, ConnectorSettingKeys.StockOriginId);
            MercadoLivreWrites.Location? origin;
            if (chosen is not null)
            {
                origin = warehouses.FirstOrDefault(w => w.StoreId == chosen);
                if (origin is null)
                {
                    return ConnectorResult<OriginPlan>.Fail(MercadoLivreWrites.Refused(MercadoLivreWrites.StockOriginNotFoundCode));
                }
            }
            else if (warehouses.Count == 1)
            {
                origin = warehouses[0];
            }
            else
            {
                // CA 5: mais de uma origem do vendedor e nenhuma escolhida: nada é escrito.
                return ConnectorResult<OriginPlan>.Fail(MercadoLivreWrites.Refused(MercadoLivreWrites.StockOriginRequiredCode));
            }

            return ConnectorResult<OriginPlan>.Ok(new OriginPlan(userProduct, version, MercadoLivreWrites.SellerWarehouse, origin.StoreId, origin.Quantity));
        }

        if (origins.Locations.FirstOrDefault(l => l.Type == MercadoLivreWrites.SellingAddress) is { } address)
        {
            return ConnectorResult<OriginPlan>.Ok(new OriginPlan(userProduct, version, MercadoLivreWrites.SellingAddress, null, address.Quantity));
        }

        // Só o centro do canal (Full, D-15): não é editável.
        return ConnectorResult<OriginPlan>.Fail(MercadoLivreWrites.Refused(MercadoLivreWrites.ChannelFulfillmentCode));
    }

    /// <summary>Grava o estoque por origem com a versão lida (nunca a quantidade do anúncio). 409 (versão defasada): passageiro, a próxima tentativa relê.</summary>
    private async Task<ConnectorResult<ChannelStockWrite>> WriteOriginAsync(
        ChannelCall call, ChannelWriteTarget target, int quantity, OriginPlan plan, CancellationToken cancellationToken)
    {
        var path = "/user-products/" + plan.UserProduct + "/stock/type/" + plan.Type;
        var body = plan.Type == MercadoLivreWrites.SellerWarehouse
            ? MercadoLivreWrites.WarehouseBody(plan.StoreId!, quantity)
            : MercadoLivreWrites.SellingAddressBody(quantity);
        using var put = Json(HttpMethod.Put, path, body);
        put.Headers.TryAddWithoutValidation(MercadoLivreWrites.VersionHeader, plan.Version);
        await call.Authenticator.ApplyAsync(put, cancellationToken);
        var written = await ExchangeAsync(put, target.Meter, cancellationToken, resourceLimited: true);
        if (written.Error is not null)
        {
            return StockFail(written.Error);
        }

        if (written.IsSuccess)
        {
            return ConnectorResult<ChannelStockWrite>.Ok(new ChannelStockWrite(null));
        }

        return StockFail(written.IsRefusal
            ? MercadoLivreWrites.Refused(MercadoLivreWrites.StockRefusedCode)
            : MercadoLivreErrors.FromApiResponse(written.Status, written.Body, written.RetryAfter));
    }

    /// <summary>Relê o anúncio para a escrita (uma chamada contada no medidor); anúncio de outro vendedor é recusado (CA 11).</summary>
    private async Task<ConnectorResult<ListingData>> ReadListingAsync(ChannelCall call, ChannelWriteTarget target, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + "/items/" + target.ListingId);
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        var read = await ExchangeAsync(request, target.Meter, cancellationToken, MercadoLivreLimits.MaxListingResponseBytes);
        if (read.Error is not null)
        {
            return ConnectorResult<ListingData>.Fail(read.Error);
        }

        if (!read.IsSuccess)
        {
            return ConnectorResult<ListingData>.Fail(MercadoLivreErrors.FromApiResponse(read.Status, read.Body, read.RetryAfter));
        }

        if (MercadoLivreListings.ReadSingle(read.Body!) is not { } listing || listing.ExternalId != target.ListingId)
        {
            return ConnectorResult<ListingData>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        return listing.SellerId == call.Account.SellerId
            ? ConnectorResult<ListingData>.Ok(listing)
            : ConnectorResult<ListingData>.Fail(MercadoLivreWrites.Refused(MercadoLivreWrites.NotAccountListingCode));
    }

    // ---- preço

    public Task<ConnectorResult<ChannelPriceWrite>> SetPriceAsync(ChannelCall call, string listingId, string? variationId, decimal price, CancellationToken cancellationToken = default) =>
        SetPriceAsync(call, new ChannelWriteTarget(listingId, variationId), price, cancellationToken);

    /// <summary>
    /// Preço (CA 7 e 8): reais com 2 casas pelo caminho configurado (campo do anúncio ou da variação, ou a API de preços). Recusa do canal (automatização de preço,
    /// promoção do canal, faixa da categoria, anúncio que não aceita edição) vira <c>Rejected</c> com o código neutro: a base grava "Recusado pelo canal".
    /// </summary>
    public async Task<ConnectorResult<ChannelPriceWrite>> SetPriceAsync(ChannelCall call, ChannelWriteTarget target, decimal price, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(target);
        if (price <= 0 || price > 99_999_999m || !IsValidTarget(target))
        {
            return PriceFail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        var pricesApi = PricePath == MercadoLivrePricePaths.PricesApi;
        HttpRequestMessage request;
        if (pricesApi)
        {
            // API de preços (a confirmar): preço por anúncio; a variação vai como parâmetro do corpo.
            var body = MercadoLivreWrites.PricesApiBody(price);
            if (target.VariationId is { } variationId)
            {
                body = body[..^1] + ",\"variation_id\":" + variationId + "}";
            }

            request = Json(HttpMethod.Post, "/items/" + target.ListingId + "/prices/standard", body);
        }
        else
        {
            var path = target.VariationId is { } variationId
                ? "/items/" + target.ListingId + "/variations/" + variationId
                : "/items/" + target.ListingId;
            request = Json(HttpMethod.Put, path, MercadoLivreWrites.PriceBody(price));
        }

        using (request)
        {
            await call.Authenticator.ApplyAsync(request, cancellationToken);
            var sent = await ExchangeAsync(request, target.Meter, cancellationToken);
            if (sent.Error is not null)
            {
                return PriceFail(sent.Error);
            }

            if (sent.IsSuccess)
            {
                var echoed = MercadoLivreWrites.Echo(sent.Body!, pricesApi ? "amount" : "price", pricesApi ? null : target.VariationId, wholeNumber: false);
                return ConnectorResult<ChannelPriceWrite>.Ok(new ChannelPriceWrite(echoed));
            }

            return PriceFail(sent.IsRefusal ? MercadoLivreWrites.PriceRefusal(sent.Body) : MercadoLivreErrors.FromApiResponse(sent.Status, sent.Body, sent.RetryAfter));
        }
    }

    // ---- HTTP das escritas

    private static ConnectorResult<ChannelStockWrite> StockFail(ConnectorError error) => ConnectorResult<ChannelStockWrite>.Fail(error);

    private static ConnectorResult<ChannelPriceWrite> PriceFail(ConnectorError error) => ConnectorResult<ChannelPriceWrite>.Fail(error);

    private static HttpRequestMessage Json(HttpMethod method, string path, string body) =>
        new(method, "https://" + ApiHost + path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>
    /// O resultado cru de uma chamada de escrita: o erro neutro já decidido (host fora da lista, rede, tempo esgotado, corpo acima do teto) ou o status, o corpo e
    /// o cabeçalho da versão. Recusa (400, 403 e 422) fica para quem chamou decidir; o resto passa pelo mapa comum.
    /// </summary>
    private sealed record Exchange(HttpStatusCode Status, byte[]? Body, TimeSpan? RetryAfter, string? Version, ConnectorError? Error)
    {
        public bool IsSuccess => Error is null && (int)Status is >= 200 and < 300;

        public bool IsRefusal => Error is null && (int)Status is 400 or 403 or 422;
    }

    /// <summary>Envia uma chamada de escrita (conta no medidor antes de sair): mesmas travas do <see cref="SendAsync{T}"/>.</summary>
    /// <remarks>
    /// Revisão A1: a escrita devolve o anúncio inteiro, que pode passar do teto. Resposta de escrita acima do teto vale pelo status, sem eco (a gravação aceita
    /// nunca vira recusa); só a leitura acima do teto é recusada. <paramref name="resourceLimited"/>: 429 do recurso com limite próprio (estoque por origem) adia só
    /// o pedido (revisão M3), sem pausar o aplicativo.
    /// </remarks>
    private async Task<Exchange> ExchangeAsync(
        HttpRequestMessage request, ChannelCallMeter meter, CancellationToken cancellationToken, int maxBytes = MercadoLivreLimits.MaxListingResponseBytes, bool resourceLimited = false)
    {
        if (!IsAllowedApiUri(request.RequestUri))
        {
            return new Exchange(0, null, null, null, ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(MercadoLivreLimits.CallTimeout);
        meter.Count();
        try
        {
            var client = httpClients.CreateClient(ChannelConnectors.HttpClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var body = await ReadBodyAsync(response, maxBytes, timeout.Token);
            if (body is null)
            {
                if (request.Method == HttpMethod.Get)
                {
                    return new Exchange(response.StatusCode, null, null, null, ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
                }

                body = [];
            }

            var status = (int)response.StatusCode;
            if (status == 429 && resourceLimited)
            {
                return new Exchange(response.StatusCode, body, null, null, ConnectorError.RateLimited(ConnectorScope.Resource, RetryAfter(response)));
            }

            if (status == 409)
            {
                // Escrita ao mesmo tempo no anúncio ou versão do estoque defasada: passageiro; a próxima tentativa relê.
                return new Exchange(response.StatusCode, body, null, null, ConnectorError.Transient());
            }

            if (status is 401 or 404 or 408 or 429 or >= 500 or (>= 300 and < 400))
            {
                return new Exchange(response.StatusCode, body, null, null, MercadoLivreErrors.FromApiResponse(response.StatusCode, body, RetryAfter(response)));
            }

            return new Exchange(response.StatusCode, body, RetryAfter(response), MercadoLivreWrites.ReadVersion(response), null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Exchange(0, null, null, null, ConnectorError.Transient());
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return new Exchange(0, null, null, null, ConnectorError.Transient());
        }
    }
}
