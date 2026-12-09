using BemAqui.Fiscal.Contracts;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Platform.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-00k1 CA 1: o cancelamento de hoje. Sem <c>marketplaces</c>, os consumidores de <c>OrderCancelled</c> e <c>InvoiceCancelled</c> não gravam nada,
    /// nenhuma ocorrência existe e o cancelamento "vindo da fonte" (sem <c>sales.approve</c> nem "Já devolvi o valor ao cliente") não alcança pedido que não é de
    /// fonte externa: responde o mesmo 404 de pedido inexistente. O cancelamento pelo backoffice, pela API de integração e no caixa segue com as suítes de
    /// sempre (<c>SalesOrderTests</c> e as do PDV sem alteração).
    /// </summary>
    private async Task ChannelCancellationAsTodayAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var services = scope.ServiceProvider;
                var orderId = Guid.CreateVersion7();
                await ActivatorUtilities.CreateInstance<ChannelOrderCancelledConsumer>(services).HandleAsync(
                    new OrderCancelled(orderId, "PV-1", SalesOrderOrigin.Marketplace, null, "ord:S1:1", SalesOrderStatus.Cancelled, 10m, DateTimeOffset.UtcNow), CancellationToken.None);
                await ActivatorUtilities.CreateInstance<ChannelOrderInvoiceCancelledConsumer>(services).HandleAsync(
                    new InvoiceCancelled(Guid.CreateVersion7(), InvoiceType.NFe, null, null, DateOnly.FromDateTime(DateTime.UtcNow), 0m, 10m, SaleId: Guid.CreateVersion7()),
                    CancellationToken.None);
                var refused = await services.GetRequiredService<IExternallyPaidOrders>().CancelFromSourceAsync(orderId,
                    new ExternallyPaidCancel("ord", Guid.CreateVersion7(), "Cancelado no canal (comprador)", "Cancelado pelo comprador no canal", "Integração"));
                refused.IsFailure.Should().BeTrue();
                refused.Error!.Type.Should().Be(ErrorType.NotFound, "pedido que não é de fonte externa não é alcançado pelo cancelamento da fonte");
            }

            await _harness.WithDbAsync(tenant, async db =>
            {
                (await db.ChannelOrderIncidents.AsNoTracking().CountAsync()).Should().Be(0, "nenhuma ocorrência sem o módulo");
                (await db.ChannelOrderPendings.AsNoTracking().CountAsync()).Should().Be(0, "nenhuma tarefa sem o módulo");
                (await db.SyncRequests.AsNoTracking().CountAsync(r => r.Kind == BemAqui.Marketplaces.Domain.OrderSyncKinds.Fetch)).Should().Be(0);
                (await db.SalesOrderTransitions.AsNoTracking().CountAsync(t => t.Action == "cancel_source")).Should().Be(0);
                return 0;
            });
        }
    }
}
