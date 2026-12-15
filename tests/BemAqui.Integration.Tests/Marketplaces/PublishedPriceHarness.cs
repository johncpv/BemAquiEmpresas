using BemAqui.Catalog.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Price;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Apoio do preço publicado (MKT-00h) sobre o host do envio de estoque (<see cref="StockSendHarness"/>): a tabela da conta nasce direto no banco (canal Marketplace),
/// o mínimo vem do <see cref="TestMinimumPrices"/> e a fila roda à mão. A chave de estoque fica desligada para o preço andar sozinho.
/// </summary>
internal sealed class PublishedPriceHarness(TenancyFixture tenancy)
{
    public StockSendHarness Stock { get; } = new(tenancy);

    /// <summary>Tabela do canal Marketplace com os preços dados (produto → preço).</summary>
    public Task<Guid> PriceListAsync(Tenant tenant, IReadOnlyDictionary<Guid, decimal> prices, bool marketplace = true) => Stock.WithDbAsync(tenant, async db =>
    {
        var list = new PriceList
        {
            Name = "Canal " + Guid.NewGuid().ToString("N")[..8], Kind = PriceListKind.Channel, Channel = marketplace ? PriceChannel.Marketplace : PriceChannel.Pos,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.PriceLists.Add(list);
        db.PriceListItems.AddRange(prices.Select(p => new PriceListItem { PriceListId = list.Id, ProductId = p.Key, Price = p.Value, UpdatedAt = DateTimeOffset.UtcNow }));
        await db.SaveChangesAsync();
        return list.Id;
    });

    public Task SetPriceAsync(Tenant tenant, Guid listId, Guid product, decimal price) => Stock.WithDbAsync(tenant, async db =>
    {
        var item = await db.PriceListItems.SingleAsync(i => i.PriceListId == listId && i.ProductId == product);
        item.Price = price;
        await db.SaveChangesAsync();
        return 0;
    });

    /// <summary>Conta conectada (estoque desligado) com a tabela dada e, por padrão, "Enviar preço" ligada.</summary>
    public async Task<(Guid AccountId, StockScript Script)> AccountAsync(Tenant tenant, Guid? listId, bool publish = true, int batchLimit = 50, int dropLimit = 20)
    {
        var (accountId, script) = await Stock.AccountAsync(tenant, batchLimit: batchLimit, publish: false);
        await Stock.WithDbAsync(tenant, async db =>
        {
            var account = await db.ChannelAccounts.SingleAsync(a => a.Id == accountId);
            account.SetPriceDropLimit(dropLimit, 90).IsSuccess.Should().BeTrue();
            if (listId is { } id)
            {
                account.SetPriceList(id).IsSuccess.Should().BeTrue();
                if (publish)
                {
                    account.TurnOnPublishPrice(Guid.NewGuid(), Stock.Clock.GetUtcNow()).IsSuccess.Should().BeTrue();
                }
            }

            await db.SaveChangesAsync();
            return 0;
        });
        return (accountId, script);
    }

    /// <summary>Anúncio com o preço <paramref name="channelPrice"/> no canal e vínculo confirmado de <paramref name="units"/> unidades por venda.</summary>
    public async Task<(Guid Listing, Guid Link, string External)> LinkAsync(Tenant tenant, Guid accountId, StockScript script, Guid product, decimal channelPrice = 100m, int units = 1)
    {
        var external = "PRC" + Guid.NewGuid().ToString("N")[..10];
        script.Quantities[external] = 5m;
        var (listing, link) = await Stock.WithDbAsync(tenant, async db =>
        {
            var now = Stock.Clock.GetUtcNow();
            var l = Listing.Create(accountId, new ListingSnapshot(external, "Anúncio " + external, null, null, ListingStatus.Active, ListingFulfillment.Seller, false, channelPrice,
                5m, null, null, []), "h" + external, false, now);
            db.Listings.Add(l);
            var k = ListingLink.Confirm(accountId, l.Id, null, product, units, ListingLinkSource.Manual, Guid.NewGuid(), now);
            db.ListingLinks.Add(k);
            await db.SaveChangesAsync();
            return (l.Id, k.Id);
        });
        return (listing, link, external);
    }

    /// <summary>A conferência de preço: enfileira, calcula e roda os envios.</summary>
    public async Task SweepAsync(Tenant tenant, Guid accountId, string cause = PriceCauses.Sweep)
    {
        await using (var scope = await Stock.ScopeAsync(tenant))
        {
            await scope.ServiceProvider.GetRequiredService<PriceSignals>().EnqueueSweepAsync(accountId, cause);
        }

        await Stock.RunAsync(tenant, accountId);
    }

    public Task<List<StockSendLog>> PriceLogsAsync(Tenant tenant, Guid accountId) =>
        Stock.WithDbAsync(tenant, db => db.StockSendLogs.AsNoTracking().Where(l => l.AccountId == accountId && l.Kind == SendLogKinds.Price).OrderBy(l => l.At).ThenBy(l => l.Id).ToListAsync());
}
