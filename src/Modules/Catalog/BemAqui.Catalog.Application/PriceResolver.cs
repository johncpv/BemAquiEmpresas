using BemAqui.BuildingBlocks.Time;
using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>
/// <see cref="IPriceResolver"/> (CAT-03a CA 7): lê as tabelas candidatas do contexto (a padrão, as promoções do canal ou de todos, a do cliente e as
/// do canal da loja/aplicativo), filtra pela vigência de hoje em São Paulo, calcula o preço efetivo (<see cref="PriceListPrices"/>) e escolhe pela
/// ordem do <see cref="PriceListRules.Resolve"/>. Só leitura: sem a "Balcão" criada, a padrão não entra (tenant sem Catálogo não ganha linha).
/// </summary>
public sealed class PriceResolver(ICatalogDb db, PriceListPrices prices, TimeProvider clock) : IPriceResolver
{
    public async Task<IReadOnlyDictionary<Guid, ResolvedPrice>> ResolveAsync(IReadOnlyCollection<Guid> productIds, PriceContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        ArgumentNullException.ThrowIfNull(context);
        var resolved = new Dictionary<Guid, ResolvedPrice>();
        if (productIds.Count == 0)
        {
            return resolved;
        }

        var lists = await CandidatesAsync(context, cancellationToken);
        if (lists.Count == 0)
        {
            return resolved;
        }

        var effective = await prices.ForAsync(lists, productIds, cancellationToken);
        foreach (var productId in productIds.Distinct())
        {
            var candidates = lists.Where(l => effective.ContainsKey((l.Id, productId)))
                .Select(l => new PriceCandidate(l.Id, OriginOf(l), l.StoreId is not null || l.AppId is not null, effective[(l.Id, productId)]));
            if (PriceListRules.Resolve(candidates) is { } best)
            {
                var list = lists.First(l => l.Id == best.ListId);
                resolved[productId] = new ResolvedPrice(productId, best.Price, list.Id, list.Name, list.Version, list.IsDefault, (PriceOrigin)(int)best.Origin);
            }
        }

        return resolved;
    }

    /// <summary>As tabelas que podem valer no contexto, ativas e vigentes.</summary>
    internal async Task<List<PriceList>> CandidatesAsync(PriceContext context, CancellationToken ct)
    {
        var channel = Enum.Parse<PriceChannel>(context.Channel.ToString());
        var today = context.On ?? BusinessTime.Today(clock);
        var customerListId = context.CustomerId is { } customer
            ? await db.CustomerPriceLists.AsNoTracking().Where(c => c.PartyId == customer).Select(c => (Guid?)c.PriceListId).FirstOrDefaultAsync(ct)
            : null;
        var store = context.StoreId;
        var app = context.AppId;
        // MKT-00h CA 2 e 6: no canal Marketplace, a tabela de canal só vale se for a da conta (apontada no contexto) e a de cliente não entra.
        var marketplace = channel == PriceChannel.Marketplace;
        var accountListId = marketplace ? context.ChannelPriceListId : null;
        if (marketplace)
        {
            customerListId = null;
        }

        var lists = await db.PriceLists.AsNoTracking()
            .Where(l => l.IsActive && (l.IsDefault
                || (l.Kind == PriceListKind.Promotion && (l.AllChannels || l.Channel == channel) && (l.AppId == null || l.AppId == app))
                || (l.Kind == PriceListKind.Customer && l.Id == customerListId)
                || (l.Kind == PriceListKind.Channel && l.Channel == channel && (!marketplace || l.Id == accountListId)
                    && (l.StoreId == null || l.StoreId == store) && (l.AppId == null || l.AppId == app))))
            .ToListAsync(ct);
        return lists.Where(l => PriceListRules.IsInForce(l, today)).ToList();
    }

    private static PriceCandidateOrigin OriginOf(PriceList list) => list.IsDefault
        ? PriceCandidateOrigin.Default
        : list.Kind switch
        {
            PriceListKind.Promotion => PriceCandidateOrigin.Promotion,
            PriceListKind.Customer => PriceCandidateOrigin.Customer,
            _ => PriceCandidateOrigin.Channel,
        };
}
