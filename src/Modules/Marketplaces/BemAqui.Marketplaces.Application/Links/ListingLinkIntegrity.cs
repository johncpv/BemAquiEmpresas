using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Links;

/// <summary>
/// Conferência dos vínculos depois de uma releitura (MKT-01c CA 9 a 11): o vínculo confirmado que não bate mais com o anúncio (a variação vinculada sumiu do canal, ou
/// o anúncio ganhou ou perdeu variações) ganha a pendência "O anúncio mudou no canal e não bate com o vínculo" e deixa de valer para estoque, preço e pedido. O vínculo
/// antigo nunca é reaproveitado: a pendência só fecha quando alguém desvincula. As outras variações não mudam. Só lê e grava tabelas do próprio módulo.
/// </summary>
public sealed class ListingLinkIntegrity(IMarketplacesDb db, TimeProvider clock)
{
    /// <summary>Confere os vínculos confirmados dos anúncios dados e abre a pendência onde faltar. Devolve quantas pendências abriu.</summary>
    public async Task<int> CheckAsync(IReadOnlyCollection<Guid> listingIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listingIds);
        if (listingIds.Count == 0)
        {
            return 0;
        }

        var ids = listingIds.Distinct().ToList();
        var listings = await db.Listings.AsNoTracking().Where(l => ids.Contains(l.Id))
            .Select(l => new { l.Id, l.HasVariations, Removed = l.Variations.Where(v => v.RemovedAt != null).Select(v => v.Id).ToList() })
            .ToDictionaryAsync(l => l.Id, cancellationToken);
        var links = await db.ListingLinks.AsNoTracking().Where(k => ids.Contains(k.ListingId) && k.Status == ListingLinkStatus.Confirmed)
            .Select(k => new { k.Id, k.ListingId, k.VariationId }).ToListAsync(cancellationToken);
        var broken = links.Where(k => listings.TryGetValue(k.ListingId, out var l)
                && !ListingLinkIssueKinds.Matches(l.HasVariations, k.VariationId, k.VariationId is { } v && l.Removed.Contains(v)))
            .Select(k => k.Id).ToList();
        if (broken.Count == 0)
        {
            return 0;
        }

        var already = await db.ListingLinkIssues.AsNoTracking()
            .Where(i => broken.Contains(i.LinkId) && i.Kind == ListingLinkIssueKinds.ListingChanged && i.ResolvedAt == null).Select(i => i.LinkId).ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var added = new List<ListingLinkIssue>();
        foreach (var id in broken.Except(already))
        {
            var issue = ListingLinkIssue.Open(id, ListingLinkIssueKinds.ListingChanged, now);
            db.ListingLinkIssues.Add(issue);
            added.Add(issue);
        }

        if (added.Count == 0)
        {
            return 0;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ListingLinkIssue.OpenIndex))
        {
            // Duas releituras do mesmo anúncio ao mesmo tempo: a outra já abriu a pendência. Nada a refazer.
            foreach (var issue in added)
            {
                db.Entry(issue).State = EntityState.Detached;
            }

            return 0;
        }

        return added.Count;
    }
}
