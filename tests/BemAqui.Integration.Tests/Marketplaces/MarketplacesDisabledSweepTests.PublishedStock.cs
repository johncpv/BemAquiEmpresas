using BemAqui.Host.Persistence;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-00g1 CA 1: sem <c>marketplaces</c> liberado, uma conta com as chaves ligadas e um vínculo confirmado não ganham alvo de estoque publicado quando o produto é
    /// desativado (o consumidor de <c>ProductChanged</c> não reage) nem quando o item tem movimento (entrada e reserva de pedido); nenhum pedido de chamada nasce.
    /// </summary>
    private async Task PublishedStockDoesNothingAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            Guid accountId;
            Guid product = Guid.NewGuid();
            Guid item;
            Guid location;
            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
                var unit = await db.Units.Where(u => u.Code == "UN").Select(u => u.Id).FirstAsync();
                var created = new Item { Type = ItemType.RawMaterial, Code = "PSW-" + Guid.NewGuid().ToString("N")[..8], Name = "Peça publicada", UnitId = unit, Ncm = "84313110", CreatedAt = DateTimeOffset.UtcNow };
                var place = new Location { Code = "PSW-" + Guid.NewGuid().ToString("N")[..6], Name = "Publicado", CreatedAt = DateTimeOffset.UtcNow };
                db.Items.Add(created);
                db.Locations.Add(place);
                var account = ChannelAccount.Connect("test", "S" + Guid.NewGuid().ToString("N")[..12], "Loja Teste", null, DateTimeOffset.UtcNow).Value;
                account.SetImportOrders(true, Guid.NewGuid(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
                account.SetStockParameters(place.Id, 1m).IsSuccess.Should().BeTrue();
                account.TurnOnPublishStock(Guid.NewGuid(), DateTimeOffset.UtcNow, OtherSystemAnswers.No).IsSuccess.Should().BeTrue();
                db.ChannelAccounts.Add(account);
                var listing = Listing.Create(account.Id, new ListingSnapshot("P1", "Mesa", "X", null, ListingStatus.Active, ListingFulfillment.Seller, false, 10m, 1m, null, null, []),
                    "hP1", false, DateTimeOffset.UtcNow);
                db.Listings.Add(listing);
                db.ListingLinks.Add(ListingLink.Confirm(account.Id, listing.Id, null, product, 1, ListingLinkSource.Manual, Guid.NewGuid(), DateTimeOffset.UtcNow));
                await db.SaveChangesAsync();
                (accountId, item, location) = (account.Id, created.Id, place.Id);

                await ActivatorUtilities.CreateInstance<BemAqui.Marketplaces.Application.Links.ProductLinkConsumer>(scope.ServiceProvider)
                    .HandleAsync(new BemAqui.Catalog.Contracts.ProductChanged(product), CancellationToken.None);
            }

            await using (var move = await _harness.ScopeAsync(tenant))
            {
                var db = move.ServiceProvider.GetRequiredService<TenantDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync();
                (await move.ServiceProvider.GetRequiredService<IStockMovements>().PostManyAsync(
                    [new StockPosting(StockMovementType.Receipt, item, location, null, 5m, 10m, StockSources.GoodsReceipt, Guid.NewGuid())])).IsSuccess.Should().BeTrue();
                (await move.ServiceProvider.GetRequiredService<ISalesReservations>().ReserveAsync(
                    new SourceReservationRequest("SalesOrder", Guid.NewGuid(), location, [new SourceReservationLine(item, 2m)], null, "Pedido da varredura"))).Reserved.Should().BeTrue();
                await db.SaveChangesAsync();
                await transaction.CommitAsync();
            }

            // MKT-00g2 CA 1: o interesse responde vazio e o aviso de disponível não vira pedido de envio nem conferência.
            await using (var notice = await _harness.ScopeAsync(tenant))
            {
                (await ActivatorUtilities.CreateInstance<BemAqui.Marketplaces.Application.Stock.MarketplacesStockInterest>(notice.ServiceProvider).WantsAsync([item])).Should().BeEmpty();
                var consumer = ActivatorUtilities.CreateInstance<BemAqui.Marketplaces.Application.Stock.StockAvailabilityConsumer>(notice.ServiceProvider);
                await consumer.HandleAsync(new StockAvailabilityChanged(item, location), CancellationToken.None);
                await consumer.HandleAsync(new StockAvailabilityBulkChanged(location), CancellationToken.None);
            }

            await _harness.WithDbAsync(tenant, async db =>
            {
                var links = db.ListingLinks.Where(k => k.AccountId == accountId).Select(k => k.Id);
                (await db.PublishedStates.AsNoTracking().CountAsync(s => links.Contains(s.LinkId))).Should().Be(0, "sem o módulo, nenhum alvo é gravado");
                (await db.SyncRequests.AsNoTracking().CountAsync(r => r.AccountId == accountId)).Should().Be(0, "nenhum pedido de chamada nasce");
                return 0;
            });
        }
    }
}
