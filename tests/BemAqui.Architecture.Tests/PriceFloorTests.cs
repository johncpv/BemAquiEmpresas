using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>PRC-04 CA 3: a regra única do mínimo (líquido de desconto, desconto do documento rateado, igual passa, sem mínimo nunca está abaixo).</summary>
public class PriceFloorTests
{
    [Fact]
    public void Liquido_de_desconto_e_igual_ao_minimo_passa()
    {
        PriceFloor.IsBelow(49.99m, 50m).Should().BeTrue();
        PriceFloor.IsBelow(50m, 50m).Should().BeFalse();
        PriceFloor.IsBelow(1m, null).Should().BeFalse("sem mínimo, nunca está abaixo");
        PriceFloor.NetUnitPrice(2m, 100m, 20m).Should().Be(90m);
        PriceFloor.NetUnitPrice(0m, 100m, 0m).Should().Be(100m);
    }

    [Fact]
    public void Desconto_do_documento_e_rateado_pelo_liquido()
    {
        // 300 e 100 líquidos; desconto de 40 → 30 e 10. Linha A: (300 − 30) ÷ 3 = 90 < 95; linha B: (100 − 10) ÷ 1 = 90 ≥ 90.
        var lines = new[] { new PriceFloorLine(3m, 100m, 0m, 95m), new PriceFloorLine(1m, 100m, 0m, 90m) };
        PriceFloor.Prorate([300m, 100m], 40m).Should().Equal(30m, 10m);
        PriceFloor.BelowLines(lines, 40m).Should().Equal(0);
        PriceFloor.BelowLines(lines).Should().BeEmpty();
        PriceFloor.BelowLines([new PriceFloorLine(1m, 100m, 60m, 50m)]).Should().Equal(0);
    }

    [Fact]
    public void Rateio_fecha_no_centavo_pelo_maior_resto()
    {
        var shares = PriceFloor.Prorate([10m, 10m, 10m], 0.10m);
        shares.Sum().Should().Be(0.10m);
        shares.Should().Equal(0.04m, 0.03m, 0.03m);
        PriceFloor.Prorate([0m, 10m], 1m).Should().Equal(0m, 1m);
    }
}
