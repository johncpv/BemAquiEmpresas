using BemAqui.Catalog.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>CAT-03a: preço da derivada, tabela pelo custo, vigência, validação da regra e a ordem da resolução.</summary>
public class PriceListRulesTests
{
    [Fact]
    public void Derivada_aplica_percentual_ou_valor_com_arredondamento()
    {
        PriceListRules.Derive(100m, -8m, null, PriceRounding.Cent).Should().Be(92m);
        PriceListRules.Derive(10m, 12.5m, null, PriceRounding.Cent).Should().Be(11.25m);
        PriceListRules.Derive(10m, 12.5m, null, PriceRounding.End90).Should().Be(11.90m);
        PriceListRules.Derive(10m, 3m, null, PriceRounding.Up050).Should().Be(10.50m);
        PriceListRules.Derive(10m, null, -2.5m, PriceRounding.Cent).Should().Be(7.5m);
        PriceListRules.Derive(10m, null, 5m, PriceRounding.Cent).Should().Be(15m);
        PriceListRules.Derive(10m, null, -10m, PriceRounding.Cent).Should().BeNull("preço que não fica acima de zero deixa o produto sem preço na tabela");
        PriceListRules.Derive(1m, -99.9999m, null, PriceRounding.Cent).Should().BeNull("arredondado vira zero");
    }

    [Fact]
    public void Derivada_so_calcula_na_regra_base()
    {
        var fixedList = new PriceList { RuleKind = PriceRuleKind.Fixed, AdjustPct = 10m };
        PriceListRules.Derive(100m, fixedList).Should().BeNull();
        var derived = new PriceList { RuleKind = PriceRuleKind.BaseList, AdjustPct = 10m, Rounding = PriceRounding.Cent };
        PriceListRules.Derive(100m, derived).Should().Be(110m);
    }

    [Fact]
    public void Tabela_pelo_custo_usa_a_margem_de_contribuicao_com_despesas_por_dentro()
    {
        PriceListRules.FromCost(100m, 40m, 10m, PriceRounding.Cent).Should().Be(200m, "100 ÷ (1 − 0,5)");
        PriceListRules.FromCost(0m, 40m, 0m, PriceRounding.Cent).Should().BeNull();
        PriceListRules.FromCost(100m, 95m, 10m, PriceRounding.Cent).Should().BeNull("margem + despesas ≥ 100%");
    }

    [Fact]
    public void Vigencia_inclusiva_e_padrao_sempre_vale()
    {
        var today = new DateOnly(2026, 11, 29);
        var promo = new PriceList { ValidFrom = today, ValidTo = today };
        PriceListRules.IsInForce(promo, today).Should().BeTrue();
        PriceListRules.IsInForce(promo, today.AddDays(1)).Should().BeFalse();
        PriceListRules.IsInForce(promo, today.AddDays(-1)).Should().BeFalse();
        PriceListRules.IsInForce(new PriceList { IsActive = false }, today).Should().BeFalse();
        PriceListRules.IsInForce(new PriceList { IsDefault = true, ValidTo = today.AddDays(-5) }, today).Should().BeTrue();
    }

    [Fact]
    public void Validacao_dos_percentuais_e_do_valor()
    {
        PriceListRules.IsValidAdjustPct(-8m).Should().BeTrue();
        PriceListRules.IsValidAdjustPct(-100m).Should().BeFalse();
        PriceListRules.IsValidAdjustPct(1000.0001m).Should().BeFalse();
        PriceListRules.IsValidAdjustPct(1.23456m).Should().BeFalse();
        PriceListRules.IsValidAdjustAmount(0m).Should().BeFalse();
        PriceListRules.IsValidAdjustAmount(-1.5m).Should().BeTrue();
        PriceListRules.IsValidAdjustAmount(1.555m).Should().BeFalse();
        PriceListRules.IsValidMarginPct(100m).Should().BeFalse();
        PriceListRules.IsValidMarginPct(0m).Should().BeTrue();
    }

    [Fact]
    public void Resolucao_promocao_cliente_canal_especifico_canal_padrao()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        var c = Guid.CreateVersion7();
        var d = Guid.CreateVersion7();
        var e = Guid.CreateVersion7();
        var f = Guid.CreateVersion7();
        var all = new[]
        {
            new PriceCandidate(a, PriceCandidateOrigin.Default, false, 10m),
            new PriceCandidate(b, PriceCandidateOrigin.Channel, false, 11m),
            new PriceCandidate(c, PriceCandidateOrigin.Channel, true, 12m),
            new PriceCandidate(d, PriceCandidateOrigin.Customer, false, 13m),
            new PriceCandidate(e, PriceCandidateOrigin.Promotion, false, 9m),
            new PriceCandidate(f, PriceCandidateOrigin.Promotion, false, 8m),
        };
        PriceListRules.Resolve(all)!.ListId.Should().Be(f, "entre promoções vale o menor preço");
        PriceListRules.Resolve(all.Where(x => x.Origin != PriceCandidateOrigin.Promotion))!.ListId.Should().Be(d);
        PriceListRules.Resolve(all.Where(x => x.Origin is PriceCandidateOrigin.Channel or PriceCandidateOrigin.Default))!.ListId.Should().Be(c, "a do aplicativo/loja vence a geral do canal");
        PriceListRules.Resolve(all.Where(x => x.Origin == PriceCandidateOrigin.Default))!.ListId.Should().Be(a);
        PriceListRules.Resolve([]).Should().BeNull();
    }

    [Fact]
    public void Promocao_nunca_encarece_so_vence_com_preco_menor_ou_igual_ao_de_sem_ela()
    {
        var customer = new PriceCandidate(Guid.CreateVersion7(), PriceCandidateOrigin.Customer, false, 80m);
        var standard = new PriceCandidate(Guid.CreateVersion7(), PriceCandidateOrigin.Default, false, 100m);
        var expensive = new PriceCandidate(Guid.CreateVersion7(), PriceCandidateOrigin.Promotion, false, 90m);
        var equal = new PriceCandidate(Guid.CreateVersion7(), PriceCandidateOrigin.Promotion, false, 80m);

        PriceListRules.Resolve([standard, customer, expensive]).Should().Be(customer, "a promoção de 90 encareceria o preço de cliente de 80");
        PriceListRules.Resolve([standard, customer, expensive, equal]).Should().Be(equal, "a promoção igual ao preço de sem ela vale");
        PriceListRules.Resolve([standard, expensive]).Should().Be(expensive);
        PriceListRules.Resolve([expensive]).Should().Be(expensive, "sem outra candidata, a promoção vale");
    }
}
