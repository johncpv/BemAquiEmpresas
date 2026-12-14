using System.Net;
using System.Text;
using System.Text.Json;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Conector do Mercado Livre, grupo de tarifas e repasses (MKT-01h): lê as tarifas de um pedido (pedido e custos do envio) e o relatório de liberações do Mercado Pago
/// e os traduz para os tipos neutros da base. <b>Só lê</b> e não decide: título, conferência e confirmação são da base (MKT-00l, 00m1 e 00m2). Sempre com o
/// autenticador da conta dona que a fila entrega; o acesso ao relatório é o mesmo da conta do canal (nunca usuário, senha ou credencial do Mercado Pago) e fica
/// desligado até a MKT-000b confirmar que ele alcança o relatório (<see cref="MercadoLivreOptions.PayoutReportByApi"/>).
/// </summary>
public sealed partial class MercadoLivreConnector
{
    /// <summary>Host da API de relatórios do Mercado Pago (a confirmar na MKT-000b). Só entra na lista de hosts com o caminho A ligado.</summary>
    public const string PayoutHost = "api.mercadopago.com";

    public const string PayoutListPath = "/v1/account/release_report/list";

    public const string PayoutReportPath = "/v1/account/release_report";

    /// <summary>Marca do passo "relatório pedido, aguardando o canal gerar".</summary>
    public const string RequestedMark = "requested";

    public const string PayoutAccessDeniedCode = "payout_access_denied";

    public const string PayoutAccessDeniedMessage = "O acesso da conta do Mercado Livre não alcança o relatório de repasses: envie o relatório do canal pela tela de Repasses.";

    public const string PayoutUnreadableCode = "payout_report_unreadable";

    private bool PayoutByApi => options?.Value.PayoutReportByApi == true;

    /// <summary>O host do relatório só é aceito com o caminho A ligado (CA 8); mesmas regras dos outros hosts: <c>https</c>, porta padrão, sem usuário.</summary>
    private bool IsAllowedPayoutUri(Uri? uri) =>
        PayoutByApi && uri is { IsAbsoluteUri: true } && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo)
        && string.Equals(uri.IdnHost, PayoutHost, StringComparison.OrdinalIgnoreCase);

    // ---- tarifas do pedido (CA 2 a 6)

    /// <summary>Até duas chamadas por pedido: o pedido e os custos do envio.</summary>
    public int GetOrderFeesCalls => MercadoLivreLimits.GetOrderFeesCalls;

    /// <summary>
    /// As tarifas de um pedido (CA 2 a 6): <c>GET /orders/{id}</c> (tarifa de venda por linha e data prevista do repasse) e, com envio, <c>GET /shipments/{id}/costs</c>
    /// (frete do vendedor e descontos do canal). O id é conferido antes de montar a URL: a chave de carrinho (<c>pack-{id}</c>) não é pedido e é recusada sem chamar
    /// (a base lê pelos pedidos do carrinho). 403 no próprio pedido é "não é desta conta" (<c>NotFound</c>); nos custos do envio, a recusa neutra (o pedido fica
    /// "Tarifas a confirmar", nenhum frete é inventado). Pedido de outro vendedor: <c>NotFound</c> antes de qualquer outra chamada.
    /// </summary>
    public async Task<ConnectorResult<ChannelFeesData>> GetOrderFeesAsync(ChannelCall call, string orderId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (!MercadoLivreOrders.IsNumericId(orderId) || !IsNumericId(call.Account.SellerId))
        {
            return ConnectorResult<ChannelFeesData>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        var order = await GetJsonAsync(call, "/orders/" + orderId, MercadoLivreFees.ReadOrder, cancellationToken, forbiddenIsNotFound: true);
        if (!order.IsSuccess)
        {
            return ConnectorResult<ChannelFeesData>.Fail(order.Error!);
        }

        var body = order.Value;
        if (body.Id != orderId || body.SellerId != call.Account.SellerId)
        {
            return ConnectorResult<ChannelFeesData>.Fail(ConnectorError.NotFound());
        }

        var fees = new List<ChannelFeeData>(body.Fees);
        if (body.ShipmentId is { } shipmentId)
        {
            var costs = await GetJsonAsync(call, "/shipments/" + shipmentId + "/costs",
                root => MercadoLivreFees.ReadShipmentCosts(root, shipmentId, call.Account.SellerId) is { } list ? new CostsRead(list) : null, cancellationToken);
            if (!costs.IsSuccess)
            {
                return ConnectorResult<ChannelFeesData>.Fail(costs.Error!);
            }

            fees.AddRange(costs.Value.Fees);
        }

        return ConnectorResult<ChannelFeesData>.Ok(new ChannelFeesData(body.Currency ?? string.Empty, body.OrderTotal, fees, body.ExpectedPayout));
    }

    private sealed record CostsRead(IReadOnlyList<ChannelFeeData> Fees);

    // ---- relatório de repasses (CA 7 a 18)

    /// <summary>Um passo faz até duas chamadas: a lista e o pedido do relatório, ou a lista e o download.</summary>
    public int PayoutReportCalls => MercadoLivreLimits.PayoutReportCalls;

    /// <summary>Página do Mercado Pago onde o lojista baixa o relatório de liberações (a confirmar na MKT-000b).</summary>
    public Uri? PayoutReportPageUrl { get; } = new("https://www.mercadopago.com.br/balance/reports/release");

    /// <summary>Lê o arquivo enviado por uma pessoa (CA 12 a 18): o relatório não diz de quem é, e a base confere a conta pelos pedidos (CA 11).</summary>
    public PayoutReportRaw? ParsePayoutFile(ReadOnlyMemory<byte> content) => MercadoLivrePayouts.Parse(content.Span);

    /// <summary>A leitura de uma vez não existe neste canal: o relatório é gerado sob pedido. A base usa os passos (<see cref="GetPayoutReportStepAsync"/>).</summary>
    public async Task<ConnectorResult<PayoutReportRaw>> GetPayoutReportAsync(ChannelCall call, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var step = await GetPayoutReportStepAsync(call, from, to, null, cancellationToken);
        return !step.IsSuccess ? ConnectorResult<PayoutReportRaw>.Fail(step.Error!)
            : step.Value.Report is { } report ? ConnectorResult<PayoutReportRaw>.Ok(report)
            : ConnectorResult<PayoutReportRaw>.Fail(ConnectorError.Transient());
    }

    /// <summary>
    /// Um passo do caminho A (CA 7): a lista de relatórios gerados; com o do período pronto, o download e a leitura (o mesmo leitor do arquivo enviado); sem ele, no
    /// primeiro passo o pedido de geração e, nos seguintes, "ainda gerando". Download que ainda não existe (404): "ainda gerando". Com o caminho A desligado, a recusa
    /// "não disponível por acesso direto" sem chamar nada (CA 9). 403 do Mercado Pago: a mesma recusa (o acesso não alcança o relatório); o job não falha.
    /// </summary>
    public async Task<ConnectorResult<PayoutReportStep>> GetPayoutReportStepAsync(ChannelCall call, DateOnly from, DateOnly to, string? pending, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (!PayoutByApi)
        {
            return ConnectorResult<PayoutReportStep>.Fail(ConnectorError.Rejected("payouts_not_supported", "Este canal ainda não informa os repasses: envie o arquivo do canal."));
        }

        if (!IsNumericId(call.Account.SellerId) || from > to)
        {
            return ConnectorResult<PayoutReportStep>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        var (begin, end) = MercadoLivrePayouts.Period(from, to);
        using (var list = new HttpRequestMessage(HttpMethod.Get, "https://" + PayoutHost + PayoutListPath))
        {
            await call.Authenticator.ApplyAsync(list, cancellationToken);
            var found = await SendAsync(list, body => ReadJson(body, root => MercadoLivrePayouts.FindReport(root, begin, end)), PayoutErrors, cancellationToken);
            if (!found.IsSuccess)
            {
                return ConnectorResult<PayoutReportStep>.Fail(found.Error!);
            }

            if (found.Value.Length > 0)
            {
                return await DownloadAsync(call, found.Value, from, to, pending, cancellationToken);
            }
        }

        if (pending is not null)
        {
            return ConnectorResult<PayoutReportStep>.Ok(PayoutReportStep.Generating(pending));
        }

        using var create = new HttpRequestMessage(HttpMethod.Post, "https://" + PayoutHost + PayoutReportPath)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new Dictionary<string, string> { ["begin_date"] = MercadoLivrePayouts.Iso(begin), ["end_date"] = MercadoLivrePayouts.Iso(end) }),
                Encoding.UTF8, "application/json"),
        };
        await call.Authenticator.ApplyAsync(create, cancellationToken);
        var created = await SendAsync(create, static _ => ConnectorResult<string>.Ok(RequestedMark), PayoutErrors, cancellationToken);
        return created.IsSuccess
            ? ConnectorResult<PayoutReportStep>.Ok(PayoutReportStep.Generating(RequestedMark))
            : ConnectorResult<PayoutReportStep>.Fail(created.Error!);
    }

    private async Task<ConnectorResult<PayoutReportStep>> DownloadAsync(ChannelCall call, string file, DateOnly from, DateOnly to, string? pending, CancellationToken cancellationToken)
    {
        // O nome já passou pelo padrão do leitor da lista; ainda assim vai escapado e nunca é um endereço devolvido pelo canal.
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + PayoutHost + PayoutReportPath + "/" + Uri.EscapeDataString(file));
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        var read = await SendAsync(request, body => MercadoLivrePayouts.Parse(body, call.Account.SellerId, from, to) is { } report
            ? ConnectorResult<PayoutReportRaw>.Ok(report)
            : ConnectorResult<PayoutReportRaw>.Fail(ConnectorError.Rejected(PayoutUnreadableCode, "O relatório de repasses do canal veio fora do formato conhecido.")),
            PayoutErrors, cancellationToken, MercadoLivrePayouts.MaxBytes);
        if (!read.IsSuccess)
        {
            return read.Error is ConnectorError.NotFoundError
                ? ConnectorResult<PayoutReportStep>.Ok(PayoutReportStep.Generating(pending ?? RequestedMark))
                : ConnectorResult<PayoutReportStep>.Fail(read.Error!);
        }

        return ConnectorResult<PayoutReportStep>.Ok(PayoutReportStep.Ready(read.Value));
    }

    /// <summary>Erros do Mercado Pago: os da API de recurso, com o 403 como "o acesso não alcança o relatório" (recusa, não credencial vencida).</summary>
    private static ConnectorError PayoutErrors(HttpStatusCode status, ReadOnlySpan<byte> body, TimeSpan? retryAfter) =>
        status == HttpStatusCode.Forbidden
            ? ConnectorError.Rejected(PayoutAccessDeniedCode, PayoutAccessDeniedMessage)
            : MercadoLivreErrors.FromApiResponse(status, body, retryAfter);

    private static ConnectorResult<T> ReadJson<T>(byte[] body, Func<JsonElement, T?> read)
        where T : class
    {
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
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
    }
}
