using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Platform.Domain;
using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-00k2 CA 1: a devolução do caixa de hoje. Sem <c>marketplaces</c>, o consumidor de <c>OrderSaleReturnCompleted</c> não grava nada, nenhuma devolução fora
    /// do caixa existe e a rota dela não alcança pedido inexistente. Pedir e concluir devolução, troca e vale-troca no caixa seguem com as suítes da PDV-06, sem
    /// alteração (a migration só acrescenta colunas anuláveis e a origem com o padrão do caixa).
    /// </summary>
    private async Task CashReturnAsTodayAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var services = scope.ServiceProvider;
                await ActivatorUtilities.CreateInstance<ChannelReturnCompletedConsumer>(services).HandleAsync(
                    new OrderSaleReturnCompleted(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UtcNow, []),
                    CancellationToken.None);
                (await services.GetRequiredService<OrderSaleReturnService>().GetAsync(Guid.CreateVersion7())).Should().BeNull();
            }

            await _harness.WithDbAsync(tenant, async db =>
            {
                (await db.SaleReturns.AsNoTracking().CountAsync(r => r.Origin == SaleReturnOrigin.Order)).Should().Be(0, "nenhuma devolução fora do caixa sem o módulo");
                (await db.SaleReturns.AsNoTracking().CountAsync(r => r.Origin != SaleReturnOrigin.Register)).Should().Be(0);
                (await db.ChannelOrderIncidents.AsNoTracking().CountAsync(i => i.TaskDoneAt != null)).Should().Be(0);
                return 0;
            });
        }
    }
}
