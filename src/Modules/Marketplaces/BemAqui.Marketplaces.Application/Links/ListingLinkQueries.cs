using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Links;

/// <summary>As quatro abas-filtro da tela de anúncios (CA 20), na ordem em que a tela procura a primeira com pendência.</summary>
public static class LinkTabs
{
    public const string Unlinked = "unlinked";
    public const string Suggested = "suggested";
    public const string Linked = "linked";
    public const string WithIssue = "issues";

    public static bool IsKnown(string? tab) => tab is Unlinked or Suggested or Linked or WithIssue;
}

/// <summary>
/// Filtros e contagens das abas, no servidor (CA 20). Um anúncio é "Sem vínculo" quando ele (sem variações) ou alguma variação ativa não tem vínculo nem sugestão;
/// "Sugestão de vínculo" quando tem alguma sugestão; "Com erro" quando algum vínculo confirmado tem pendência aberta; "Vinculados" quando tem vínculo confirmado e
/// não está em nenhuma das outras. Também a regra "só confirmado vale" em forma de consulta, para as próximas histórias.
/// </summary>
public static class ListingLinkQueries
{
    /// <summary>Vínculos que valem (confirmados, não excluídos e sem pendência aberta): estoque, preço e pedido só usam estes (CA 6).</summary>
    public static IQueryable<ListingLink> Effective(IMarketplacesDb db)
    {
        ArgumentNullException.ThrowIfNull(db);
        var open = db.ListingLinkIssues.Where(i => i.ResolvedAt == null).Select(i => i.LinkId);
        return db.ListingLinks.Where(k => k.Status == ListingLinkStatus.Confirmed && !open.Contains(k.Id));
    }

    public static IQueryable<Listing> InTab(this IQueryable<Listing> query, IMarketplacesDb db, string tab)
    {
        ArgumentNullException.ThrowIfNull(db);
        var links = db.ListingLinks;
        var open = db.ListingLinkIssues.Where(i => i.ResolvedAt == null).Select(i => i.LinkId);
        return tab switch
        {
            LinkTabs.Unlinked => query.Where(l =>
                (!l.HasVariations && !links.Any(k => k.ListingId == l.Id && k.VariationId == null))
                || (l.HasVariations && l.Variations.Any(v => v.RemovedAt == null && !links.Any(k => k.VariationId == v.Id)))),
            LinkTabs.Suggested => query.Where(l => links.Any(k => k.ListingId == l.Id && k.Status == ListingLinkStatus.Suggested)),
            LinkTabs.WithIssue => query.Where(l => links.Any(k => k.ListingId == l.Id && k.Status == ListingLinkStatus.Confirmed && open.Contains(k.Id))),
            LinkTabs.Linked => query.Where(l =>
                links.Any(k => k.ListingId == l.Id && k.Status == ListingLinkStatus.Confirmed)
                && !links.Any(k => k.ListingId == l.Id && k.Status == ListingLinkStatus.Suggested)
                && !links.Any(k => k.ListingId == l.Id && k.Status == ListingLinkStatus.Confirmed && open.Contains(k.Id))
                && !((!l.HasVariations && !links.Any(k => k.ListingId == l.Id && k.VariationId == null))
                    || (l.HasVariations && l.Variations.Any(v => v.RemovedAt == null && !links.Any(k => k.VariationId == v.Id))))),
            _ => query,
        };
    }

    /// <summary>Contagens das quatro abas para as contas dadas (nulo = todas), só anúncios que não sumiram do canal.</summary>
    public static async Task<LinkTabCounts> CountsAsync(IMarketplacesDb db, Guid? accountId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var active = db.Listings.AsNoTracking().Where(l => l.RemovedAt == null && (accountId == null || l.AccountId == accountId));
        return new LinkTabCounts(
            await active.InTab(db, LinkTabs.Unlinked).CountAsync(cancellationToken),
            await active.InTab(db, LinkTabs.Suggested).CountAsync(cancellationToken),
            await active.InTab(db, LinkTabs.Linked).CountAsync(cancellationToken),
            await active.InTab(db, LinkTabs.WithIssue).CountAsync(cancellationToken));
    }

    /// <summary>
    /// O peso dos sem vínculo (CA 17): a parte das vendas dos últimos 30 dias que vem dos anúncios da aba "Sem vínculo", em percentual arredondado. Nulo sem dado de
    /// venda (nenhuma venda informada): a frase não aparece.
    /// </summary>
    public static UnlinkedWeight? Weight(IReadOnlyDictionary<Guid, ListingSales> sales, IReadOnlyCollection<Guid> activeListings, IReadOnlyCollection<Guid> unlinked)
    {
        ArgumentNullException.ThrowIfNull(sales);
        ArgumentNullException.ThrowIfNull(activeListings);
        ArgumentNullException.ThrowIfNull(unlinked);
        var total = activeListings.Sum(id => sales.TryGetValue(id, out var s) ? Math.Max(0m, s.Units) : 0m);
        if (total <= 0m)
        {
            return null;
        }

        var part = unlinked.Sum(id => sales.TryGetValue(id, out var s) ? Math.Max(0m, s.Units) : 0m);
        return new UnlinkedWeight(unlinked.Count, (int)Math.Round(part * 100m / total, MidpointRounding.AwayFromZero));
    }
}
