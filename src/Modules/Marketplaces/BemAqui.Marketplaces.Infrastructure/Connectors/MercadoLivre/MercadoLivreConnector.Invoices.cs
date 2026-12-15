using System.Net;
using System.Text.Json;
using BemAqui.Marketplaces.Application.Connectors;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Conector do Mercado Livre, grupo da nota do pedido (MKT-01f): entrega o XML autorizado ao recurso de dados fiscais <b>do envio daquele pedido</b>. O id do
/// envio nunca vem de quem chama: o conector relê o pedido (ou o carrinho) e o envio com o autenticador da conta dona, confere o vendedor e só então envia.
/// Antes de enviar, confere no canal: o envio que já passou de "aguardando a nota" não recebe outro XML sem a conferência da nota que ele já tem (a resposta
/// ambígua de uma tentativa anterior não vira nota em dobro). O XML, a credencial e o corpo da resposta não vão para log nem mensagem. Atrás da configuração
/// <c>Marketplaces:MercadoLivre:InvoiceUploadEnabled</c> (desligada por padrão até a MKT-000b confirmar o caminho e as respostas).
/// </summary>
public sealed partial class MercadoLivreConnector
{
    /// <summary>MKT-01f: a entrega da nota só é declarada com a configuração ligada (caminho e respostas a confirmar na MKT-000b).</summary>
    private bool InvoiceUploadEnabled => options?.Value.InvoiceUploadEnabled == true;

    /// <summary>
    /// Teto de chamadas de uma entrega: carrinho, até <see cref="MercadoLivreLimits.InvoicePackOrderReads"/> pedidos, o envio e o envio do XML (ou a conferência da
    /// nota do envio). A fila desconta antes e devolve o que não foi usado.
    /// </summary>
    public int SendInvoiceCalls => MercadoLivreLimits.SendInvoiceCalls;

    public Task<ConnectorResult<ChannelInvoiceReceipt>> SendInvoiceAsync(ChannelCall call, string orderId, ReadOnlyMemory<byte> xml, string accessKey,
        CancellationToken cancellationToken = default) => SendInvoiceAsync(call, orderId, xml, accessKey, new ChannelCallMeter(), cancellationToken);

    /// <summary>
    /// CA 2 a 9: relê o pedido (<c>GET /orders/{id}</c>) ou o carrinho (<c>GET /packs/{id}</c> e os pedidos dele), relê o envio (<c>GET /shipments/{id}</c>) e,
    /// com o envio aguardando a nota, envia o XML (<c>POST /shipments/{id}/invoice_data/?siteId=MLB</c>). Pedido de outro vendedor: <c>NotFound</c>. Envio
    /// despachado, entregue, cancelado, do centro do canal ou de logística que não recebe nota: <c>Conflict(invoice_not_required)</c>. Envio em preparação:
    /// <c>Conflict(invoice_not_ready)</c>. Carrinho com mais de um envio: <c>Rejected(invoice_send_in_channel)</c>. O XML não é alterado nem conferido aqui (a
    /// conferência é da base), seja do sistema ou do lojista.
    /// </summary>
    public async Task<ConnectorResult<ChannelInvoiceReceipt>> SendInvoiceAsync(ChannelCall call, string orderId, ReadOnlyMemory<byte> xml, string accessKey,
        ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(meter);
        if (!InvoiceUploadEnabled)
        {
            return ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Rejected("invoice_not_supported", "Este canal ainda não recebe a nota."));
        }

        var pack = orderId.StartsWith(MercadoLivreOrders.PackPrefix, StringComparison.Ordinal) ? orderId[MercadoLivreOrders.PackPrefix.Length..] : null;
        if (!MercadoLivreOrders.IsNumericId(pack ?? orderId) || !IsNumericId(call.Account.SellerId) || !MercadoLivreInvoices.IsAccessKey(accessKey)
            || xml.Length is 0 || xml.Length > MercadoLivreLimits.MaxInvoiceXmlBytes)
        {
            return ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        var shipmentId = pack is null ? await OrderShipmentAsync(call, orderId, null, meter, cancellationToken) : await PackShipmentAsync(call, pack, meter, cancellationToken);
        if (!shipmentId.IsSuccess)
        {
            return ConnectorResult<ChannelInvoiceReceipt>.Fail(shipmentId.Error!);
        }

        var shipment = shipmentId.Value.Id;
        meter.Count();
        var read = await GetJsonAsync(call, "/shipments/" + shipment,
            root => MercadoLivreInvoices.ReadShipment(root, shipment) is { } found ? new ShipmentRead(found) : null, cancellationToken);
        if (!read.IsSuccess)
        {
            return ConnectorResult<ChannelInvoiceReceipt>.Fail(read.Error!);
        }

        if (read.Value.Shipment.SenderId is { } sender && sender != call.Account.SellerId)
        {
            return ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.NotFound());
        }

        switch (MercadoLivreInvoices.StepOf(read.Value.Shipment.Body))
        {
            case MercadoLivreInvoices.ShipmentStep.NotRequired:
                return ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Conflict(ChannelInvoiceCodes.NotRequired));
            case MercadoLivreInvoices.ShipmentStep.NotReady:
                return ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Conflict(ChannelInvoiceCodes.NotReady));
            case MercadoLivreInvoices.ShipmentStep.Unknown:
                return ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Conflict(ChannelInvoiceCodes.StateUnknown));
            case MercadoLivreInvoices.ShipmentStep.Check:
                return await CheckInvoiceAsync(call, shipment, accessKey, afterConflict: false, refused: false, meter, cancellationToken);
        }

        var refused = MercadoLivreInvoices.IsRefused(read.Value.Shipment.Body);
        meter.Count();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://" + ApiHost + InvoicePath(shipment))
        {
            Content = new ByteArrayContent(xml.ToArray()),
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/xml");
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        var upload = await SendAsync(request, body => MercadoLivreInvoices.ReadUpload(body, accessKey),
            (status, body, retryAfter) => (int)status is 401 or 429 or >= 500 or 408 or >= 300 and < 400
                ? MercadoLivreErrors.FromApiResponse(status, body, retryAfter)
                : MercadoLivreInvoices.FromUploadError((int)status, body),
            cancellationToken, MercadoLivreLimits.MaxInvoiceResponseBytes,
            // Revisão de segurança B4: o XML já foi entregue; resposta acima do teto não é recusa. 2xx: entregue e aguardando (a releitura confirma); outro: ambígua.
            overCap: success => success
                ? ConnectorResult<ChannelInvoiceReceipt>.Ok(new ChannelInvoiceReceipt(false))
                : ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Transient()));

        // Revisão de segurança M1: "já existe" (409 ou código) só vale depois de conferir a chave da nota do envio.
        if (upload.Error is ConnectorError.ConflictError { Code: ChannelInvoiceCodes.AlreadySent })
        {
            return await CheckInvoiceAsync(call, shipment, accessKey, afterConflict: true, refused, meter, cancellationToken);
        }

        // Revisão de segurança M2: no envio que teve a nota recusada, o "recebido" do canal não é aceitação; a releitura do envio decide.
        return refused && upload.IsSuccess ? ConnectorResult<ChannelInvoiceReceipt>.Ok(new ChannelInvoiceReceipt(false)) : upload;
    }

    /// <summary>O caminho do recurso fiscal do envio (F14, a confirmar): o id do envio já foi relido do canal e conferido como número.</summary>
    private static string InvoicePath(string shipmentId) => MercadoLivreLimits.InvoicePathTemplate.Replace("{shipment}", shipmentId, StringComparison.Ordinal);

    /// <summary>
    /// Confere a nota que o envio tem (<c>GET</c> do recurso fiscal): depois de o envio passar de "aguardando a nota" (CA 4) ou de o canal responder "já existe"
    /// (revisão de segurança M1). A nossa chave: aceita, salvo no envio que diz que a nota foi recusada (nunca sucesso; M2). Outra chave: "o envio já tem outra nota".
    /// Sem nota (404) ou sem chave: depois do "já existe", ambígua (passageira: a próxima tentativa relê o envio); na conferência, desconhecido (a base avisa e
    /// espera; revisão B3). Nunca "não precisa" em silêncio.
    /// </summary>
    private async Task<ConnectorResult<ChannelInvoiceReceipt>> CheckInvoiceAsync(ChannelCall call, string shipment, string accessKey, bool afterConflict, bool refused,
        ChannelCallMeter meter, CancellationToken cancellationToken)
    {
        meter.Count();
        var data = await GetJsonAsync(call, InvoicePath(shipment), root => MercadoLivreInvoices.ReadInvoiceData(root), cancellationToken);
        var missing = afterConflict ? ConnectorError.Transient() : ConnectorError.Conflict(ChannelInvoiceCodes.StateUnknown);
        if (!data.IsSuccess)
        {
            return ConnectorResult<ChannelInvoiceReceipt>.Fail(data.Error is ConnectorError.NotFoundError ? missing : data.Error!);
        }

        return data.Value.AccessKey switch
        {
            null => ConnectorResult<ChannelInvoiceReceipt>.Fail(missing),
            var key when key == accessKey && refused => ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Rejected(MercadoLivreInvoices.RefusedInChannelCode,
                MercadoLivreInvoices.Messages[MercadoLivreInvoices.RefusedInChannelCode])),
            var key when key == accessKey => ConnectorResult<ChannelInvoiceReceipt>.Ok(new ChannelInvoiceReceipt(true)),
            _ => ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Rejected(MercadoLivreInvoices.OtherInvoiceCode,
                MercadoLivreInvoices.Messages[MercadoLivreInvoices.OtherInvoiceCode])),
        };
    }

    /// <summary>
    /// O envio de um pedido avulso (ou membro do carrinho): <c>GET /orders/{id}</c>, o recurso principal (403 é "não é desta conta", <c>NotFound</c>). Pedido de outro
    /// vendedor, de outro id ou de outro carrinho: <c>NotFound</c>. Sem envio: a nota não é necessária no canal.
    /// </summary>
    private async Task<ConnectorResult<ShipmentRef>> OrderShipmentAsync(ChannelCall call, string orderId, string? packId, ChannelCallMeter meter, CancellationToken cancellationToken)
    {
        meter.Count();
        var order = await GetJsonAsync(call, "/orders/" + orderId, MercadoLivreOrders.ReadOrder, cancellationToken, forbiddenIsNotFound: true);
        if (!order.IsSuccess)
        {
            return ConnectorResult<ShipmentRef>.Fail(order.Error!);
        }

        var body = order.Value;
        if (body.Id != orderId || body.SellerId != call.Account.SellerId || (packId is not null && body.PackId != packId))
        {
            return ConnectorResult<ShipmentRef>.Fail(ConnectorError.NotFound());
        }

        return body.ShipmentId is { } shipment
            ? ConnectorResult<ShipmentRef>.Ok(new ShipmentRef(shipment))
            : ConnectorResult<ShipmentRef>.Fail(ConnectorError.Conflict(ChannelInvoiceCodes.NotRequired));
    }

    /// <summary>
    /// O envio do carrinho (CA 8): <c>GET /packs/{id}</c> (recurso principal) e os pedidos dele, até <see cref="MercadoLivreLimits.InvoicePackOrderReads"/>, cada um
    /// conferido pelo vendedor. Um envio só para todos: uma nota para o envio do carrinho. Mais de um envio, ou carrinho maior que o teto sem o envio do carrinho
    /// informado: a nota não vai pelo sistema ("envie a nota no Mercado Livre").
    /// </summary>
    private async Task<ConnectorResult<ShipmentRef>> PackShipmentAsync(ChannelCall call, string packId, ChannelCallMeter meter, CancellationToken cancellationToken)
    {
        meter.Count();
        var pack = await GetJsonAsync(call, "/packs/" + packId, root => MercadoLivreInvoices.ReadPack(root, packId), cancellationToken, forbiddenIsNotFound: true);
        if (!pack.IsSuccess)
        {
            return ConnectorResult<ShipmentRef>.Fail(pack.Error!);
        }

        var orders = pack.Value.Orders.Order(StringComparer.Ordinal).ToList();
        var shipments = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in orders.Take(MercadoLivreLimits.InvoicePackOrderReads))
        {
            var read = await OrderShipmentAsync(call, member, packId, meter, cancellationToken);
            if (read.IsSuccess)
            {
                shipments.Add(read.Value.Id);
            }
            else if (read.Error is not ConnectorError.ConflictError)
            {
                return read; // outro vendedor, outro carrinho, credencial, limite ou falha passageira
            }
        }

        if (pack.Value.ShipmentId is { } packShipment)
        {
            shipments.Add(packShipment);
        }

        if (shipments.Count == 0)
        {
            return ConnectorResult<ShipmentRef>.Fail(ConnectorError.Conflict(ChannelInvoiceCodes.NotRequired));
        }

        var unread = orders.Count > MercadoLivreLimits.InvoicePackOrderReads && pack.Value.ShipmentId is null;
        return shipments.Count > 1 || unread
            ? ConnectorResult<ShipmentRef>.Fail(ConnectorError.Rejected(MercadoLivreInvoices.MultipleShipmentsCode,
                MercadoLivreInvoices.Messages[MercadoLivreInvoices.MultipleShipmentsCode]))
            : ConnectorResult<ShipmentRef>.Ok(new ShipmentRef(shipments.Single()));
    }

    private sealed record ShipmentRef(string Id);

    private sealed record ShipmentRead(MercadoLivreInvoices.InvoiceShipment Shipment);
}
