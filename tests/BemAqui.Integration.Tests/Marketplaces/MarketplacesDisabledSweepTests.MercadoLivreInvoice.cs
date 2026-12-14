using BemAqui.Platform.Domain;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using BemAqui.Sales.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-01f CA 1 (A-13): sem o módulo, a nota autorizada de um pedido do Mercado Livre não chega ao pedido do canal, nada entra na fila, a fila da conta não
    /// executa e a conferência do prazo de aceitação não abre alerta. Nenhuma chamada ao canal sai (sem pedido na fila, nada é executado). Notas, títulos,
    /// conciliação e DRE seguem os casos da MKT-00p, 00l e 00n.
    /// </summary>
    private async Task MercadoLivreInvoiceAbsentAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var salesOrderId = Guid.NewGuid();
            var (accountId, orderId) = await _harness.WithDbAsync(tenant, async db =>
            {
                var account = ChannelAccount.Connect(MercadoLivreConnector.ChannelCode, FakeMercadoLivre.NewSeller(), "LOJAEXEMPLO", null, DateTimeOffset.UtcNow).Value;
                db.ChannelAccounts.Add(account);
                var order = ChannelOrder.CreateRejected(account.Id, MercadoLivreConnector.ChannelCode, ChannelOrderHarness.Number(), ChannelOrderStatus.Paid, 100m,
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
                order.MarkImported(salesOrderId, Guid.NewGuid(), DateTimeOffset.UtcNow, true);
                db.ChannelOrders.Add(order);
                await db.SaveChangesAsync();
                return (account.Id, order.Id);
            });

            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var sp = scope.ServiceProvider;
                await ActivatorUtilities.CreateInstance<ChannelInvoiceConsumer>(sp).HandleAsync(
                    new OrderInvoiced(salesOrderId, "PV-1", SalesOrderOrigin.Marketplace, null, null, SalesOrderStatus.Invoiced, 100m, DateTimeOffset.UtcNow), CancellationToken.None);
                await sp.GetRequiredService<SyncRunner>().RunAsync(accountId);
            }

            (await _harness.WithDbAsync(tenant, db => db.ChannelOrders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.InvoiceSendStatus).SingleAsync()))
                .Should().BeNull("sem o módulo, a nota não chega ao pedido do Mercado Livre");
            (await _harness.WithDbAsync(tenant, db => db.SyncRequests.CountAsync(r => r.AccountId == accountId))).Should().Be(0, "nada vai à fila: nenhuma chamada ao canal");
            (await _harness.WithDbAsync(tenant, db => db.HealthEvents.CountAsync(e => e.AccountId == accountId))).Should().Be(0);

            await _harness.WithDbAsync(tenant, async db =>
            {
                await db.ChannelOrders.Where(o => o.Id == orderId).ExecuteDeleteAsync();
                return await db.ChannelAccounts.Where(a => a.Id == accountId).ExecuteDeleteAsync();
            });
        }
    }
}
