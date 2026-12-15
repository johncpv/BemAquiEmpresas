using BemAqui.Catalog.Contracts;
using BemAqui.Host.Persistence;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-06a CA 2: sem <c>marketplaces</c> liberado, uma ficha que já exista não é recalculada pelos avisos de produto, preço e disponível (nenhuma pendência, nenhuma
    /// hora de recálculo), o item dela não pede o aviso de disponível e o anúncio importado continua "importado", sem ficha. As rotas novas já estão na varredura
    /// de rotas (403 <c>module_not_released</c>) e a tela do produto sem "Publicar" está na varredura do front.
    /// </summary>
    private async Task ListingDraftDoesNothingAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var product = Guid.NewGuid();
            var item = Guid.NewGuid();
            Guid draftId;
            Guid listingId;
            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
                var account = ChannelAccount.Connect("test", "S" + Guid.NewGuid().ToString("N")[..12], "Loja Ficha", null, DateTimeOffset.UtcNow).Value;
                db.ChannelAccounts.Add(account);
                var draft = ListingDraft.Create(account.Id, product, item, null, "Mesa", null, null, null, "MESA", null, DateTimeOffset.UtcNow);
                db.ListingDrafts.Add(draft);
                var listing = Listing.Create(account.Id, new ListingSnapshot("DRF" + Guid.NewGuid().ToString("N")[..8], "Mesa no canal", null, null, ListingStatus.Active,
                    ListingFulfillment.Seller, false, 10m, 1m, null, null, []), "h", false, DateTimeOffset.UtcNow);
                db.Listings.Add(listing);
                await db.SaveChangesAsync();
                draftId = draft.Id;
                listingId = listing.Id;

                var consumers = ActivatorUtilities.CreateInstance<ListingDraftConsumers>(scope.ServiceProvider);
                await consumers.HandleAsync(new ProductChanged(product), CancellationToken.None);
                await consumers.HandleAsync(new PriceChanged(Guid.NewGuid(), product, 10m, 12m, 2, DateTimeOffset.UtcNow), CancellationToken.None);
                await ActivatorUtilities.CreateInstance<BemAqui.Marketplaces.Application.Stock.StockAvailabilityConsumer>(scope.ServiceProvider)
                    .HandleAsync(new StockAvailabilityChanged(item, Guid.NewGuid()), CancellationToken.None);
                (await ActivatorUtilities.CreateInstance<MarketplacesStockInterest>(scope.ServiceProvider).WantsAsync([item])).Should().BeEmpty();
            }

            await _harness.WithDbAsync(tenant, async db =>
            {
                var draft = await db.ListingDrafts.AsNoTracking().SingleAsync(d => d.Id == draftId);
                (draft.Status, draft.IssuesAt).Should().Be((ListingDraftStatus.Draft, (DateTimeOffset?)null), "sem o módulo, nada recalcula");
                (await db.ListingDraftIssues.AsNoTracking().CountAsync(i => i.DraftId == draftId)).Should().Be(0);
                var listing = await db.Listings.AsNoTracking().SingleAsync(l => l.Id == listingId);
                (listing.Origin, listing.DraftId).Should().Be((ListingOrigin.Imported, (Guid?)null));
                return 0;
            });
        }
    }
}
