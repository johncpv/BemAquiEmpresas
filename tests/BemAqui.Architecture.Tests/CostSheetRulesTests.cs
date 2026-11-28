using BemAqui.Pricing.Application;
using BemAqui.Pricing.Contracts;
using BemAqui.Pricing.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>PRC-02: regras da ficha de custo (proposta pelo tipo, herança, resultado pelo motor único, soma sem custo).</summary>
public class CostSheetRulesTests
{
    private static readonly PricingPolicySnapshot Policy = new(PriceFormationMode.Margin, 40m, 6m, 3m, 1m, PriceRounding.Cent, 15m, CostBasis.AverageCost);

    [Fact]
    public void Proposta_pelo_tipo_nasce_com_o_proprio_item_horas_ou_material_e_horas()
    {
        var item = Guid.NewGuid();
        CostSheetRules.Proposal(item, CostSheetKind.OwnItem).Should().ContainSingle()
            .Which.Should().Match<CostLineData>(l => l.CostType == CostType.Material && l.ItemId == item && l.Quantity == 1m && l.UnitCost == null);
        CostSheetRules.Proposal(item, CostSheetKind.Service).Should().ContainSingle().Which.CostType.Should().Be(CostType.Labor);
        CostSheetRules.Proposal(item, CostSheetKind.Finished).Select(l => l.CostType).Should().Equal(CostType.Material, CostType.Labor);
    }

    [Fact]
    public void Excecao_do_item_vence_a_herdada_e_vazio_herda()
    {
        var effective = CostSheetRules.Over(Policy, CostBasis.LastPurchase, 30m, null, 0m, null, null);
        effective.CostBasis.Should().Be(CostBasis.LastPurchase);
        effective.DefaultPct.Should().Be(30m);
        effective.TaxPct.Should().Be(6m, "vazio herda");
        effective.CommissionPct.Should().Be(0m, "zero é valor próprio, não herança");
        effective.MinMarginPct.Should().Be(15m);
        effective.Mode.Should().Be(PriceFormationMode.Margin, "o modo é sempre o da política");
    }

    [Fact]
    public void Resultado_sai_do_motor_unico()
    {
        var result = CostSheetRules.Result(100m, Policy, null);
        result.VariablePct.Should().Be(10m);
        result.SuggestedPrice.Should().Be(PriceFormation.SuggestedPrice(100m, PriceFormationMode.Margin, 40m, 10m)).And.Be(200m);
        result.MinimumPrice.Should().Be(PriceFormation.MinimumPrice(100m, 15m, 10m));
        result.MarginPct.Should().Be(40m, "margem de contribuição = (200 − 100 − 20) ÷ 200");
    }

    [Fact]
    public void Minimo_fixo_vence_a_margem_minima_e_sem_margem_minima_nao_ha_minimo()
    {
        CostSheetRules.Result(100m, Policy, 180m).MinimumPrice.Should().Be(180m);
        CostSheetRules.Result(100m, Policy with { MinMarginPct = null }, null).MinimumPrice.Should().BeNull();
    }

    [Fact]
    public void Sem_custo_de_referencia_nao_ha_sugerido_nem_margem_e_sem_percentual_nao_ha_sugerido()
    {
        var none = CostSheetRules.Result(null, Policy, null);
        none.SuggestedPrice.Should().BeNull();
        none.MarginPct.Should().BeNull();
        none.MinimumPrice.Should().BeNull();
        CostSheetRules.Result(100m, Policy with { DefaultPct = null }, null).SuggestedPrice.Should().BeNull();
    }

    [Fact]
    public void Custo_de_referencia_some_com_linha_sem_custo_e_soma_com_seis_casas()
    {
        var ok = new CostLineEval(1.1234565m, 1.1234565m, CostSource.Fixed, null, CostLineProblem.None);
        var other = new CostLineEval(2m, 4m, CostSource.AverageCost, null, CostLineProblem.None);
        CostSheetEvaluator.ReferenceCost([ok, other]).Should().Be(5.123457m);
        CostSheetEvaluator.ReferenceCost([ok, new CostLineEval(null, null, CostSource.HourlyCost, null, CostLineProblem.None)]).Should().BeNull("nunca um sugerido baixo por faltar custo");
        CostSheetEvaluator.ReferenceCost([]).Should().BeNull();
        CostSheetRules.LineTotal(2.5m, 1.0000005m).Should().Be(2.500001m);
    }
}
