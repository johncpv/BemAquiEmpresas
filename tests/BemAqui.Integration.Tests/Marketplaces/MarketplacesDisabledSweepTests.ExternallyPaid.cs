using BemAqui.Finance.Contracts;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-00i1 CA 1 e 3: sem quem chame o contrato do pedido pago fora (o módulo desligado), nada nasce: nenhum pedido com fonte externa, nenhuma forma
    /// "Pago fora", e as formas que o caixa e o "Registrar pagamento" leem continuam as de antes. Os pedidos de hoje seguem com as colunas novas no padrão.
    /// </summary>
    private async Task ExternallyPaidAbsentAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            await _harness.WithDbAsync(tenant, async db =>
            {
                (await db.SalesOrders.AsNoTracking().CountAsync(o => o.ExternalSource != null || o.PaidExternally || o.SaleChannel != null || o.BelowMinimumExternal))
                    .Should().Be(0, "nenhum pedido pago fora sem o módulo");
                (await db.SalesOrderLines.AsNoTracking().CountAsync(l => l.ListPrice != null)).Should().Be(0);
                (await db.PaymentMethods.IgnoreQueryFilters().AsNoTracking().CountAsync(m => m.Type == PaymentMethodType.PaidExternally)).Should().Be(0, "a forma de sistema só nasce na primeira venda paga fora");
                return 0;
            });

            await using var scope = await _harness.ScopeAsync(tenant);
            (await scope.ServiceProvider.GetRequiredService<IPaymentMethods>().ActiveAsync(DateOnly.FromDateTime(DateTime.UtcNow)))
                .Should().NotContain(m => m.Type == PaymentMethodType.PaidExternally);
            (await scope.ServiceProvider.GetRequiredService<IPaidExternallyMethod>().FindAsync()).Should().BeNull();
        }
    }
}
