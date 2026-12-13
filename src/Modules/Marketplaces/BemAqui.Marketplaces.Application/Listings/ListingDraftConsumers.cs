using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// O produto, o preço ou o disponível mudou (MKT-06a CA 8): as pendências das fichas em Rascunho ou Pronta daquele produto são recalculadas. Roda no trabalho de
/// fundo dos eventos, no escopo do tenant que publicou o evento (o <c>tenantId</c> vem com o evento), e nunca chama o canal. O mínimo não tem evento (depende do
/// custo): a conferência de hora em hora do preço recalcula as fichas abertas. Sem o módulo <c>marketplaces</c> liberado, nada.
/// </summary>
public sealed class ListingDraftConsumers(
    IMarketplacesDb db, ListingDraftIssueCalculator calculator, ISellableProducts sellable, IKits kits, TenantContextHolder tenant)
    : IIntegrationEventConsumer<ProductChanged>, IIntegrationEventConsumer<PriceChanged>, IIntegrationEventConsumer<PriceListRepriced>,
        IIntegrationEventConsumer<StockAvailabilityChanged>
{
    private bool Released => tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) == true;

    public async Task HandleAsync(ProductChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (Released)
        {
            await calculator.RecalculateForProductsAsync([integrationEvent.ProductId], cancellationToken);
        }
    }

    public async Task HandleAsync(PriceChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (Released)
        {
            await calculator.RecalculateForProductsAsync([integrationEvent.ProductId], cancellationToken);
        }
    }

    public async Task HandleAsync(PriceListRepriced integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (!Released)
        {
            return;
        }

        // A tabela inteira mudou: as fichas das contas que apontam para ela (a padrão e a promoção valem para todas: a conferência de hora em hora cobre).
        var listId = integrationEvent.PriceListId;
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => a.PriceListId == listId).Select(a => a.Id).ToArrayAsync(cancellationToken);
        if (accounts.Length > 0)
        {
            await calculator.RecalculateForAccountsAsync(accounts, cancellationToken);
        }
    }

    public async Task HandleAsync(StockAvailabilityChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (!Released)
        {
            return;
        }

        // O produto do item e, quando o item é componente, os kits que o usam (o kit não tem estoque próprio).
        var products = await sellable.ItemLinksAsync(null, [integrationEvent.ItemId], cancellationToken);
        var usedBy = await kits.UsingComponentsAsync([integrationEvent.ItemId], cancellationToken);
        await calculator.RecalculateForProductsAsync(products.Select(p => p.ProductId).Concat(usedBy.Select(k => k.ProductId)).Distinct().ToArray(), cancellationToken);
    }
}
