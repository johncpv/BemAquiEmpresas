using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// O produto ou o preço mudou (MKT-06a CA 8; o disponível vem pelo consumidor único do aviso de estoque, <c>StockAvailabilityConsumer</c>): as pendências das fichas em Rascunho ou Pronta daquele produto são recalculadas. Roda no trabalho de
/// fundo dos eventos, no escopo do tenant que publicou o evento (o <c>tenantId</c> vem com o evento), e nunca chama o canal. O mínimo não tem evento (depende do
/// custo): a conferência de hora em hora do preço recalcula as fichas abertas. Sem o módulo <c>marketplaces</c> liberado, nada.
/// </summary>
public sealed class ListingDraftConsumers(
    IMarketplacesDb db, ListingDraftIssueCalculator calculator, ListingMediaService media, ListingProductWatcher productWatcher, TenantContextHolder tenant)
    : IIntegrationEventConsumer<ProductChanged>, IIntegrationEventConsumer<PriceChanged>, IIntegrationEventConsumer<PriceListRepriced>
{
    private bool Released => tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) == true;

    public async Task HandleAsync(ProductChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (Released)
        {
            // MKT-06c CA 3: a foto escolhida que saiu ou foi trocada na galeria sai da ficha (com o aviso) antes do recálculo.
            await media.ReconcileGalleryAsync(integrationEvent.ProductId, cancellationToken);
            await calculator.RecalculateForProductsAsync([integrationEvent.ProductId], cancellationToken);
            // MKT-06f CA 6: a ficha publicada daquele produto ganha "O produto mudou" (nada vai ao canal).
            await productWatcher.CheckAsync(integrationEvent.ProductId, cancellationToken);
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
}
