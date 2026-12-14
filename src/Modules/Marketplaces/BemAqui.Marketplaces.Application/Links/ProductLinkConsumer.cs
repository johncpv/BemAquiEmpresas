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
        // Revisão B2: a situação do vínculo só muda quando a pendência abre (desativado) ou fecha (reativado); fora isso, só a troca de item recompõe.
        var statusChanged = inactive ? open.Count < confirmed.Count : open.Count > 0;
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

        // MKT-00g2: o produto desativado ou reativado, ou a troca de item (ou da composição do kit), recompõe o índice e a conferência leva o alvo novo ao canal.
        // Mudança que não mexe no item nem na situação (nome, descrição, preço) não pede nada (revisão B2).
        var confirmedLinks = links.Where(k => k.IsConfirmed).ToList();
        if (!statusChanged && !await signals.ItemsChangedAsync(confirmedLinks.Select(k => (k.Id, k.ProductId)).ToList(), cancellationToken))
        {
            return;
        }

        // O alvo só é regravado quando a situação ou o item mudou: o aviso de um produto que não mudou nada disso (o do cadastro, o da edição do nome) não grava
        // estado publicado (ler não grava alvo; sem isso, o aviso atrasado da criação do produto regravava o alvo de um vínculo recém-feito).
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

        foreach (var accountId in confirmedLinks.Select(k => k.AccountId).Distinct().ToList())
        {
            await signals.AccountChangedAsync(accountId, Domain.StockCauses.Links, cancellationToken: cancellationToken);
        }
    }
}
