using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>MKT-06i: a leitura do anúncio para a adoção (só leitura, nunca escrita).</summary>
public sealed partial class MercadoLivreConnector
{
    /// <summary>A leitura da adoção faz até duas chamadas: o anúncio e a descrição.</summary>
    public int ReadListingContentCalls => 2;

    /// <summary>
    /// <c>GET /items/{id}</c> (o recurso principal: 403 vira <c>NotFound</c>, igual ao de inexistente) e <c>GET /items/{id}/description</c> (secundário: 403 vira
    /// "não foi possível ler a descrição"; 404 é anúncio sem descrição). Limite, erro do servidor e acesso vencido seguem a fila (a leitura inteira volta).
    /// </summary>
    public async Task<ConnectorResult<ListingContentRead>> ReadListingContentAsync(
        ChannelCall call, string listingId, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(meter);
        if (IsAppCall(call))
        {
            return AccountOnly<ListingContentRead>();
        }

        if (!MercadoLivreListings.IsListingId(listingId))
        {
            return Invalid<ListingContentRead>();
        }

        meter.Count();
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + "/items/" + listingId);
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        var item = await SendAsync(request, body =>
            {
                if (MercadoLivreListings.ReadSingle(body) is not { } data)
                {
                    return Invalid<ListingContentRead>();
                }

                var (condition, group) = MercadoLivreListings.AdoptionFacts(body);
                return ConnectorResult<ListingContentRead>.Ok(new ListingContentRead(data, null, condition, group, []));
            },
            Errors(false, true), cancellationToken, MercadoLivreLimits.MaxListingResponseBytes);
        if (!item.IsSuccess)
        {
            return item;
        }

        var description = await PublishGetAsync(call, "/items/" + listingId + "/description", root => new Box<string?>(MercadoLivreListings.ReadDescription(root)),
            false, false, MercadoLivreLimits.MaxResponseBytes, cancellationToken, meter);
        if (description.IsSuccess)
        {
            return ConnectorResult<ListingContentRead>.Ok(item.Value with { Description = description.Value.Value });
        }

        return description.Error switch
        {
            ConnectorError.NotFoundError => item,
            ConnectorError.RejectedError { Code: PublishForbiddenCode } => ConnectorResult<ListingContentRead>.Ok(item.Value with { Unreadable = [AdoptionParts.Description] }),
            _ => ConnectorResult<ListingContentRead>.Fail(description.Error!),
        };
    }
}
