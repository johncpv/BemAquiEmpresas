using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00n, unidade: o cálculo único da margem da venda (Vendas, CA 3 e 6), a composição da sobra e a % (CA 5), o imposto nos três estados (CA 11 e 12), o rateio por
/// produto (CA 15) e o parâmetro do imposto estimado na conta (CA 11).
/// </summary>
public class ChannelResultRulesTests
{
    private static readonly Guid P1 = Guid.NewGuid();
    private static readonly Guid P2 = Guid.NewGuid();

    // ---- Cálculo único da margem da venda (Vendas).

    [Fact]
    public void Margem_da_venda_e_total_menos_custo_da_baixa_em_centavos()
    {
        var lines = new List<SaleMarginLineInput>
        {
            new(P1, Guid.NewGuid(), 2m, 300m, 40.123456m),
            new(P2, null, 1m, 50m, null), // serviço: sem item, não pede custo
        };
        var figures = SaleMarginRules.Compute(350m, lines);
        figures.Should().Be(new SaleMarginFigures(350m, 80.25m, 269.75m, false));
    }

    [Fact]
    public void Linha_de_estoque_sem_custo_deixa_a_venda_sem_custo_e_sem_margem_nunca_custo_zero()
    {
        var lines = new List<SaleMarginLineInput> { new(P1, Guid.NewGuid(), 1m, 100m, null) };
        // Sem baixa, ou com baixa pendente (falta de item sem entrada, A2): "Sem custo" até o custo chegar.
        SaleMarginRules.Compute(100m, lines).Should().Be(new SaleMarginFigures(100m, null, null, true));
        SaleMarginRules.LineWithoutCost(lines[0]).Should().BeTrue();
        SaleMarginRules.LineWithoutCost(new SaleMarginLineInput(P2, null, 1m, 10m, null)).Should().BeFalse("serviço não pede custo");
    }

    [Fact]
    public void Linhas_somam_a_venda_com_o_frete_rateado_e_o_resto_na_maior()
    {
        var lines = new List<SaleMarginLineInput> { new(P1, Guid.NewGuid(), 2m, 200m, 33.333333m), new(P2, Guid.NewGuid(), 1m, 100m, 10m) };
        var figures = SaleMarginRules.Compute(310m, lines); // frete 10
        var split = SaleMarginRules.Lines(figures, lines);
        split.Sum(l => l.Revenue).Should().Be(310m);
        split.Sum(l => l.Cost!.Value).Should().Be(figures.Cost!.Value);
        split[0].Revenue.Should().Be(206.67m);
        split[1].Revenue.Should().Be(103.33m);
    }

    [Fact]
    public void Rateio_em_centavos_soma_o_valor_e_o_resto_fica_na_maior_parte()
    {
        MoneySplit.ByWeight(10m, [1m, 1m, 1m]).Should().Equal(3.34m, 3.33m, 3.33m);
        MoneySplit.ByWeight(10m, [1m, 2m, 1m]).Should().Equal(2.50m, 5.00m, 2.50m);
        MoneySplit.ByWeight(0.01m, [3m, 1m]).Sum().Should().Be(0.01m);
        MoneySplit.ByWeight(7m, [0m, 0m]).Should().Equal(7m, 0m);
        MoneySplit.ByWeight(-4.99m, [100m, 50m]).Sum().Should().Be(-4.99m);
    }

    // ---- Composição da sobra (CA 5) e o percentual.

    [Fact]
    public void Sobra_e_margem_menos_tarifas_menos_imposto()
    {
        ChannelResultRules.Leftover(220m, 60m, 18m).Should().Be(142m);
        ChannelResultRules.Leftover(220m, 60m, null).Should().Be(160m, "sem imposto: falta a nota, o imposto não entra na conta");
        ChannelResultRules.Leftover(null, 60m, 18m).Should().BeNull("sem custo não há sobra");
    }

    [Fact]
    public void Percentual_com_uma_casa_e_nulo_com_receita_zero()
    {
        ChannelResultRules.Percent(160m, 300m).Should().Be(53.3m);
        ChannelResultRules.Percent(0.05m, 1000m).Should().Be(0.0m);
        ChannelResultRules.Percent(-10m, 300m).Should().Be(-3.3m);
        ChannelResultRules.Percent(10m, 0m).Should().BeNull();
        ChannelResultRules.Percent(-10m, -50m).Should().BeNull("receita negativa (só devolução) não tem %, revisão B1");
        ChannelResultRules.Percent(null, 300m).Should().BeNull();
        ChannelResultRules.ConfirmedPercent(186m, 300m).Should().Be(62);
        ChannelResultRules.ConfirmedPercent(0m, 0m).Should().BeNull();
    }

    // ---- Imposto (CA 11 a 13).

    [Fact]
    public void Imposto_da_nota_vale_sobre_o_estimado_e_sem_os_dois_falta_a_nota()
    {
        ChannelResultRules.Tax(300m, 27.5m, ChannelTaxSource.Invoice, 6m).Should().Be(((decimal?)27.5m, ChannelTaxState.Invoice));
        ChannelResultRules.Tax(300m, 27.5m, ChannelTaxSource.ExternalXml, null).Should().Be(((decimal?)27.5m, ChannelTaxState.ExternalXml));
        ChannelResultRules.Tax(300m, null, null, 6m).Should().Be(((decimal?)18m, ChannelTaxState.Estimated));
        ChannelResultRules.Tax(129.9m, null, null, 6.5m).Should().Be(((decimal?)8.44m, ChannelTaxState.Estimated));
        ChannelResultRules.Tax(300m, null, null, null).Should().Be(((decimal?)null, ChannelTaxState.Missing));
    }

    [Fact]
    public void Tarifas_de_uma_etapa_somam_cobrancas_menos_creditos_e_a_final_ausente_e_nula()
    {
        var order = Guid.NewGuid();
        var fees = new[]
        {
            ChannelOrderFee.Expected(order, new ChannelFeeLine(ChannelFeeKinds.Commission, 36m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource, null), DateTimeOffset.UtcNow),
            ChannelOrderFee.Expected(order, new ChannelFeeLine(ChannelFeeKinds.Adjustment, 2.5m, ChannelFeeDirection.Credit, ChannelFeeSource.OrderResource, null), DateTimeOffset.UtcNow),
        };
        ChannelResultRules.Fees(fees, ChannelFeeStage.Expected).Should().Be(33.5m);
        ChannelResultRules.Fees(fees, ChannelFeeStage.Final).Should().BeNull();
    }

    // ---- Pedido no período, devolução e rateio por produto (CA 15 e 16).

    private static readonly DateOnly Day = new(2026, 12, 9);

    private static ChannelOrder Order(decimal expectedFee)
    {
        var order = ChannelOrder.CreateRejected(Guid.NewGuid(), "test", "123", ChannelOrderStatus.Paid, 300m, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        order.Fees.Add(ChannelOrderFee.Expected(order.Id, new ChannelFeeLine(ChannelFeeKinds.Commission, expectedFee, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource, null),
            DateTimeOffset.UtcNow));
        return order;
    }

    private static readonly Guid L1 = Guid.NewGuid();
    private static readonly Guid L2 = Guid.NewGuid();

    private static SaleMargin Sale(DateOnly date, params SaleReturnAmount[] returns) => new(Guid.NewGuid(), Guid.NewGuid(), date, 300m, 80m, 220m, false,
        [new SaleMarginLine(P1, 2m, 200m, 50m, L1), new SaleMarginLine(P2, 1m, 100m, 30m, L2)], returns);

    private static SaleMargin NoCostSale(DateOnly date) => new(Guid.NewGuid(), Guid.NewGuid(), date, 150m, null, null, true,
        [new SaleMarginLine(P2, 1m, 150m, null, Guid.NewGuid(), true)], []);

    private static ChannelOrder OrderWithoutFees() =>
        ChannelOrder.CreateRejected(Guid.NewGuid(), "test", "124", ChannelOrderStatus.Paid, 300m, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    [Fact]
    public void Devolucao_no_periodo_reduz_a_receita_e_a_sobra_na_data_dela_sem_contar_tarifa_duas_vezes()
    {
        var withReturn = BemAqui.Marketplaces.Application.Results.ChannelResultCalculator.Build(Order(60m), Sale(Day, new SaleReturnAmount(Day, 100m)), Day, Day, null, false);
        (withReturn.Revenue, withReturn.Margin, withReturn.FeesExpected, withReturn.LeftoverExpected).Should().Be((200m, (decimal?)120m, 60m, (decimal?)60m));

        // A venda é do mês passado e a devolução é deste: só a devolução entra, sem tarifa nem imposto.
        var returnOnly = BemAqui.Marketplaces.Application.Results.ChannelResultCalculator.Build(Order(60m), Sale(Day.AddMonths(-1), new SaleReturnAmount(Day, 100m)), Day, Day, 6m,
            false);
        // Sem tarifa; o imposto estimado volta pela receita devolvida (M3): −6% de 100.
        (returnOnly.InPeriod, returnOnly.Date, returnOnly.Revenue, returnOnly.FeesExpected, returnOnly.Tax, returnOnly.LeftoverExpected)
            .Should().Be((false, Day, -100m, 0m, (decimal?)-6m, (decimal?)-94m));
    }

    [Fact]
    public void Rateio_por_produto_soma_o_mesmo_que_os_pedidos()
    {
        var figures = new[]
        {
            BemAqui.Marketplaces.Application.Results.ChannelResultCalculator.Build(Order(33.33m), Sale(Day), Day, Day, 6.5m, false),
            BemAqui.Marketplaces.Application.Results.ChannelResultCalculator.Build(Order(10.01m), Sale(Day, new SaleReturnAmount(Day, 7m)), Day, Day, null, false),
        };
        var products = BemAqui.Marketplaces.Application.Results.ChannelResultCalculator.Products(figures, new Dictionary<Guid, string>(), true);
        var totals = BemAqui.Marketplaces.Application.Results.ChannelResultCalculator.Totals(figures, true);
        products.Sum(p => p.Revenue).Should().Be(totals.Revenue);
        products.Sum(p => p.FeesExpected!.Value).Should().Be(totals.FeesExpected!.Value);
        products.Sum(p => p.Tax!.Value).Should().Be(totals.Tax!.Value);
        products.Sum(p => p.LeftoverExpected!.Value).Should().Be(totals.LeftoverExpected!.Value);
        products.Sum(p => p.Cost!.Value).Should().Be(totals.Cost!.Value);
        products.Should().OnlyContain(p => p.Name == "Produto removido");
    }

    // ---- Revisão de segurança: M1 a M4, A1, B5.

    [Fact]
    public void Devolucao_de_item_que_volta_ao_estoque_devolve_o_custo_e_o_imposto_estimado_e_sobre_a_receita_liquida()
    {
        // M3: devolvida a linha P2 (receita 100, custo 30) ao estoque.
        var returned = new SaleReturnAmount(Day, 100m, 30m, [new SaleReturnLineAmount(L2, P2, 1m, 100m, 30m)]);
        var f = BemAqui.Marketplaces.Application.Results.ChannelResultCalculator.Build(Order(60m), Sale(Day, returned), Day, Day, 6m, false);
        (f.Revenue, f.Cost, f.Margin, f.Tax).Should().Be((200m, (decimal?)50m, (decimal?)150m, (decimal?)12m));
        f.LeftoverExpected.Should().Be(150m - 60m - 12m);

        SaleMarginRules.ReturnedCost(true, Guid.NewGuid(), 15m, 2m, true).Should().Be(30m);
        SaleMarginRules.ReturnedCost(true, Guid.NewGuid(), 15m, 2m, false).Should().Be(0m, "na perda o custo não volta");
        SaleMarginRules.ReturnedCost(false, Guid.NewGuid(), null, 2m, true).Should().BeNull();
    }

    [Fact]
    public void Por_produto_a_devolucao_fica_no_produto_devolvido()
    {
        // M4: a devolução é da linha P2; P1 não perde receita.
        var returned = new SaleReturnAmount(Day, 100m, 30m, [new SaleReturnLineAmount(L2, P2, 1m, 100m, 30m)]);
        var f = BemAqui.Marketplaces.Application.Results.ChannelResultCalculator.Build(Order(60m), Sale(Day, returned), Day, Day, null, false);
        var products = BemAqui.Marketplaces.Application.Results.ChannelResultCalculator.Products([f], new Dictionary<Guid, string>(), true).ToDictionary(p => p.ProductId);
        (products[P1].Revenue, products[P1].Cost).Should().Be((200m, (decimal?)50m));
        (products[P2].Revenue, products[P2].Cost).Should().Be((0m, (decimal?)0m));
    }

    [Fact]
    public void Composicao_fecha_so_com_os_pedidos_na_conta_e_sem_custo_e_tarifa_a_confirmar_ficam_a_parte()
    {
        var figures = new[]
        {
            BemAqui.Marketplaces.Application.Results.ChannelResultCalculator.Build(Order(60m), Sale(Day), Day, Day, 6m, false),
            BemAqui.Marketplaces.Application.Results.ChannelResultCalculator.Build(Order(20m), NoCostSale(Day), Day, Day, 6m, false),
            BemAqui.Marketplaces.Application.Results.ChannelResultCalculator.Build(OrderWithoutFees(), Sale(Day), Day, Day, 6m, false),
        };
        // M2: tarifa não buscada não vale zero.
        (figures[2].FeesToConfirm, figures[2].LeftoverExpected).Should().Be((true, (decimal?)null));

        var t = BemAqui.Marketplaces.Application.Results.ChannelResultCalculator.Totals(figures, true);
        t.Revenue.Should().Be(750m, "a receita toda bate com o ISalesRevenue");
        (t.ComposedRevenue, t.NoCostRevenue, t.NoCostOrders, t.FeesToConfirmOrders, t.FeesToConfirmRevenue).Should().Be(((decimal?)300m, (decimal?)150m, 1, 1, (decimal?)300m));
        (t.ComposedRevenue!.Value - t.Cost!.Value - t.FeesExpected!.Value - t.Tax!.Value).Should().Be(t.LeftoverExpected!.Value, "M1: a composição fecha");
        t.LeftoverExpected.Should().Be(300m - 80m - 60m - 18m);
    }

    [Fact]
    public void Imposto_da_nota_sem_tributo_nao_zera_e_IPI_e_ICMS_ST_ficam_fora()
    {
        ChannelResultRules.InvoiceTax([]).Should().BeNull("A1: nota informada por fora sem itens não zera o imposto");
        ChannelResultRules.InvoiceTax([("ICMS", 18m), ("IPI", 10m), ("ICMS_ST", 5m), ("PIS", 1.65m)]).Should().Be(19.65m, "B5");
    }

    // ---- Parâmetro da conta (CA 11).

    [Fact]
    public void Percentual_estimado_aceita_de_zero_ao_teto_com_duas_casas_e_vazio_apaga()
    {
        var account = ChannelAccount.Connect("test", "S1", "Loja", null, DateTimeOffset.UtcNow).Value;
        var by = Guid.NewGuid();
        account.SetEstimatedTaxPercent(6.5m, 40m, by, DateTimeOffset.UtcNow).Value.Should().BeTrue();
        (account.EstimatedTaxPercent, account.EstimatedTaxPercentBy).Should().Be(((decimal?)6.5m, (Guid?)by));
        account.SetEstimatedTaxPercent(6.5m, 40m, by, DateTimeOffset.UtcNow).Value.Should().BeFalse("o mesmo valor não muda nada");
        account.SetEstimatedTaxPercent(40.01m, 40m, by, DateTimeOffset.UtcNow).IsFailure.Should().BeTrue();
        account.SetEstimatedTaxPercent(-1m, 40m, by, DateTimeOffset.UtcNow).IsFailure.Should().BeTrue();
        account.SetEstimatedTaxPercent(6.555m, 40m, by, DateTimeOffset.UtcNow).IsFailure.Should().BeTrue();
        account.SetEstimatedTaxPercent(null, 40m, by, DateTimeOffset.UtcNow).Value.Should().BeTrue();
        account.EstimatedTaxPercent.Should().BeNull();
    }

    [Fact]
    public void Imposto_da_nota_so_sai_com_a_propria_nota()
    {
        var order = ChannelOrder.CreateRejected(Guid.NewGuid(), "test", "123", ChannelOrderStatus.Paid, 100m, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var invoice = Guid.NewGuid();
        order.SetInvoiceTax(invoice, 12m, ChannelTaxSource.Invoice).Should().BeTrue();
        order.ClearInvoiceTax(Guid.NewGuid()).Should().BeFalse("o cancelamento de outra nota não mexe");
        order.ClearInvoiceTax(invoice).Should().BeTrue();
        (order.TaxAmount, order.TaxSource, order.TaxInvoiceId).Should().Be(((decimal?)null, (ChannelTaxSource?)null, (Guid?)null));
    }
}
