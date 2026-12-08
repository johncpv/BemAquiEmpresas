using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>
/// MKT-00i1, regras puras: o percurso dos valores de <see cref="SaleChannel"/> e de <see cref="PaymentMethodType"/> nos pontos de escolha (CA 3), a máquina com as
/// transições novas do pedido pago fora (CA 5 e 6), o próximo passo e o texto de fora sem HTML (CA 16).
/// </summary>
public sealed class ExternallyPaidOrderRulesUnitTests
{
    public static TheoryData<SaleChannel> Channels => new(Enum.GetValues<SaleChannel>());

    public static TheoryData<PaymentMethodType> MethodTypes => new(Enum.GetValues<PaymentMethodType>());

    [Theory]
    [MemberData(nameof(Channels))]
    public void Todo_canal_de_venda_tem_rotulo_e_regra_de_caixa(SaleChannel channel)
    {
        SaleReceivablesConsumer.ChannelLabel(channel.ToString()).Should().NotBe(channel.ToString(), "todo canal tem rótulo em português no recebível de venda");
        var withRegister = SaleRules.ChannelErrors(channel, Guid.NewGuid(), Guid.NewGuid());
        if (SaleRules.HasRegister(channel))
        {
            SaleRules.ChannelErrors(channel, null, null).Should().ContainKeys("registerId", "cashSessionId");
        }
        else if (channel is SaleChannel.Online or SaleChannel.ServiceOrder or SaleChannel.Marketplace)
        {
            withRegister.Should().ContainKeys("registerId", "cashSessionId");
        }
    }

    [Theory]
    [MemberData(nameof(MethodTypes))]
    public void Todo_tipo_de_forma_tem_codigo_da_nota(PaymentMethodType type) =>
        PaymentMethod.NfeCodes.Should().Contain(PaymentMethod.DefaultNfeCode(type));

    [Fact]
    public void Pago_fora_nao_pede_adquirente_nem_da_troco_e_e_a_forma_de_sistema()
    {
        PaymentMethod.RequiresAcquirer(PaymentMethodType.PaidExternally).Should().BeFalse();
        PaymentMethod.AcceptsAcquirer(PaymentMethodType.PaidExternally).Should().BeFalse();
        PaymentMethod.InstallmentRange(PaymentMethodType.PaidExternally).Should().Be((1, 1));
        PaidExternallyMethodContract.IsSystem(new PaymentMethod { Type = PaymentMethodType.PaidExternally }).Should().BeTrue();
        PaidExternallyMethodContract.IsSystem(new PaymentMethod { Type = PaymentMethodType.Pix }).Should().BeFalse();
    }

    [Fact]
    public void Pedido_pago_fora_nasce_aberto_ou_pago_sem_rascunho_e_o_proximo_passo_nao_e_cobrar()
    {
        var now = DateTimeOffset.UtcNow;
        var open = SalesOrder.ImportExternal(Guid.NewGuid(), "PV-2026-0001", SalesOrderOrigin.Marketplace, "fonte:conta:1", "h", "fonte", Guid.NewGuid(), "1", SaleChannel.Marketplace,
            false, Guid.NewGuid(), null, Guid.NewGuid(), null, paid: false, now.AddHours(2), now);
        (open.Status, open.IsExternallyPaid, open.PaidExternally, open.HoldUntil, open.SaleId is not null).Should().Be((SalesOrderStatus.Open, true, true, (DateTimeOffset?)now.AddHours(2), true));
        SalesOrderService.NextStepOf(open).Should().Be(SalesOrderNextStep.AwaitPayment);
        SalesOrderRules.Can(open.Status, SalesOrderAction.Pay).Should().BeTrue("Open → Paid pelo MarkPaidAsync");

        open.Pay(SalesOrderPaymentKind.PaidExternally, now);
        (open.Status, open.HoldUntil).Should().Be((SalesOrderStatus.Paid, (DateTimeOffset?)null));
        SalesOrderService.NextStepOf(open).Should().Be(SalesOrderNextStep.Pick, "pago fora segue para Separar (VND-02b-1)");

        var paid = SalesOrder.ImportExternal(Guid.NewGuid(), "PV-2026-0002", SalesOrderOrigin.Marketplace, "fonte:conta:2", "h", "fonte", null, null, SaleChannel.Marketplace,
            true, Guid.NewGuid(), null, Guid.NewGuid(), null, paid: true, now.AddHours(2), now);
        (paid.HoldUntil, paid.BelowMinimumExternal, paid.BelowMinimum).Should().Be(((DateTimeOffset?)null, true, false));
    }

    [Theory]
    [InlineData("<b>Loja</b> A", 40, "Loja  A")]
    [InlineData("  ok  ", 40, "ok")]
    [InlineData("<script></script>", 40, null)]
    [InlineData("abcdef", 3, "abc")]
    [InlineData("a\u0007b", 40, "ab")]
    public void Texto_de_fora_sai_sem_html_sem_controle_e_no_tamanho(string input, int max, string? expected) =>
        SalesOrderService.Plain(input, max).Should().Be(expected);
}
