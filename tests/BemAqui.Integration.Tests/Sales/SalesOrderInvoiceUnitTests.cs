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

    private static string Key(string cnpj, int series, long number, DateOnly on, string model = "55")
    {
        var body = "35" + on.ToString("yyMM", System.Globalization.CultureInfo.InvariantCulture) + cnpj + model + series.ToString("D3", System.Globalization.CultureInfo.InvariantCulture)
            + number.ToString("D9", System.Globalization.CultureInfo.InvariantCulture) + "112345678";
        return body + SaleInvoiceRules.CheckDigit(body).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public void M2_chave_conferida_por_inteiro()
    {
        var on = new DateOnly(2026, 12, 8);
        const string cnpj = "11222333000181";
        var key = Key(cnpj, 1, 42, on);
        SaleInvoiceRules.AccessKeyError(key, "11.222.333/0001-81", 1, 42, on).Should().BeNull();
        SaleInvoiceRules.AccessKeyError(key[..43] + ((key[43] - '0' + 1) % 10).ToString(System.Globalization.CultureInfo.InvariantCulture), cnpj, 1, 42, on)!.Value.Message
            .Should().Contain("dígito verificador");
        SaleInvoiceRules.AccessKeyError(Key(cnpj, 1, 42, on, "65"), cnpj, 1, 42, on)!.Value.Message.Should().Contain("modelo 55");
        SaleInvoiceRules.AccessKeyError(key, "99888777000166", 1, 42, on)!.Value.Message.Should().Contain("outro emitente");
        SaleInvoiceRules.AccessKeyError(key, null, 1, 42, on)!.Value.Message.Should().Contain("CNPJ da empresa");
        SaleInvoiceRules.AccessKeyError(key, cnpj, 2, 42, on)!.Value.Field.Should().Be("series");
        SaleInvoiceRules.AccessKeyError(key, cnpj, 1, 43, on)!.Value.Field.Should().Be("number");
        SaleInvoiceRules.AccessKeyError(key, cnpj, 1, 42, on.AddMonths(-1))!.Value.Field.Should().Be("issuedOn");

        // CNPJ alfanumérico (a partir de julho de 2026): a letra vale o código ASCII menos 48 no dígito.
        var alpha = Key("12ABC34501DE35", 1, 42, on);
        SaleInvoiceRules.IsAccessKey(alpha).Should().BeTrue();
        SaleInvoiceRules.AccessKeyError(alpha, "12.ABC.345/01DE-35", 1, 42, on).Should().BeNull();
    }

    [Fact]
    public void A2_linha_fora_da_nota_e_M1_total_da_nota()
    {
        SaleInvoiceRules.OutsideLinesMessage([]).Should().BeNull();
        SaleInvoiceRules.OutsideLinesMessage([3]).Should().StartWith("A linha 3 da venda");
        SaleInvoiceRules.OutsideLinesMessage([4, 2]).Should().StartWith("As linhas 2, 4 da venda");

        SaleInvoiceRules.TotalDivergence(100m, 100m, []).Should().BeNull();
        var ipi = SaleInvoiceRules.TotalDivergence(105m, 100m, [("IPI", 5m), ("ICMS_ST", 0m)]);
        ipi.Should().Contain("IPI").And.Contain("R$ 105,00").And.Contain("R$ 100,00").And.NotContain("ICMS-ST");
        SaleInvoiceRules.TotalDivergence(103m, 100m, [("IPI", 2m), ("ICMS_ST", 1m)]).Should().Contain("IPI").And.Contain("ICMS-ST");
    }

    [Fact]
    public void B5_tpag_da_forma_de_pagamento()
    {
        OutgoingNfePayloads.PaymentMethodFor("17").Should().Be(BemAqui.Fiscal.Application.Emitter.NfePaymentMethod.PixDynamic);
        OutgoingNfePayloads.PaymentMethodFor("01").Should().Be(BemAqui.Fiscal.Application.Emitter.NfePaymentMethod.Cash);
        OutgoingNfePayloads.PaymentMethodFor("90").Should().Be(BemAqui.Fiscal.Application.Emitter.NfePaymentMethod.Other, "venda paga nunca vai como sem pagamento");
        OutgoingNfePayloads.PaymentMethodFor(null).Should().Be(BemAqui.Fiscal.Application.Emitter.NfePaymentMethod.Other);
        var sale = OutgoingInvoice.NewSaleDraft(Guid.NewGuid(), Guid.NewGuid(), "PV-2026-0005", Guid.NewGuid(), 1, null, DateTimeOffset.UtcNow);
        var request = OutgoingNfePayloads.Build(sale, [], "11222333000181", 1, null, [new(BemAqui.Fiscal.Application.Emitter.NfePaymentMethod.PixDynamic, 80m)]);
        request.Payments.Should().ContainSingle().Which.Amount.Should().Be(80m);
    }

    [Fact]
    public void M3_desfazer_registro_so_da_nota_por_fora()
    {
        var at = DateTimeOffset.UtcNow;
        var outside = OutgoingInvoice.RegisteredOutside(Guid.NewGuid(), Guid.NewGuid(), "PV-2026-0006", Guid.NewGuid(), 1, 1, 42, "x", new DateOnly(2026, 12, 8), 10m, null, at);
        outside.UndoOutside("Número digitado errado", null, at).Should().BeNull();
        outside.Status.Should().Be(OutgoingInvoiceStatus.Cancelled);
        outside.CancellationReason.Should().Be("Número digitado errado");
        outside.UndoOutside("De novo, por engano", null, at).Should().Contain("já foi desfeito");
        var draft = OutgoingInvoice.NewSaleDraft(Guid.NewGuid(), Guid.NewGuid(), "PV-2026-0007", Guid.NewGuid(), 1, null, at);
        draft.UndoOutside("Não é nota por fora", null, at).Should().StartWith("Só a nota informada por fora");
    }
}
