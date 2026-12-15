using BemAqui.Marketplaces.Application.Payouts;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-00m1 CA 1: sem <c>marketplaces</c>, o job diário de repasses não enfileira <c>payouts.import</c> nem grava repasse, mesmo com a conta pronta ("Onde o dinheiro
    /// cai" definida); nenhum título contra o canal existe. MKT-00m2: nenhuma baixa nem despesa do canal. O Financeiro (títulos, conciliação, DRE) segue como hoje: as suítes dele passam sem alteração.
    /// MKT-01h CA 1: o mesmo com uma conta do conector do Mercado Livre: nenhuma leitura de tarifa nem de relatório vai para a fila (nenhuma chamada sai).
    /// </summary>
    private async Task PayoutAbsentAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var accountIds = new List<Guid>();
            foreach (var channel in new[] { MarketplacesHarness.TestChannel, MercadoLivreConnector.ChannelCode })
            {
                accountIds.Add(await _harness.WithDbAsync(tenant, async db =>
                {
                    var account = BemAqui.Marketplaces.Domain.ChannelAccount.Connect(channel, "9" + Random.Shared.NextInt64(10_000_000, 99_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "Loja Teste", null, DateTimeOffset.UtcNow).Value;
                    account.SetPayoutSettings(Guid.NewGuid(), 0m, 50m).IsSuccess.Should().BeTrue();
                    db.ChannelAccounts.Add(account);
                    await db.SaveChangesAsync();
                    return account.Id;
                }));
            }

            var job = ActivatorUtilities.CreateInstance<PayoutImportJob>(_harness.Factory.Services);
            await job.ExecuteAsync(tenant.Id, new PayoutImportArgs(), CancellationToken.None);
            await _harness.WithDbAsync(tenant, async db =>
            {
                (await db.SyncRequests.AsNoTracking().CountAsync(r => accountIds.Contains(r.AccountId))).Should().Be(0, "nenhuma leitura de repasse nem de tarifa na fila");
                (await db.PayoutImports.AsNoTracking().CountAsync()).Should().Be(0);
                (await db.PayoutReleases.AsNoTracking().CountAsync()).Should().Be(0);
                (await db.ChannelOrderFees.AsNoTracking().CountAsync()).Should().Be(0, "MKT-01h: nenhuma tarifa lida");
                (await db.Receivables.AsNoTracking().CountAsync(r => r.Origin == DocumentOrigin.MarketplaceOrder)).Should().Be(0);
                (await db.ChannelSettlements.AsNoTracking().CountAsync()).Should().Be(0, "MKT-00m2: nada baixado contra o canal");
                (await db.ChannelExpenses.AsNoTracking().CountAsync()).Should().Be(0, "MKT-00m2: nenhuma despesa do canal lançada");
                return 0;
            });
        }
    }
}
