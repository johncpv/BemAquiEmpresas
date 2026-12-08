using BemAqui.Fiscal.Application.Invoices;
using BemAqui.Fiscal.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>VND-02b-2, regras puras: a máquina da nota no pedido, o "Enviar sem nota", a modalidade do frete (CA 28), a trava M1 (CA 5) e a chave de acesso (CA 17).</summary>
public sealed class SalesOrderInvoiceUnitTests
{
    public static TheoryData<SalesOrderStatus, SalesOrderAction, SalesOrderStatus?> Transitions => new()
    {
        { SalesOrderStatus.Picked, SalesOrderAction.Invoice, SalesOrderStatus.Invoiced },
        { SalesOrderStatus.Invoiced, SalesOrderAction.Uninvoice, SalesOrderStatus.Picked },
        { SalesOrderStatus.Invoiced, SalesOrderAction.Ship, SalesOrderStatus.Shipped },
        { SalesOrderStatus.Invoiced, SalesOrderAction.DeliverAtCounter, SalesOrderStatus.Delivered },
        { SalesOrderStatus.Picked, SalesOrderAction.Ship, SalesOrderStatus.Shipped },

        // Fora da máquina: faturado não cancela (a nota vem antes), pago não fatura, enviado não volta.
        { SalesOrderStatus.Invoiced, SalesOrderAction.CancelPaid, null },
        { SalesOrderStatus.Invoiced, SalesOrderAction.Cancel, null },
        { SalesOrderStatus.Paid, SalesOrderAction.Invoice, null },
        { SalesOrderStatus.Shipped, SalesOrderAction.Uninvoice, null },
        { SalesOrderStatus.Invoiced, SalesOrderAction.Invoice, null },
        { SalesOrderStatus.Invoiced, SalesOrderAction.Deliver, null },
    };

    [Theory]
    [MemberData(nameof(Transitions))]
    public void Maquina_da_nota(SalesOrderStatus from, SalesOrderAction action, SalesOrderStatus? to) => SalesOrderRules.Target(from, action).Should().Be(to);

    [Fact]
    public void Enviar_sem_nota_so_com_o_parametro_e_nunca_no_marketplace()
    {
        SalesOrderRules.WithoutInvoiceRefusal(SalesOrderOrigin.Marketplace, parameterOn: true, fiscalReleased: true).Should().Be("Pedido de canal não envia sem nota.");
        SalesOrderRules.WithoutInvoiceRefusal(SalesOrderOrigin.Backoffice, parameterOn: true, fiscalReleased: false).Should().BeNull();
        SalesOrderRules.WithoutInvoiceRefusal(SalesOrderOrigin.Backoffice, parameterOn: false, fiscalReleased: false)
            .Should().Be("Libere o Fiscal ou ative 'Enviar sem nota' em Configurações → Parâmetros.");
        SalesOrderRules.WithoutInvoiceRefusal(SalesOrderOrigin.Conecta, parameterOn: false, fiscalReleased: true).Should().Be(SalesOrderRules.EmitInvoiceFirstMessage);
    }

    [Fact]
    public void Faturar_e_voltar_a_separado()
    {
        var now = DateTimeOffset.UtcNow;
        var order = SalesOrder.Create(Guid.NewGuid(), "PV-2026-0003", SalesOrderOrigin.Backoffice, null, null, null, null, null, Guid.NewGuid(), null, Guid.NewGuid(), null, now);
        order.Confirm(Guid.NewGuid(), now, now);
        order.Pay(SalesOrderPaymentKind.Manual, now);
        order.Pick(now);
        order.Invoice(now);
        order.Status.Should().Be(SalesOrderStatus.Invoiced);
        order.InvoicedAt.Should().Be(now);
        order.Uninvoice(now.AddMinutes(1));
        order.Status.Should().Be(SalesOrderStatus.Picked);
        order.InvoicedAt.Should().BeNull();
        SalesOrderRules.StatusLabel(SalesOrderStatus.Invoiced).Should().Be("faturado");
    }

    [Theory]
    [InlineData("OwnDelivery", 3)]
    [InlineData("Mail", 0)]
    [InlineData("Carrier", 0)]
    [InlineData("CounterPickup", 9)]
    [InlineData(null, 1)]
    public void Modalidade_do_frete_pela_forma_de_envio(string? method, int expected) => SaleInvoiceRules.FreightModeFor(method, fallback: 1).Should().Be(expected);

    [Fact]
    public void Nota_da_venda_igual_a_venda()
    {
        var line1 = new SaleLineAmounts(Guid.NewGuid(), 1, 2m, 10m, 1m, 19m);
        var line2 = new SaleLineAmounts(Guid.NewGuid(), 2, 1m, 5.5m, 0m, 5.5m);
        var lines = new[] { line1, line2 };
        SaleInvoiceRules.Divergence([(1, line1.LineId, 2m, 10m, 1m), (2, line2.LineId, 1m, 5.5m, 0m)], 0m, 0m, lines, 24.5m).Should().BeNull();

        var price = SaleInvoiceRules.Divergence([(1, line1.LineId, 2m, 10.01m, 1m), (2, line2.LineId, 1m, 5.5m, 0m)], 0m, 0m, lines, 24.5m);
        price!.Value.Message.Should().Contain("item 1").And.Contain("linha 1 da venda");

        var missing = SaleInvoiceRules.Divergence([(1, line1.LineId, 2m, 10m, 1m)], 0m, 0m, lines, 24.5m);
        missing!.Value.Field.Should().Be("items");

        var cent = SaleInvoiceRules.Divergence([(1, line1.LineId, 2m, 10m, 1m), (2, line2.LineId, 1m, 5.5m, 0m)], 0.01m, 0m, lines, 24.5m);
        cent!.Value.Field.Should().Be("freight", "o centavo a mais na nota é 422 com o total da venda");

        var foreign = SaleInvoiceRules.Divergence([(1, Guid.NewGuid(), 2m, 10m, 1m), (2, line2.LineId, 1m, 5.5m, 0m)], 0m, 0m, lines, 24.5m);
        foreign!.Value.Message.Should().Contain("não está na venda");
    }

    [Theory]
    [InlineData("35261212345678000195550010000000421000000421", true)]
    [InlineData("3526121234567800019555001000000042100000042", false)]
    [InlineData("3526121234567800019555001000000042100000042X", false)]
    [InlineData(null, false)]
    public void Chave_de_acesso_tem_44_digitos(string? key, bool ok) => SaleInvoiceRules.IsAccessKey(key).Should().Be(ok);

    [Fact]
    public void Presenca_da_nota_da_venda()
    {
        var at = DateTimeOffset.UtcNow;
        var sale = OutgoingInvoice.NewSaleDraft(Guid.NewGuid(), Guid.NewGuid(), "PV-2026-0004", Guid.NewGuid(), 1, null, at);
        sale.FreightMode = SaleInvoiceRules.FreightNoTransport;
        OutgoingNfePayloads.Presence(sale).Should().Be(BemAqui.Fiscal.Application.Emitter.NfePresence.InPerson, "retirada no balcão é presencial");
        sale.FreightMode = SaleInvoiceRules.FreightOwnByIssuer;
        OutgoingNfePayloads.Presence(sale).Should().Be(BemAqui.Fiscal.Application.Emitter.NfePresence.Internet);
        var shipment = OutgoingInvoice.NewDraft(Guid.NewGuid(), "ROM-1", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, at);
        OutgoingNfePayloads.Presence(shipment).Should().Be(BemAqui.Fiscal.Application.Emitter.NfePresence.InPersonOutside);
    }
}
