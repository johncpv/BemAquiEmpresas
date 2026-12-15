using BemAqui.BuildingBlocks.Privacy;
using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00o, unidade: a máscara do comprador (CA 3), a faixa do prazo (CA 6) e a data do fato com ocorrência aberta e fechada (CA 7, fluxos §14).</summary>
public class BuyerDataRulesTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 8, 15, 0, 0, TimeSpan.Zero);

    private static ChannelOrder Order(ChannelOrderStatus status) => ChannelOrder.CreateRejected(Guid.NewGuid(), "ord", "123", status, 100m, At.AddDays(-10), At);

    [Fact]
    public void Mascara_deixa_as_duas_primeiras_letras_os_dois_ultimos_digitos_e_o_cep_parcial()
    {
        BuyerDataMask.Name("Maria da Silva").Should().Be("Ma•••");
        BuyerDataMask.Name("  ").Should().BeNull();
        BuyerDataMask.Name(null).Should().BeNull();
        BuyerDataMask.Document("123.456.789-09").Should().Be("•••.•••.•••-09");
        BuyerDataMask.Document("11222333000181").Should().Be("••.•••.•••/••••-81");
        BuyerDataMask.Document(null).Should().BeNull();
        BuyerDataMask.Zip("01310-100").Should().Be("01310-•••");
        BuyerDataMask.Zip("013").Should().BeNull();
    }

    [Theory]
    [InlineData(29, false)]
    [InlineData(30, true)]
    [InlineData(90, true)]
    [InlineData(365, true)]
    [InlineData(366, false)]
    public void Prazo_aceita_de_30_a_365_dias(int days, bool valid)
    {
        BuyerDataRetention.IsValidDays(days).Should().Be(valid);
        var settings = ChannelOrderSettings.Default();
        var set = settings.SetBuyerDataRetention(days, Guid.NewGuid(), At);
        set.IsSuccess.Should().Be(valid);
        settings.BuyerDataRetentionDays.Should().Be(valid ? days : BuyerDataRetention.DefaultDays);
        if (!valid)
        {
            set.Error!.Message.Should().Be(BuyerDataRetention.RangeMessage);
        }
    }

    [Fact]
    public void Prazo_conta_do_fato_e_pedido_em_andamento_nao_conta()
    {
        // Revisão M5 (ADR 0037, adendo S-7): parado encerra 180 dias depois do último movimento; enviado sem entrega, 90 dias depois do envio.
        BuyerDataRetention.FactAt(Order(ChannelOrderStatus.Paid)).Should().Be(At.AddDays(180));
        BuyerDataRetention.FactAt(Order(ChannelOrderStatus.ReadyToShip)).Should().Be(At.AddDays(180));
        BuyerDataRetention.FactAt(Order(ChannelOrderStatus.Shipped)).Should().Be(At.AddDays(90));
        BuyerDataRetention.FactAt(Order(ChannelOrderStatus.Cancelled)).Should().Be(At);
        BuyerDataRetention.FactAt(Order(ChannelOrderStatus.Delivered)).Should().Be(At);
        BuyerDataRetention.PurgeAfter(new DateOnly(2026, 12, 8), 90).Should().Be(new DateOnly(2027, 3, 8));
        BuyerDataRetention.PurgeAfter(new DateOnly(2026, 12, 8), 10).Should().Be(new DateOnly(2027, 3, 8), "fora da faixa vale o padrão");
    }

    [Fact]
    public void Ocorrencia_aberta_suspende_e_o_prazo_conta_do_fechamento()
    {
        var order = Order(ChannelOrderStatus.Cancelled);
        var pending = order.OpenPending(ChannelOrderPendingKinds.CancelledInChannel, null, null, At)!;
        BuyerDataRetention.HasOpenOccurrence(order).Should().BeTrue();
        BuyerDataRetention.FactAt(order).Should().BeNull("ocorrência aberta: a eliminação espera");

        var closed = At.AddDays(5);
        pending.Resolve(closed);
        BuyerDataRetention.FactAt(order).Should().Be(closed, "o prazo conta a partir do fechamento");

        // Pendência que não é ocorrência (ex.: comprador sem documento) não suspende.
        var other = Order(ChannelOrderStatus.Delivered);
        other.OpenPending(ChannelOrderPendingKinds.BuyerDataMissing, null, null, At);
        BuyerDataRetention.FactAt(other).Should().Be(At);
    }

    [Fact]
    public void Eliminar_e_idempotente_e_eliminado_nao_volta_a_ter_dia()
    {
        var order = Order(ChannelOrderStatus.Delivered);
        order.ScheduleBuyerDataPurge(new DateOnly(2027, 1, 1)).Should().BeTrue();
        order.PurgeBuyerData(keepFiscal: false, At).Should().BeTrue();
        order.PurgeBuyerData(keepFiscal: false, At.AddDays(1)).Should().BeFalse();
        order.BuyerDataPurgedAt.Should().Be(At);
        order.BuyerDataOpen.Should().BeFalse();
        order.ScheduleBuyerDataPurge(null).Should().BeFalse("eliminado não muda mais");
        BuyerDataRetention.FactAt(order).Should().BeNull();
    }
}
