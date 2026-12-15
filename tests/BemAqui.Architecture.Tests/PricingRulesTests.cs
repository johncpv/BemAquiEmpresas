using BemAqui.Catalog.Domain;
using BemAqui.Commercial.Domain;
using BemAqui.Pricing.Application;
using BemAqui.Pricing.Contracts;
using BemAqui.Pricing.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>PRC-01 (ADR 0055): motor único de formação de preço, arredondamento, validação da política e a regressão "0% = hoje".</summary>
public class PricingRulesTests
{
    // As fórmulas de antes, copiadas da COM-01a (QuotePricing) e da CAT-01 (MarginRules) como referência fixa da regressão.
    private static decimal? LegacyQuote(decimal cost, QuotePricingMode mode, decimal pct) => mode switch
    {
        QuotePricingMode.Markup => Math.Round(cost * (1 + (pct / 100)), 2, MidpointRounding.AwayFromZero),
        _ when pct >= 100 => null,
        _ => Math.Round(cost / (1 - (pct / 100)), 2, MidpointRounding.AwayFromZero),
    };

    private static decimal? LegacyCatalog(decimal cost, decimal? margin, decimal? markup)
    {
        if (cost <= 0m)
        {
            return null;
        }

        decimal? raw = margin is { } m ? (m < 100m ? cost / (1m - (m / 100m)) : null) : markup is { } k ? cost * (1m + (k / 100m)) : null;
        return raw is { } r ? decimal.Ceiling(r * 100m) / 100m : null;
    }

    private static readonly decimal[] Costs = [0m, 0.01m, 7m, 10m, 99.99m, 123.456789m, 1_000m, 4_875.333333m, 48_350m, 186_421.17m, 1_234_567.891234m];
    private static readonly decimal[] Pcts = [0m, 0.5m, 12.5m, 30m, 33m, 33.3333m, 40m, 66.6667m, 99.9999m, 100m, 150m];

    [Fact]
    public void Com_despesas_zero_o_motor_da_o_mesmo_preco_do_orcamento_e_do_catalogo_de_antes()
    {
        foreach (var cost in Costs)
        {
            foreach (var pct in Pcts)
            {
                foreach (var mode in new[] { QuotePricingMode.Markup, QuotePricingMode.Margin })
                {
                    QuotePricing.SuggestedPrice(cost, mode, pct).Should().Be(LegacyQuote(cost, mode, pct), $"orçamento {mode} custo {cost} pct {pct}");
                }

                MarginRules.SuggestedPrice(cost, pct, null).Should().Be(LegacyCatalog(cost, pct, null), $"catálogo margem custo {cost} pct {pct}");
                MarginRules.SuggestedPrice(cost, null, pct).Should().Be(LegacyCatalog(cost, null, pct), $"catálogo markup custo {cost} pct {pct}");
            }
        }
    }

    [Fact]
    public void Markup_divisor_com_despesas_por_dentro()
    {
        // Margem: 100 ÷ (1 − (10% + 40%)) = 200; markup: 100 × 1,5 ÷ 0,9 = 166,67.
        PriceFormation.SuggestedPrice(100m, PriceFormationMode.Margin, 40m, 10m).Should().Be(200m);
        PriceFormation.SuggestedPrice(100m, PriceFormationMode.Markup, 50m, 10m).Should().Be(166.67m);
        PriceFormation.ContributionMargin(200m, 100m, 10m).Should().Be(40m, "(200 − 100 − 20) ÷ 200");
        PriceFormation.MinimumPrice(100m, 15m, 10m).Should().Be(133.33m);
        PriceFormation.MinimumPrice(100m, null, 10m).Should().BeNull("sem margem mínima não há mínimo");
        PriceFormation.SuggestedPrice(100m, PriceFormationMode.Margin, 60m, 40m).Should().BeNull("a soma chegou a 100%");
        PriceFormation.SuggestedPrice(100m, PriceFormationMode.Markup, 500m, 100m).Should().BeNull();
        PriceFormation.HasPrice(PriceFormationMode.Markup, 500m, 99m).Should().BeTrue("no markup só as despesas dividem");
    }

    [Theory]
    [InlineData(PriceRounding.Cent, 10.234, 10.23)]
    [InlineData(PriceRounding.Cent, 10.235, 10.24)]
    [InlineData(PriceRounding.Up010, 10.21, 10.30)]
    [InlineData(PriceRounding.Up010, 10.20, 10.20)]
    [InlineData(PriceRounding.Up050, 10.01, 10.50)]
    [InlineData(PriceRounding.Up100, 10.01, 11.00)]
    [InlineData(PriceRounding.Up100, 10.00, 10.00)]
    [InlineData(PriceRounding.End90, 10.20, 10.90)]
    [InlineData(PriceRounding.End90, 10.95, 11.90)]
    [InlineData(PriceRounding.End99, 10.99, 10.99)]
    [InlineData(PriceRounding.End99, 0.50, 0.99)]
    public void Arredondamento_nunca_fica_abaixo_do_calculado(PriceRounding rounding, double price, double expected) =>
        PriceFormation.Round((decimal)price, rounding).Should().Be((decimal)expected);

    [Fact]
    public void Politica_recusa_percentual_fora_da_faixa_e_soma_sem_preco()
    {
        var ok = new PricingPolicySnapshot(PriceFormationMode.Margin, 40m, 6m, 3m, 1m, PriceRounding.Cent, 15m, CostBasis.AverageCost);
        PricingRules.Validate(ok, 5m).Should().BeNull();
        PricingRules.Validate(ok with { DefaultPct = 90m }, 5m)!.Value.Should().Be(("defaultPct", PricingRules.NoPriceMessage));
        PricingRules.Validate(ok with { MinMarginPct = 95m }, 5m)!.Value.Field.Should().Be("minMarginPct");
        PricingRules.Validate(ok with { TaxPct = -1m }, 5m)!.Value.Field.Should().Be("taxPct");
        PricingRules.Validate(ok with { CommissionPct = 1.12345m }, 5m)!.Value.Field.Should().Be("commissionPct", "até 4 casas");
        PricingRules.Validate(ok with { Mode = PriceFormationMode.Markup, DefaultPct = 1_500m }, 5m)!.Value.Field.Should().Be("defaultPct");
        PricingRules.Validate(ok with { Mode = PriceFormationMode.Markup, DefaultPct = 900m }, 5m).Should().BeNull("markup alto tem preço");
        PricingRules.Validate(ok, 0m)!.Value.Field.Should().Be("costAlertPct");
    }

    [Fact]
    public void Excecao_por_categoria_herda_o_que_ficou_vazio()
    {
        var policy = new PricingPolicySnapshot(PriceFormationMode.Markup, 30m, 6m, 3m, 1m, PriceRounding.End90, null, CostBasis.AverageCost);
        var effective = new PricingCategoryRule { Pct = 50m, CommissionPct = 0m, CostBasis = CostBasis.LastPurchase }.Over(policy);
        effective.Should().Be(policy with { DefaultPct = 50m, CommissionPct = 0m, CostBasis = CostBasis.LastPurchase });
    }

    [Fact]
    public void Nome_da_categoria_compara_sem_acento_maiuscula_e_espaco() =>
        PricingPolicyService.NameKey("  acessórios ").Should().Be(PricingPolicyService.NameKey("ACESSORIOS"));
}
