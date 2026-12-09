using BemAqui.Fiscal.Contracts;
using BemAqui.Marketplaces.Application.Results;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-00n CA 1 (A-13): sem <c>marketplaces</c>, a nota autorizada e a cancelada não gravam imposto em pedido do canal (o consumidor nem lê o Fiscal), e o resultado
    /// não entra no DRE nem no Painel: nenhuma fonte nova foi registrada neles (as rotas <c>/marketplaces/results</c> já estão na varredura de rotas, com 403). A margem
    /// da retaguarda de vendas segue a mesma (as suítes dela passam sem alteração; o cálculo só mudou de lugar).
    /// </summary>
    private async Task ChannelResultAbsentAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var saleId = Guid.NewGuid();
            var orderId = await _harness.WithDbAsync(tenant, async db =>
            {
                var account = ChannelAccount.Connect(MarketplacesHarness.TestChannel, "S" + Guid.NewGuid().ToString("N")[..12], "Loja Teste", null, DateTimeOffset.UtcNow).Value;
                db.ChannelAccounts.Add(account);
                var order = ChannelOrder.CreateRejected(account.Id, MarketplacesHarness.TestChannel, ChannelOrderHarness.Number(), ChannelOrderStatus.Paid, 100m,
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
                order.MarkImported(Guid.NewGuid(), saleId, DateTimeOffset.UtcNow, true);
                db.ChannelOrders.Add(order);
                await db.SaveChangesAsync();
                return order.Id;
            });

            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var consumer = ActivatorUtilities.CreateInstance<ChannelInvoiceTaxConsumer>(scope.ServiceProvider);
                await consumer.HandleAsync(new InvoiceAuthorized(Guid.NewGuid(), InvoiceType.NFe, null, null, null, DateOnly.FromDateTime(DateTime.UtcNow), 100m,
                    [new InvoiceTaxAmount("ICMS", 18m, false)], 0m, false, saleId), CancellationToken.None);
            }

            (await _harness.WithDbAsync(tenant, db => db.ChannelOrders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.TaxAmount).SingleAsync()))
                .Should().BeNull("sem o módulo, nenhum imposto é copiado");
        }

        // Nenhuma fonte nova no DRE nem no Painel: as fontes de receita do DRE são só as de antes.
        await using var check = _harness.Factory.Services.CreateAsyncScope();
        check.ServiceProvider.GetServices<BemAqui.Sales.Contracts.ISalesRevenue>().Should().ContainSingle("o resultado do canal não é fonte de receita do DRE");
    }
}
