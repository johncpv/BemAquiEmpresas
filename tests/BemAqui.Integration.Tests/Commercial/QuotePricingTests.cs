using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>COM-01a CA 12 e 15: preço sugerido, rótulos equivalentes e totais com o arredondamento da ADR 0019 §9.</summary>
public class QuotePricingTests
{
    [Fact]
    public void Markup_e_margem_do_exemplo_da_story()
    {
        QuotePricing.SuggestedPrice(1_000m, QuotePricingMode.Markup, 40m).Should().Be(1_400m);
        QuotePricing.MarginFromMarkup(40m).Should().Be(28.5714m);
        QuotePricing.SuggestedPrice(1_000m, QuotePricingMode.Margin, 40m).Should().Be(1_666.67m);
        QuotePricing.MarkupFromMargin(40m).Should().Be(66.6667m);
        QuotePricing.SuggestedPrice(1_000m, QuotePricingMode.Margin, 100m).Should().BeNull("margem de 100% não tem preço");
    }

    [Fact]
    public void Preco_digitado_recalcula_o_percentual_e_os_totais_arredondam_por_produto()
    {
        QuotePricing.PctOf(1_000m, 1_250m, QuotePricingMode.Markup).Should().Be(25m);
        QuotePricing.PctOf(1_000m, 1_250m, QuotePricingMode.Margin).Should().Be(20m);
        QuotePricing.LineTotal(3.3333m, 1.005m).Should().Be(3.35m);
        var (cost, price, margin) = QuotePricing.Totals([(2m, 100.005m, 150m), (1.5m, 33.333333m, 40m)]);
        cost.Should().Be(200.01m + 50m);
        price.Should().Be(360m);
        margin.Should().Be(30.5528m);
        QuotePricing.Totals([(1m, 10m, 0m)]).Margin.Should().BeNull();
        QuotePricing.Totals([(1m, 100m, 80m)]).Margin.Should().Be(-25m, "margem negativa não bloqueia");
    }

    [Fact]
    public void Prc03_sugerido_com_despesas_e_conversao_do_percentual_entre_modos()
    {
        QuotePricing.SuggestedPrice(100m, QuotePricingMode.Margin, 40m, 10m, PriceRounding.Cent).Should().Be(200m);
        QuotePricing.SuggestedPrice(100m, QuotePricingMode.Markup, 40m, 0m, PriceRounding.Cent).Should().Be(QuotePricing.SuggestedPrice(100m, QuotePricingMode.Markup, 40m));
        QuotePricing.SuggestedPrice(100m, QuotePricingMode.Margin, 40m, 10m, PriceRounding.End90).Should().Be(200.90m);

        // O mesmo preço nos dois modos, com e sem despesas.
        QuotePricing.ConvertPct(40m, PriceFormationMode.Markup, PriceFormationMode.Margin, 0m).Should().Be(28.5714m);
        QuotePricing.ConvertPct(40m, PriceFormationMode.Margin, PriceFormationMode.Markup, 0m).Should().Be(66.6667m);
        var margin = QuotePricing.ConvertPct(40m, PriceFormationMode.Markup, PriceFormationMode.Margin, 10m)!.Value;
        PriceFormation.SuggestedPrice(1_000m, PriceFormationMode.Margin, margin, 10m).Should().BeApproximately(PriceFormation.SuggestedPrice(1_000m, PriceFormationMode.Markup, 40m, 10m)!.Value, 0.01m);
        QuotePricing.ConvertPct(95m, PriceFormationMode.Margin, PriceFormationMode.Markup, 10m).Should().BeNull("margem mais despesas de 100% ou mais não tem markup");
    }

    [Fact]
    public void Prc03_orcado_leva_as_despesas_e_sem_elas_fica_como_antes()
    {
        var withExpenses = new QuoteItem { QuoteId = Guid.NewGuid(), Quantity = 2m, UnitCost = 120m, UnitPrice = 240m, TaxPct = 6m, CommissionPct = 3m, ExpensesPct = 1m };
        var listed = new QuoteItem { QuoteId = Guid.NewGuid(), Quantity = 2m, UnitCost = 60m, UnitPrice = 99.90m, TaxPct = 6m, CommissionPct = 3m, ExpensesPct = 1m };
        var costs = new[]
        {
            new QuoteItemCost { QuoteItemId = withExpenses.Id, CostType = CostType.Material, Quantity = 1m, UnitCost = 120m, Total = 120m },
            new QuoteItemCost { QuoteItemId = listed.Id, CostType = CostType.Material, Quantity = 1m, UnitCost = 60m, Total = 60m },
        };
        var budget = QuoteApprovalService.Budget(360m, [withExpenses, listed], costs).ToDictionary(b => b.Type, b => b.Amount);
        budget.Should().BeEquivalentTo(new Dictionary<CostType, decimal> { [CostType.Material] = 360m, [CostType.Tax] = 40.79m, [CostType.Other] = 27.19m });

        // Regressão: sem despesas, o orçado fecha no custo total, como na COM-04a CA 8.
        var legacy = new QuoteItem { QuoteId = Guid.NewGuid(), Quantity = 3m, UnitCost = 10m, UnitPrice = 50m };
        QuoteApprovalService.Budget(30m, [legacy], [new QuoteItemCost { QuoteItemId = legacy.Id, CostType = CostType.Freight, Quantity = 1m, UnitCost = 10m, Total = 10m }])
            .Should().Equal((CostType.Freight, 30m));
    }
}
