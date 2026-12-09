using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-00l CA 1: sem <c>marketplaces</c>, a varredura de pedidos não pede tarifas (nenhum <c>orders.fees</c> na fila), nenhum título de origem "Pedido do canal"
    /// nasce, nenhuma tarifa nem "Onde lançar cada tarifa" é gravada. O Financeiro (títulos, aging, DRE) segue como hoje: as suítes dele passam sem alteração.
    /// </summary>
    private async Task ChannelReceivableAbsentAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var accountId = await _harness.WithDbAsync(tenant, async db =>
            {
                var account = BemAqui.Marketplaces.Domain.ChannelAccount.Connect(MarketplacesHarness.TestChannel, "S" + Guid.NewGuid().ToString("N")[..12], "Loja Teste", null,
                    DateTimeOffset.UtcNow).Value;
                account.SetImportOrders(true, Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(-1));
                db.ChannelAccounts.Add(account);
                await db.SaveChangesAsync();
                return account.Id;
            });

            var job = ActivatorUtilities.CreateInstance<OrdersSweepJob>(_harness.Factory.Services);
            await job.ExecuteAsync(tenant.Id, new OrdersSweepArgs(), CancellationToken.None);
            await _harness.WithDbAsync(tenant, async db =>
            {
                (await db.SyncRequests.AsNoTracking().CountAsync(r => r.AccountId == accountId)).Should().Be(0, "nenhum pedido de tarifas na fila");
                (await db.Receivables.AsNoTracking().CountAsync(r => r.Origin == DocumentOrigin.MarketplaceOrder)).Should().Be(0, "nenhum título contra o canal");
                (await db.ChannelOrderFees.AsNoTracking().CountAsync()).Should().Be(0);
                (await db.ChannelFeeAccounts.AsNoTracking().CountAsync()).Should().Be(0);
                return 0;
            });
        }
    }
}
