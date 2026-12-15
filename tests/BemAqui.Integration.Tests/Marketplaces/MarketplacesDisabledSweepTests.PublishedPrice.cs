using BemAqui.Catalog.Contracts;
using BemAqui.Host.Persistence;
using BemAqui.Marketplaces.Application.Price;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-00h CA 1: sem <c>marketplaces</c> liberado, a conta com "Enviar preço" ligada e tabela escolhida não reage ao aviso de preço nem ao de tabela desativada
    /// (a chave fica como está, nenhum alerta e nenhum pedido de chamada) e a tela de tabelas não oferece o canal Marketplace.
    /// </summary>
    private async Task PublishedPriceDoesNothingAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var listId = Guid.NewGuid();
            Guid accountId;
            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
                var account = ChannelAccount.Connect("test", "S" + Guid.NewGuid().ToString("N")[..12], "Loja Preço", null, DateTimeOffset.UtcNow).Value;
                account.SetPriceList(listId).IsSuccess.Should().BeTrue();
                account.TurnOnPublishPrice(Guid.NewGuid(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
                db.ChannelAccounts.Add(account);
                await db.SaveChangesAsync();
                accountId = account.Id;

                var consumer = ActivatorUtilities.CreateInstance<PriceCatalogConsumer>(scope.ServiceProvider);
                await consumer.HandleAsync(new PriceListRepriced(listId, 3), CancellationToken.None);
                await consumer.HandleAsync(new PriceChanged(listId, Guid.NewGuid(), 10m, 12m, 3, DateTimeOffset.UtcNow), CancellationToken.None);
                (await scope.ServiceProvider.GetRequiredService<BemAqui.Catalog.Application.PriceListService>().OptionsAsync()).MarketplaceAvailable.Should().BeFalse();
            }

            await _harness.WithDbAsync(tenant, async db =>
            {
                (await db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == accountId)).PublishPriceEnabled.Should().BeTrue("sem o módulo, a tabela sumida não mexe na conta");
                (await db.HealthEvents.AsNoTracking().CountAsync(h => h.AccountId == accountId)).Should().Be(0);
                (await db.SyncRequests.AsNoTracking().CountAsync(r => r.AccountId == accountId)).Should().Be(0, "nenhum pedido de chamada nasce");
                return 0;
            });
        }
    }
}
