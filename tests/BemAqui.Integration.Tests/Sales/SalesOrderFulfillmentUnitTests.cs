using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>VND-02b-1, regras puras: a máquina depois do pagamento (válidas e inválidas), "pago em diante" no cancelamento, o gancho do CA 5 e o "parado".</summary>
public sealed class SalesOrderFulfillmentUnitTests
{
    public static TheoryData<SalesOrderStatus, SalesOrderAction, SalesOrderStatus?> Transitions => new()
    {
        { SalesOrderStatus.Paid, SalesOrderAction.Pick, SalesOrderStatus.Picked },
        { SalesOrderStatus.Picked, SalesOrderAction.Ship, SalesOrderStatus.Shipped },
        { SalesOrderStatus.Shipped, SalesOrderAction.Deliver, SalesOrderStatus.Delivered },
        { SalesOrderStatus.Picked, SalesOrderAction.DeliverAtCounter, SalesOrderStatus.Delivered },
        { SalesOrderStatus.Paid, SalesOrderAction.CancelPaid, SalesOrderStatus.Cancelled },
        { SalesOrderStatus.Picked, SalesOrderAction.CancelPaid, SalesOrderStatus.Cancelled },

        // Fora da máquina.
        { SalesOrderStatus.Picked, SalesOrderAction.Pick, null },
        { SalesOrderStatus.Open, SalesOrderAction.Pick, null },
        { SalesOrderStatus.AwaitingPayment, SalesOrderAction.Pick, null },
        { SalesOrderStatus.Cancelled, SalesOrderAction.Pick, null },
        { SalesOrderStatus.Paid, SalesOrderAction.Ship, null },
        { SalesOrderStatus.Paid, SalesOrderAction.Deliver, null },
        { SalesOrderStatus.Paid, SalesOrderAction.DeliverAtCounter, null },
        { SalesOrderStatus.Picked, SalesOrderAction.Deliver, null },
        { SalesOrderStatus.Shipped, SalesOrderAction.Ship, null },
        { SalesOrderStatus.Shipped, SalesOrderAction.DeliverAtCounter, null },
        { SalesOrderStatus.Delivered, SalesOrderAction.Deliver, null },
        { SalesOrderStatus.Shipped, SalesOrderAction.CancelPaid, null },
        { SalesOrderStatus.Delivered, SalesOrderAction.CancelPaid, null },
        { SalesOrderStatus.Picked, SalesOrderAction.Cancel, null },
        { SalesOrderStatus.Picked, SalesOrderAction.Edit, null },
        { SalesOrderStatus.Delivered, SalesOrderAction.Reopen, null },
    };

    [Theory]
    [MemberData(nameof(Transitions))]
    public void Maquina_depois_do_pagamento(SalesOrderStatus from, SalesOrderAction action, SalesOrderStatus? to) =>
        SalesOrderRules.Target(from, action).Should().Be(to);

    [Fact]
    public void Pago_em_diante_cancela_com_estorno_e_enviado_e_devolucao()
    {
        SalesOrderRules.CancelsWithRefund(SalesOrderStatus.Paid).Should().BeTrue();
        SalesOrderRules.CancelsWithRefund(SalesOrderStatus.Picked).Should().BeTrue("CA 10 e 11: separado segue a regra do pago");
        SalesOrderRules.CancelsWithRefund(SalesOrderStatus.AwaitingPayment).Should().BeFalse();
        SalesOrderRules.CancelsWithRefund(SalesOrderStatus.Shipped).Should().BeFalse();
        SalesOrderRules.AlreadyShipped(SalesOrderStatus.Shipped).Should().BeTrue();
        SalesOrderRules.AlreadyShipped(SalesOrderStatus.Delivered).Should().BeTrue();
        SalesOrderRules.AlreadyShipped(SalesOrderStatus.Picked).Should().BeFalse();
        SalesOrderRules.AlreadyShippedMessage.Should().Be("Este pedido já foi enviado: faça a devolução.");
    }

    [Fact]
    public void Mensagem_do_separar_duplo() =>
        SalesOrderRules.TransitionMessage(SalesOrderStatus.Picked, SalesOrderAction.Pick).Should().Be("Este pedido está separado e não pode ser separado.");

    [Fact]
    public void Pedido_entregue_pelo_canal_nao_e_separado_aqui()
    {
        SalesOrderRules.CanBePickedHere(SalesOrderOrigin.Marketplace, fulfilledByChannel: true).Should().BeFalse("CA 5: o centro do canal entrega");
        SalesOrderRules.CanBePickedHere(SalesOrderOrigin.Marketplace, fulfilledByChannel: false).Should().BeTrue();
        SalesOrderRules.CanBePickedHere(SalesOrderOrigin.Backoffice, fulfilledByChannel: true).Should().BeTrue("o filtro é por origem");
    }

    [Fact]
    public void Proximo_passo_e_parado_depois_do_pagamento()
    {
        SalesOrderService.NextStep(SalesOrderStatus.Paid).Should().Be(SalesOrderNextStep.Pick);
        SalesOrderService.NextStep(SalesOrderStatus.Picked).Should().Be(SalesOrderNextStep.IssueInvoice, "VND-02b-2: separado vai para Para emitir nota");
        SalesOrderService.NextStep(SalesOrderStatus.Invoiced).Should().Be(SalesOrderNextStep.Ship);
        SalesOrderService.NextStep(SalesOrderStatus.Shipped).Should().Be(SalesOrderNextStep.ConfirmDelivery);
        SalesOrderService.NextStep(SalesOrderStatus.Delivered).Should().Be(SalesOrderNextStep.None);

        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var order = SalesOrder.Create(Guid.NewGuid(), "PV-2026-0001", SalesOrderOrigin.Backoffice, null, null, null, null, null, Guid.NewGuid(), null, Guid.NewGuid(), null,
            now.AddDays(-10));
        SalesOrderService.StalledDays(order, now).Should().BeNull("rascunho não entra no parado da entrega");
        order.Confirm(Guid.NewGuid(), now, now.AddDays(-5));
        order.Pay(SalesOrderPaymentKind.Manual, now.AddDays(-3));
        SalesOrderService.StalledDays(order, now).Should().Be(3);
        order.Pick(now.AddDays(-1));
        SalesOrderService.StalledDays(order, now).Should().BeNull("separado ontem: ainda não está parado");
    }

    [Fact]
    public void Entregar_no_balcao_vira_retirada_e_limpa_o_rastreio()
    {
        var now = DateTimeOffset.UtcNow;
        var order = SalesOrder.Create(Guid.NewGuid(), "PV-2026-0002", SalesOrderOrigin.Backoffice, null, null, null, null, null, Guid.NewGuid(), null, Guid.NewGuid(), null, now);
        order.Confirm(Guid.NewGuid(), now, now);
        order.Pay(SalesOrderPaymentKind.Manual, now);
        order.Pick(now);
        order.Deliver(atCounter: true, "Cliente retirou antes da nota", now);
        order.Status.Should().Be(SalesOrderStatus.Delivered);
        order.ShippingMethod.Should().Be(SalesOrderShippingMethod.CounterPickup);
        order.TrackingCode.Should().BeNull();
        order.ShippedWithoutInvoiceReason.Should().Be("Cliente retirou antes da nota");
        order.DeliveredAt.Should().Be(now);
    }
}
