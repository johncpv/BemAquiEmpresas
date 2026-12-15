using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-00j1 CA 1: aviso de pedido entregue a empresa sem <c>marketplaces</c>, mesmo com a conta com "Importar pedidos" ligada, fica <c>Ignored</c> ("Módulo
    /// não liberado"); nenhum pedido de reconsulta, nenhum espelho e nenhum comprador provisório nascem. Pedido de venda, PDV e terceiros seguem como hoje (as
    /// suítes deles passam sem alteração).
    /// </summary>
    private async Task OrderNoticeIgnoredWithoutModuleAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var seller = "S" + Guid.NewGuid().ToString("N")[..12];
            var resource = Random.Shared.NextInt64(100_000_000, 999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var accountId = await _harness.WithDbAsync(tenant, async db =>
            {
                var account = BemAqui.Marketplaces.Domain.ChannelAccount.Connect(MarketplacesHarness.TestChannel, seller, "Loja Teste", null, DateTimeOffset.UtcNow).Value;
                account.SetImportOrders(true, Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(-1));
                db.ChannelAccounts.Add(account);
                await db.SaveChangesAsync();
                return account.Id;
            });
            Guid eventId;
            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Webhooks.WebhookProviderRegistry>().TryGet(MarketplacesHarness.TestChannel, out var provider).Should().BeTrue();
                var entry = new MarketplaceNoticeInboxEntry { Channel = MarketplacesHarness.TestChannel, SellerId = seller, Topic = "order", ResourceId = resource };
                var outcome = await scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Webhooks.WebhookReceiver>().ReceiveRoutedAsync(provider!,
                    BemAqui.Platform.Application.Marketplaces.MarketplaceNoticeDelivery.ExternalIdPrefix + entry.Id.ToString("N"), "order", accountId,
                    BemAqui.Platform.Application.Marketplaces.MarketplaceNoticeDelivery.Payload(entry), DateTimeOffset.UtcNow);
                eventId = outcome.EventId!.Value;
            }

            var job = ActivatorUtilities.CreateInstance<BemAqui.BuildingBlocks.Webhooks.ProcessWebhookEventJob>(_harness.Factory.Services);
            await job.ExecuteAsync(tenant.Id, new BemAqui.BuildingBlocks.Webhooks.WebhookEventJobArgs(eventId), CancellationToken.None);
            await _harness.WithDbAsync(tenant, async db =>
            {
                var evt = await db.WebhookEvents.AsNoTracking().SingleAsync(e => e.Id == eventId);
                evt.Status.Should().Be(BemAqui.BuildingBlocks.Webhooks.WebhookEventStatus.Ignored);
                evt.LastError.Should().Be(BemAqui.BuildingBlocks.Webhooks.ProcessWebhookEventJob.ModuleNotReleased);
                (await db.SyncRequests.AsNoTracking().CountAsync(r => r.AccountId == accountId)).Should().Be(0, "nenhum job roda");
                (await db.ChannelOrders.AsNoTracking().CountAsync(o => o.AccountId == accountId)).Should().Be(0, "nenhum espelho");
                (await db.Parties.AsNoTracking().CountAsync(p => p.Origin != null)).Should().Be(0, "nenhum comprador provisório");
                return 0;
            });
        }
    }
}
