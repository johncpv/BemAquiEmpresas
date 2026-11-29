using BemAqui.Catalog.Domain;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>CAT-08: margem do preço da tabela sobre o custo de referência da ficha (CA 2) e o tom frente ao mínimo e ao sugerido (CA 4).</summary>
public class CatalogPricingRulesTests
{
    [Fact]
    public void Margem_atual_e_a_de_contribuicao_com_as_despesas_por_dentro()
    {
        // Custo 100, despesas 10%: preço 200 → (200 − 100 − 20) ÷ 200 = 40%; preço 125 → (125 − 100 − 12,5) ÷ 125 = 10%.
        PriceSuggestionRules.MarginOf(200m, 100m, 10m).Should().Be(40m);
        PriceSuggestionRules.MarginOf(125m, 100m, 10m).Should().Be(10m);
        PriceSuggestionRules.MarginOf(150m, 100m, 0m).Should().Be(33.3333m);
    }

    [Fact]
    public void Sem_preco_ou_sem_custo_de_referencia_nao_ha_margem()
    {
        PriceSuggestionRules.MarginOf(null, 100m, 10m).Should().BeNull();
        PriceSuggestionRules.MarginOf(200m, null, 10m).Should().BeNull();
        PriceSuggestionRules.MarginOf(0m, 100m, 10m).Should().BeNull();
    }

    [Theory]
    [InlineData(120, PriceMarginTone.Crit)]
    [InlineData(150, PriceMarginTone.Warn)]
    [InlineData(200, PriceMarginTone.Ok)]
    [InlineData(250, PriceMarginTone.Ok)]
    public void Tom_pelo_minimo_e_pelo_sugerido(decimal price, PriceMarginTone tone) =>
        PriceSuggestionRules.ToneOf(price, 100m, 200m, 133.34m).Should().Be(tone);

    [Fact]
    public void Sem_minimo_so_compara_com_o_sugerido_e_sem_custo_nao_ha_tom()
    {
        PriceSuggestionRules.ToneOf(50m, 100m, 200m, null).Should().Be(PriceMarginTone.Warn);
        PriceSuggestionRules.ToneOf(50m, 100m, null, null).Should().Be(PriceMarginTone.Ok);
        PriceSuggestionRules.ToneOf(50m, null, 200m, 150m).Should().Be(PriceMarginTone.None);
        PriceSuggestionRules.ToneOf(null, 100m, 200m, 150m).Should().Be(PriceMarginTone.None);
    }
}
