using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>
/// MKT-00i2, regras puras: totais com frete (fora da base de desconto), a venda com frete, o próximo passo do pedido sem movimento de estoque e a limpeza
/// do endereço na anonimização.
/// </summary>
public sealed class ExternallyPaidDeliveryUnitTests
{
    private static SalesOrder Order(SalesOrderStockHandling? handling = null, bool paid = true)
    {
        var order = SalesOrder.ImportExternal(Guid.NewGuid(), "PV-2026-0001", SalesOrderOrigin.Marketplace, "fonte:conta:1", "hash", "fonte", null, "1", SaleChannel.Marketplace, false,
            Guid.NewGuid(), null, Guid.NewGuid(), null, paid, paid ? null : DateTimeOffset.UtcNow.AddHours(1), DateTimeOffset.UtcNow, handling);
        if (paid)
        {
            order.Pay(SalesOrderPaymentKind.PaidExternally, DateTimeOffset.UtcNow);
        }

        return order;
    }

    private static SalesOrderLine Line(Guid order, decimal quantity, decimal price, decimal discount) =>
        SalesOrderLine.Create(order, 1, Guid.NewGuid(), Guid.NewGuid(), "Peça", "UN", quantity, price, discount, 0);

    [Fact]
    public void Frete_soma_no_total_e_fica_fora_dos_descontos()
    {
        var order = Order();
        order.SetShipping(19.90m);
        order.ApplyTotals([Line(order.Id, 2m, 50m, 5m)], 10m);
        (order.Subtotal, order.DiscountTotal, order.ShippingAmount, order.Total).Should().Be((100m, 15m, 19.90m, 104.90m));

        var none = Order();
        none.ApplyTotals([Line(none.Id, 2m, 50m, 5m)], 10m);
        none.Total.Should().Be(85m, "sem frete, o total é o de sempre");
        var negative = () => none.SetShipping(-0.01m);
        negative.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Venda_soma_o_frete_a_parte_da_taxa_de_servico()
    {
        var sale = Sale.Create(Guid.NewGuid(), SaleChannel.Marketplace, "PV-1", "SalesOrder", Guid.NewGuid(), null, null, null, Guid.NewGuid(), null, null, false, null, null,
            DateTimeOffset.UtcNow, null);
        var line = SaleLine.Create(Guid.NewGuid(), sale.Id, 1, Guid.NewGuid(), null, Guid.NewGuid(), "Peça", "UN", 2m, 50m, 5m, null, null);
        sale.ApplyTotals([line], 3m, 12.5m);
        (sale.Subtotal, sale.DiscountTotal, sale.ServiceFee, sale.ShippingAmount, sale.Total).Should().Be((100m, 5m, 3m, 12.5m, 110.5m));
        sale.MarkWithoutStockMovement();
        sale.WithoutStockMovement.Should().BeTrue();
    }

    [Fact]
    public void Pedido_sem_movimento_de_estoque_pago_nao_tem_proximo_passo_e_nao_e_separado_aqui()
    {
        var channel = Order(SalesOrderStockHandling.NoMovement);
        SalesOrderService.NextStepOf(channel).Should().Be(SalesOrderNextStep.None);
        SalesOrderRules.CanBePickedHere(channel.Origin, channel.WithoutStockMovement).Should().BeFalse();
        SalesOrderService.NextStepOf(Order()).Should().Be(SalesOrderNextStep.Pick);
        SalesOrderService.NextStepOf(Order(paid: false)).Should().Be(SalesOrderNextStep.AwaitPayment);
    }

    [Fact]
    public void Anonimizacao_tira_o_endereco_e_deixa_cidade_e_uf()
    {
        var order = Order();
        order.SetDelivery(new SalesOrderShipTo("Fulano", "01310100", "Rua A", "1", "Ap 2", "Centro", "São Paulo", "3550308", "SP", "Portão"), null, null, DateTimeOffset.UtcNow);
        order.HasShipTo.Should().BeTrue();
        order.ClearShipToAddress();
        (order.ShipToName, order.ShipToZip, order.ShipToStreet, order.ShipToNumber, order.ShipToComplement, order.ShipToDistrict, order.ShipToIbge, order.ShipToNotes)
            .Should().Be(((string?)null, (string?)null, (string?)null, (string?)null, (string?)null, (string?)null, (string?)null, (string?)null));
        (order.ShipToCity, order.ShipToState).Should().Be(("São Paulo", "SP"));
    }
}
