using BemAqui.Fiscal.Contracts;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.Sales.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-00p CA 1: sem <c>marketplaces</c>, a nota do pedido de venda segue como hoje. O provedor do canal não dá intermediador nem segura a nota (mesmo com linha
    /// genérica gravada), e a nota autorizada não mexe no pedido do canal nem entra na fila (o consumidor nem lê o Fiscal). As rotas novas já estão na varredura de
    /// rotas, com 403.
    /// </summary>
    private async Task ChannelInvoiceAbsentAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var salesOrderId = Guid.NewGuid();
            var (accountId, orderId) = await _harness.WithDbAsync(tenant, async db =>
            {
                var account = ChannelAccount.Connect(MarketplacesHarness.TestChannel, "S" + Guid.NewGuid().ToString("N")[..12], "Loja Teste", null, DateTimeOffset.UtcNow).Value;
                account.SetInvoiceParameters(ChannelInvoiceFrom.Paid, "11222333000181", _ => true).IsSuccess.Should().BeTrue();
                db.ChannelAccounts.Add(account);
                var order = ChannelOrder.CreateRejected(account.Id, MarketplacesHarness.TestChannel, ChannelOrderHarness.Number(), ChannelOrderStatus.Paid, 100m,
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
                order.MarkImported(salesOrderId, Guid.NewGuid(), DateTimeOffset.UtcNow, true);
                order.OpenPending(ChannelOrderPendingKinds.GenericLine, "linha", null, DateTimeOffset.UtcNow);
                db.ChannelOrders.Add(order);
                await db.SaveChangesAsync();
                return (account.Id, order.Id);
            });

            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var provider = scope.ServiceProvider.GetServices<ISaleIntermediaries>().OfType<ChannelSaleIntermediaries>().Single();
                (await provider.ForSalesOrderAsync(salesOrderId)).Should().BeNull("sem o módulo, nenhum intermediador vem do canal");
                (await provider.InvoiceRefusalAsync(salesOrderId)).Should().BeNull("sem o módulo, o canal não segura a nota");

                var consumer = ActivatorUtilities.CreateInstance<ChannelInvoiceConsumer>(scope.ServiceProvider);
                await consumer.HandleAsync(new OrderInvoiced(salesOrderId, "PV-1", SalesOrderOrigin.Marketplace, null, null, SalesOrderStatus.Invoiced, 100m, DateTimeOffset.UtcNow),
                    CancellationToken.None);
            }

            (await _harness.WithDbAsync(tenant, db => db.ChannelOrders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.InvoiceSendStatus).SingleAsync()))
                .Should().BeNull("sem o módulo, a nota não chega ao pedido do canal");
            (await _harness.WithDbAsync(tenant, db => db.SyncRequests.CountAsync(r => r.AccountId == accountId))).Should().Be(0);

            // Os outros casos da varredura conferem que nada de canal existe no tenant: o que este caso gravou sai.
            await _harness.WithDbAsync(tenant, async db =>
            {
                await db.ChannelOrderPendings.Where(p => p.ChannelOrderId == orderId).ExecuteDeleteAsync();
                await db.ChannelOrders.Where(o => o.Id == orderId).ExecuteDeleteAsync();
                return await db.ChannelAccounts.Where(a => a.Id == accountId).ExecuteDeleteAsync();
            });
        }
    }
}
