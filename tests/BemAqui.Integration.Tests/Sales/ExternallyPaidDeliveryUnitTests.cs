using BemAqui.Fiscal.Domain;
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

    private static SalesOrderShipTo Address(string street = "Rua A") => new("Fulano", "01310100", street, "1", "Ap 2", "Centro", "São Paulo", "3550308", "SP", "Portão");

    [Fact]
    public void Mudanca_de_entrega_igual_a_gravada_nao_muda_nada_e_devolve_so_o_que_mudou()
    {
        // Revisão M2b.
        var order = Order();
        var by = DateTimeOffset.UtcNow.AddDays(2);
        order.SetDelivery(Address(), by, SalesOrderShippingMethod.Mail, DateTimeOffset.UtcNow)
            .Should().Equal("endereço", "prazo de despacho", "forma de envio");
        var stamp = order.UpdatedAt;
        order.SetDelivery(Address(), by, SalesOrderShippingMethod.Mail, stamp.AddMinutes(5)).Should().BeEmpty();
        order.UpdatedAt.Should().Be(stamp, "nada mudou");
        order.SetDelivery(Address("Rua B"), by, null, stamp.AddMinutes(6)).Should().Equal("endereço");
        order.SetDelivery(null, null, SalesOrderShippingMethod.Carrier, stamp.AddMinutes(7)).Should().Equal("forma de envio");
    }

    [Fact]
    public void Pedido_enviado_pelo_canal_nao_mostra_prazo_nem_fica_parado()
    {
        // Revisão M1: até a MKT-00k trazer o estado do canal, o pedido sem movimento fica em Paid sem "Despachar até", "Atrasado" ou faixa de parado.
        var channel = Order(SalesOrderStockHandling.NoMovement);
        channel.SetDelivery(null, DateTimeOffset.UtcNow.AddDays(-3), null, DateTimeOffset.UtcNow.AddDays(-10));
        SalesOrderService.ShipByShown(channel).Should().BeNull();
        SalesOrderService.StalledDays(channel, DateTimeOffset.UtcNow.AddDays(10)).Should().BeNull();

        var own = Order();
        own.SetDelivery(null, DateTimeOffset.UtcNow.AddDays(-3), null, DateTimeOffset.UtcNow.AddDays(-10));
        SalesOrderService.ShipByShown(own).Should().NotBeNull("o pedido que sai daqui mostra o prazo (vencido = atrasado)");
        SalesOrderService.StalledDays(own, DateTimeOffset.UtcNow.AddDays(10)).Should().NotBeNull();
    }

    [Fact]
    public void Prazo_de_guarda_do_endereco_encerra_o_pedido_parado_enviado_ou_do_canal()
    {
        // Revisões M1 e M2 (premissas para o PO): entregue/cancelado; enviado há 90 dias; parado em pago/separado/faturado há 180; do canal, 90 dias do pagamento.
        var now = DateTimeOffset.UtcNow;
        var paid = Order();
        SalesPersonalDataProvider.AddressRetentionEnded(paid, now).Should().BeFalse();
        SalesPersonalDataProvider.AddressRetentionEnded(paid, now.AddDays(SalesPersonalDataProvider.StalledRetentionDays + 1)).Should().BeTrue();

        var channel = Order(SalesOrderStockHandling.NoMovement);
        SalesPersonalDataProvider.AddressRetentionEnded(channel, now.AddDays(SalesPersonalDataProvider.ChannelRetentionDays - 1)).Should().BeFalse();
        SalesPersonalDataProvider.AddressRetentionEnded(channel, now.AddDays(SalesPersonalDataProvider.ChannelRetentionDays + 1)).Should().BeTrue();

        var shipped = Order();
        shipped.Pick(now);
        shipped.Ship(SalesOrderShippingMethod.Mail, null, "Sem nota no teste", now);
        SalesPersonalDataProvider.AddressRetentionEnded(shipped, now.AddDays(SalesPersonalDataProvider.ShippedRetentionDays - 1)).Should().BeFalse();
        SalesPersonalDataProvider.AddressRetentionEnded(shipped, now.AddDays(SalesPersonalDataProvider.ShippedRetentionDays + 1)).Should().BeTrue();

        shipped.Deliver(false, null, now);
        SalesPersonalDataProvider.AddressRetentionEnded(shipped, now).Should().BeTrue();
    }

    [Fact]
    public void Endereco_nao_aparece_em_texto_e_frete_acima_dos_itens_so_marca()
    {
        // Revisão B2: ToString sem o endereço; B4: frete maior que os itens marca para revisão.
        Address().ToString().Should().NotContain("Rua A").And.NotContain("01310100").And.NotContain("Fulano").And.Contain("São Paulo");
        new ExternallyPaidShipTo("Fulano", "01310100", "Rua A", "1", null, null, "Campinas", "3509502", "SP").ToString().Should().NotContain("Rua A").And.NotContain("Fulano");

        var order = Order();
        order.SetShipping(60m);
        order.ApplyTotals([Line(order.Id, 1m, 50m, 0m)], 0m);
        order.ShippingAboveItems.Should().BeTrue();
        order.SetShipping(20m);
        order.ApplyTotals([Line(order.Id, 1m, 50m, 0m)], 0m);
        order.ShippingAboveItems.Should().BeFalse();
    }

    [Fact]
    public void Frete_na_nota_nao_vale_com_modalidade_sem_frete()
    {
        // Revisão B6.
        SaleInvoiceRules.FreightModeConflict(10m, SaleInvoiceRules.FreightNoTransport).Should().NotBeNull();
        SaleInvoiceRules.FreightModeConflict(0m, SaleInvoiceRules.FreightNoTransport).Should().BeNull();
        SaleInvoiceRules.FreightModeConflict(10m, SaleInvoiceRules.FreightIssuer).Should().BeNull();
    }
}
