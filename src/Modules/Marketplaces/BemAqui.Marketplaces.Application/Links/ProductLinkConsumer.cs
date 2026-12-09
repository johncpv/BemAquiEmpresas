using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Links;

/// <summary>
/// Produto mudou no Catálogo (MKT-00e2 CA 18): desativado ou excluído, cada vínculo confirmado com ele ganha a pendência "Produto vinculado está inativo"
/// (<c>listing_link_issues</c>) e deixa de valer até ser trocado; reativado, a pendência fecha. A sugestão para o produto inativo some (é só proposta). Sem o módulo
/// <c>marketplaces</c> liberado, nada é lido nem gravado (CA 1). O Catálogo não sabe que este consumidor existe (mão única).
/// </summary>
public sealed class ProductLinkConsumer(IMarketplacesDb db, ISellableProducts sellable, TenantContextHolder tenant, TimeProvider clock, Stock.PublishedStockService stock, Stock.StockSignals signals) : IIntegrationEventConsumer<ProductChanged>
{
    public async Task HandleAsync(ProductChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var links = await db.ListingLinks.Where(k => k.ProductId == integrationEvent.ProductId).ToListAsync(cancellationToken);
        if (links.Count == 0)
        {
            return;
        }

        var product = await sellable.FindAsync(integrationEvent.ProductId, cancellationToken);
        var inactive = product is null || !product.IsActive;
        var now = clock.GetUtcNow();
        var confirmed = links.Where(k => k.IsConfirmed).Select(k => k.Id).ToList();
        var open = await db.ListingLinkIssues.Where(i => confirmed.Contains(i.LinkId) && i.Kind == ListingLinkIssueKinds.ProductInactive && i.ResolvedAt == null).ToListAsync(cancellationToken);
        if (inactive)
        {
            var already = open.Select(i => i.LinkId).ToHashSet();
            foreach (var id in confirmed.Where(id => !already.Contains(id)))
            {
                db.ListingLinkIssues.Add(ListingLinkIssue.Open(id, ListingLinkIssueKinds.ProductInactive, now));
            }

            foreach (var suggestion in links.Where(k => !k.IsConfirmed))
            {
                db.ListingLinks.Remove(suggestion);
            }
        }
        else
        {
            foreach (var issue in open)
            {
                issue.Resolve(now);
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (BemAqui.BuildingBlocks.Persistence.DbErrors.IsUniqueViolation(ex, ListingLinkIssue.OpenIndex))
        {
            // Dois avisos do mesmo produto ao mesmo tempo (o reenvio do outbox ou outra mudança): o outro já abriu a pendência e zerou o alvo; nada a refazer aqui.
            return;
        }

        if (inactive)
        {
            // MKT-00g1 CA 7: produto desativado ou excluído leva o alvo do estoque publicado a zero (nada sai para o canal nesta história).
            await stock.ZeroForInactiveProductAsync(links.Where(k => k.IsConfirmed).ToList(), cancellationToken);
        }
        else
        {
            // Revisão, achado 5: produto reativado volta a ter alvo calculado (não fica em zero até a próxima mudança).
            await stock.RecalculateForLinksAsync(links.Where(k => k.IsConfirmed).ToList(), cancellationToken);
        }

        // MKT-00g2: o produto (ou a composição do kit) pode ter mudado de item; o índice de item para vínculo é recomposto e a conferência leva o alvo novo ao canal.
        foreach (var accountId in links.Where(k => k.IsConfirmed).Select(k => k.AccountId).Distinct().ToList())
        {
            await signals.AccountChangedAsync(accountId, Domain.StockCauses.Links, cancellationToken: cancellationToken);
        }
    }
}
