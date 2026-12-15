using BemAqui.BuildingBlocks.Tenancy;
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
    /// <summary>1 PC = 0,025 KG, arredondado a 4 casas como o <c>UnitConverter</c> do Estoque.</summary>
    private sealed class PieceToKg : IUnitConversion
    {
        public Task<Result<decimal>> ConvertAsync(Guid itemId, decimal quantity, Guid fromUnitId, Guid toUnitId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<decimal>.Success(Math.Round(quantity * 0.025m, 4, MidpointRounding.AwayFromZero)));
    }

    [Theory]
    [InlineData(2, 5, 2.1)]
    [InlineData(1, 0, 1)]
    [InlineData(0.3333, 10, 0.36663)]
    public async Task Quantidade_por_unidade_tem_a_perda_e_seis_casas(decimal quantity, decimal scrap, decimal expected)
    {
        var unit = Guid.NewGuid();
        var perUnit = await StandardBomRules.PerUnitAsync(new PieceToKg(), Guid.NewGuid(), quantity, scrap, unit, unit);
        perUnit.Value.Should().Be(expected);
    }

    [Theory]
    [InlineData(10, 0.25)]
    [InlineData(0.001, 0.000025)]
    [InlineData(0.0001, 0.000003)]
    public async Task Quantidade_por_unidade_em_outra_unidade_converte_com_seis_casas(decimal quantity, decimal expected)
    {
        var perUnit = await StandardBomRules.PerUnitAsync(new PieceToKg(), Guid.NewGuid(), quantity, 0m, Guid.NewGuid(), Guid.NewGuid());
        perUnit.Value.Should().Be(expected, "a conversão do Estoque arredonda a 4 casas; a estrutura guarda 6 (M2)");
    }

    [Fact]
    public void Linha_com_quantidade_que_zera_nao_e_liberada()
    {
        StandardBomRules.RoundsToZero(0.0001m, 0m).Should().BeTrue();
        StandardBomRules.RoundsToZero(0.0001m, 0.000003m).Should().BeFalse();
    }

    [Fact]
    public void Linhas_da_ficha_pela_estrutura_tem_a_revisao_e_a_de_quantidade_zero_fica_sem_custo()
    {
        var steel = Guid.NewGuid();
        var bolt = Guid.NewGuid();
        var standard = new ReleasedStandardBom(Guid.NewGuid(), Guid.NewGuid(), 3, DateTimeOffset.UtcNow, [new(steel, 2.1m), new(bolt, 0m)]);
        var lines = CostSheetEvaluator.StandardLines(standard);
        lines.Should().HaveCount(2, "a linha de quantidade 0 não some em silêncio (M2)");
        lines[0].Should().Match<BemAqui.Pricing.Domain.CostLineData>(l =>
            l.CostType == CostType.Material && l.ItemId == steel && l.Quantity == 2.1m && l.UnitCost == null && l.StandardRevision == 3);
        CostSheetEvaluator.WithoutQuantity(lines[0]).Should().BeFalse();
        CostSheetEvaluator.WithoutQuantity(lines[1]).Should().BeTrue("entra como \"Sem custo\"");
    }

    [Fact]
    public async Task Contrato_nao_entrega_estrutura_sem_o_modulo_engineering_liberado()
    {
        var contract = new StandardBomsContract(null!, new TenantContextHolder());
        (await contract.ReleasedForItemsAsync([Guid.NewGuid()])).Should().BeEmpty("sem tenant resolvido com o módulo, nada sai (B5)");

        var holder = new TenantContextHolder();
        holder.Set(new ResolvedTenant(new TenantInfo(Guid.NewGuid(), "t", default), "T", null, "t.local", "x") { Kind = BemAqui.SharedKernel.TenantKind.Live, ReleasedModules = new HashSet<string> { "pricing" } });
        (await new StandardBomsContract(null!, holder).ReleasedForItemsAsync([Guid.NewGuid()])).Should().BeEmpty("engineering não liberado no tenant");
    }

    [Fact]
    public void Mensagens_nomeiam_o_componente()
    {
        StandardBomRules.SelfMessage.Should().Be("O produto não entra na própria estrutura.");
        StandardBomRules.CycleMessage("PA-2", "Cabine").Should().Contain("PA-2 – Cabine");
        StandardBomRules.InactiveMessage("MP-1", "Chapa").Should().Contain("MP-1 – Chapa").And.Contain("inativo");
    }

    /// <summary>CFG-05b A-1 e A-2: produto acabado pelo tipo (qualquer suprimento); outro tipo só Fabricado; Serviço nunca.</summary>
    [Theory]
    [InlineData(ItemType.Finished, SupplyMode.Buy, true)]
    [InlineData(ItemType.Finished, SupplyMode.Make, true)]
    [InlineData(ItemType.Component, SupplyMode.Make, true)]
    [InlineData(ItemType.RawMaterial, SupplyMode.Make, true)]
    [InlineData(ItemType.Component, SupplyMode.Buy, false)]
    [InlineData(ItemType.Service, SupplyMode.Make, false)]
    public void Pode_ter_estrutura_o_acabado_e_o_item_fabricado(ItemType type, SupplyMode mode, bool expected)
    {
        var item = new ItemSummary(Guid.NewGuid(), "X", "X", type, Guid.NewGuid(), "UN", null, false, false, null, true, false, SupplyMode: mode);
        StandardBomRules.CanHaveStructure(item).Should().Be(expected);
    }
}
