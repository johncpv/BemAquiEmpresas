using System.Globalization;
using BemAqui.Marketplaces.Application.Connectors;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Conector do Mercado Livre, grupo de pós-venda (MKT-01i): lê as reclamações, devoluções e mediações de um pedido. <b>Só lê</b> (CA 11): nada é respondido,
/// aceito ou recusado no canal. Sempre com o autenticador da conta dona que a fila entrega. O texto do comprador, as mensagens e os anexos não saem daqui (CA 8).
/// </summary>
public sealed partial class MercadoLivreConnector
{
    /// <summary>A busca de reclamações do pedido; as leituras de devolução são cobradas depois, pelo que foi feito.</summary>
    public int GetIncidentsCalls => 1;

    public string? IncidentReasonName(string code) => MercadoLivreIncidents.ReasonName(code);

    public string? IncidentOutcomeName(string code) => MercadoLivreIncidents.OutcomeName(code);

    /// <summary>
    /// As ocorrências de um pedido (CA 2 a 10): <c>GET /post-purchase/v1/claims/search?resource=order&amp;resource_id={pedido}&amp;limit=…</c> e, para cada reclamação
    /// com devolução (até <see cref="MercadoLivreIncidents.MaxReturnReads"/>), <c>GET /post-purchase/v2/claims/{id}/returns</c>. 403 na busca, que é o recurso
    /// principal, é "o pedido não é desta conta" (<c>NotFound</c>); na devolução (sub-recurso) a devolução entra sem o andamento. Credencial vencida, limite de
    /// chamadas e falha passageira param a leitura para a fila tentar de novo.
    /// </summary>
    public async Task<ConnectorResult<ChannelIncidentPage>> GetIncidentsAsync(ChannelCall call, string orderId, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(meter);
        if (!MercadoLivreOrders.IsNumericId(orderId) || !IsNumericId(call.Account.SellerId))
        {
            return ConnectorResult<ChannelIncidentPage>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        var seller = call.Account.SellerId;
        meter.Count();
        var search = await GetJsonAsync(call,
            "/post-purchase/v1/claims/search?resource=order&resource_id=" + orderId + "&limit=" + MercadoLivreIncidents.SearchPageSize.ToString(CultureInfo.InvariantCulture),
            root => MercadoLivreIncidents.ReadSearch(root, orderId, seller) is { } claims ? new ClaimsRead(claims) : null, cancellationToken, forbiddenIsNotFound: true);
        if (!search.IsSuccess)
        {
            return ConnectorResult<ChannelIncidentPage>.Fail(search.Error!);
        }

        var incidents = new List<ChannelIncidentData>();
        var notes = new List<ChannelOrderNote>();
        var returnReads = 0;
        foreach (var claim in search.Value.Claims)
        {
            var data = claim.Data;
            if (claim.Note is { } note)
            {
                notes.Add(note);
            }

            if (claim.ReturnClaimId is { } claimId && returnReads < MercadoLivreIncidents.MaxReturnReads)
            {
                returnReads++;
                meter.Count();
                var read = await GetJsonAsync(call, "/post-purchase/v2/claims/" + claimId + "/returns",
                    root => MercadoLivreIncidents.ReadReturn(root) is { } r ? new ReturnRead(r.Code, r.Coming, r.Unknown) : null, cancellationToken);
                if (!read.IsSuccess && read.Error is ConnectorError.UnauthorizedError or ConnectorError.AppUnauthorizedError or ConnectorError.RateLimitedError
                    or ConnectorError.TransientError)
                {
                    return ConnectorResult<ChannelIncidentPage>.Fail(read.Error);
                }

                if (read.IsSuccess)
                {
                    // CA 3: a devolução diz se a mercadoria está a caminho ou já foi recebida (pela loja ou pelo canal). Fechada, vale o resultado da reclamação.
                    data = data with { Outcome = data.Status == "Closed" && data.Outcome is not null ? data.Outcome : read.Value.Code, ReturnApproved = read.Value.Coming };
                    if (read.Value.Unknown)
                    {
                        notes.Add(new ChannelOrderNote(ChannelOrderNoteKinds.UnknownIncident, "return"));
                    }
                }
            }

            incidents.Add(data);
        }

        return ConnectorResult<ChannelIncidentPage>.Ok(new ChannelIncidentPage(incidents, notes));
    }

    private sealed record ClaimsRead(IReadOnlyList<MercadoLivreIncidents.ClaimRead> Claims);

    private sealed record ReturnRead(string Code, bool Coming, bool Unknown);
}
