using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using BemAqui.Sales.Application;
using BemAqui.Sales.Domain;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>CAT-09: disponível do kit (mínimo, para baixo, serviço não limita), explosão da linha, custo da linha e a quantidade por kit.</summary>
public class KitRulesTests
{
    private static readonly Guid Motor = Guid.CreateVersion7();
    private static readonly Guid Controle = Guid.CreateVersion7();
    private static readonly Guid Instalacao = Guid.CreateVersion7();

    private static readonly KitComponentInfo[] Portao =
    [
        new(Motor, 1m, true),
        new(Controle, 2m, true),
        new(Instalacao, 1m, false),
    ];

    [Fact]
    public void Disponivel_e_o_menor_entre_os_componentes_para_baixo()
    {
        var stock = new Dictionary<Guid, decimal> { [Motor] = 10m, [Controle] = 7m };

        var available = KitStock.Available(Portao, id => stock.GetValueOrDefault(id));

        available.Available.Should().Be(3m);
        available.LimitingItemId.Should().Be(Controle);
    }

    [Fact]
    public void Disponivel_nunca_e_negativo_e_servico_nao_limita()
    {
        var stock = new Dictionary<Guid, decimal> { [Motor] = -2m, [Controle] = 50m };

        KitStock.Available(Portao, id => stock.GetValueOrDefault(id)).Available.Should().Be(0m);
        KitStock.Available([new KitComponentInfo(Instalacao, 1m, false)], _ => 0m).Should().Be(new KitAvailability(0m, null));
    }

    [Fact]
    public void Explosao_leva_so_componentes_de_estoque_vezes_a_quantidade()
    {
        KitStock.Explode(3m, Portao).Should().Equal((Motor, 3m), (Controle, 6m));
    }

    [Fact]
    public void Demanda_da_venda_soma_kit_e_linha_comum_na_ordem_das_linhas()
    {
        var kitItem = Guid.CreateVersion7();
        var kit = SaleLine.Create(Guid.CreateVersion7(), Guid.Empty, 1, Guid.Empty, null, kitItem, "Kit portão", "UN", 2m, 900m, 0m, null, null);
        kit.KitComponents = [new SaleLineKitComponent(Motor, 1m), new SaleLineKitComponent(Controle, 2m)];
        var avulso = SaleLine.Create(Guid.CreateVersion7(), Guid.Empty, 2, Guid.Empty, null, Controle, "Controle", "UN", 1m, 50m, 0m, null, null);

        var demand = SaleStockConsumer.Demand([kit, avulso]);

        demand.Should().Equal((Motor, 2m), (Controle, 4m), (Controle, 1m));
        demand.Should().NotContain(d => d.ItemId == kitItem);
    }

    [Fact]
    public void Custo_da_linha_do_kit_e_a_soma_dos_componentes_e_so_com_todos_conhecidos()
    {
        var kit = SaleLine.Create(Guid.CreateVersion7(), Guid.Empty, 1, Guid.Empty, null, Guid.CreateVersion7(), "Kit", "UN", 1m, 900m, 0m, null, null);
        kit.KitComponents = [new SaleLineKitComponent(Motor, 1m), new SaleLineKitComponent(Controle, 2m)];

        SaleStockConsumer.SetLineCosts([kit], new Dictionary<Guid, decimal> { [Motor] = 300m });
        kit.UnitCost.Should().BeNull();

        SaleStockConsumer.SetLineCosts([kit], new Dictionary<Guid, decimal> { [Motor] = 300m, [Controle] = 25.5m });
        kit.UnitCost.Should().Be(351m);
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("0.0001", true)]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("1.00001", false)]
    [InlineData("1000000", false)]
    public void Quantidade_por_kit(string quantity, bool valid) =>
        KitRules.IsValidQuantity(decimal.Parse(quantity, System.Globalization.CultureInfo.InvariantCulture)).Should().Be(valid);
}
