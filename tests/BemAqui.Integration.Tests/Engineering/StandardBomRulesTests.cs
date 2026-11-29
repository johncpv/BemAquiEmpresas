using BemAqui.Engineering.Application;
using BemAqui.Engineering.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Pricing.Application;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Engineering;

/// <summary>ENG-03: regras sem banco da estrutura padrão e das linhas que ela leva à ficha de custo.</summary>
public class StandardBomRulesTests
{
    private sealed class NoConversion : IUnitConversion
    {
        public Task<Result<decimal>> ConvertAsync(Guid itemId, decimal quantity, Guid fromUnitId, Guid toUnitId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<decimal>.Success(quantity * 0.025m));
    }

    [Theory]
    [InlineData(2, 5, 2.1)]
    [InlineData(1, 0, 1)]
    [InlineData(0.3333, 10, 0.3666)]
    public async Task Quantidade_por_unidade_tem_a_perda_e_quatro_casas(decimal quantity, decimal scrap, decimal expected)
    {
        var unit = Guid.NewGuid();
        var perUnit = await BomRules.RequirementAsync(new NoConversion(), Guid.NewGuid(), quantity, 1m, scrap, unit, unit);
        perUnit.Value.Should().Be(expected);
    }

    [Fact]
    public async Task Quantidade_por_unidade_em_outra_unidade_converte_para_a_de_estoque()
    {
        var perUnit = await BomRules.RequirementAsync(new NoConversion(), Guid.NewGuid(), 10m, 1m, 0m, Guid.NewGuid(), Guid.NewGuid());
        perUnit.Value.Should().Be(0.25m);
    }

    [Fact]
    public void Linhas_da_ficha_pela_estrutura_tem_a_revisao_e_pulam_quantidade_zero()
    {
        var steel = Guid.NewGuid();
        var bolt = Guid.NewGuid();
        var standard = new ReleasedStandardBom(Guid.NewGuid(), Guid.NewGuid(), 3, DateTimeOffset.UtcNow, [new(steel, 2.1m), new(bolt, 0m)]);
        var lines = CostSheetEvaluator.StandardLines(standard);
        lines.Should().ContainSingle();
        lines[0].Should().Match<BemAqui.Pricing.Domain.CostLineData>(l =>
            l.CostType == CostType.Material && l.ItemId == steel && l.Quantity == 2.1m && l.UnitCost == null && l.StandardRevision == 3);
    }

    [Fact]
    public void Proprio_produto_tem_mensagem_da_estrutura() => StandardBomRules.SelfMessage.Should().Be("O produto não entra na própria estrutura.");
}
