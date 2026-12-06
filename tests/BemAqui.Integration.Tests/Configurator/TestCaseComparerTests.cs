using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-02c CA 5 e 6 (unidade): o comparador do caso de teste, com produto, linhas e pendências. Nada de banco; itens fictícios do "Portão sob medida".</summary>
public class TestCaseComparerTests
{
    private static readonly Guid Product = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly Guid Profile = Guid.Parse("00000000-0000-7000-8000-0000000000b1");
    private static readonly Guid Hinge = Guid.Parse("00000000-0000-7000-8000-0000000000b2");
    private static readonly Guid Lock = Guid.Parse("00000000-0000-7000-8000-0000000000b3");

    private static MaterialLine Line(Guid? item, decimal? quantity, PendingKind pending = PendingKind.None) =>
        new(1, null, item, null, quantity, null, 0m, pending, null, null, []);

    private static CaseLineDoc L(Guid item, decimal? quantity, PendingKind pending) => new(item, quantity, pending);

    private static CaseExpectationDoc Expected(params CaseLineDoc[] lines) => new(Product, PendingKind.None, lines, 0);

    private static CaseExpectationDoc Actual(params MaterialLine[] lines) => TestCaseComparer.Snapshot(new ProductResult(Product, null, PendingKind.None, null), lines);

    [Fact]
    public void Resultado_igual_passa()
    {
        var comparison = TestCaseComparer.Compare(Expected(L(Profile, 2000m, PendingKind.None), L(Hinge, 4m, PendingKind.None)), Actual(Line(Hinge, 4m), Line(Profile, 2000m)));

        comparison.Passed.Should().BeTrue();
        comparison.EqualRows.Should().Be(2);
    }

    [Fact]
    public void Linha_a_mais_a_menos_item_trocado_e_quantidade_diferente_falham_cada_uma_com_a_sua_situacao()
    {
        var expected = Expected(L(Profile, 2000m, PendingKind.None), L(Hinge, 4m, PendingKind.None));

        var extra = TestCaseComparer.Compare(expected, Actual(Line(Profile, 2000m), Line(Hinge, 4m), Line(Lock, 1m)));
        extra.Passed.Should().BeFalse();
        extra.Rows.Single(r => r.ItemId == Lock).Situation.Should().Be(ComparisonSituation.ExtraInCalculated);

        var missing = TestCaseComparer.Compare(expected, Actual(Line(Profile, 2000m)));
        missing.Rows.Single(r => r.ItemId == Hinge).Situation.Should().Be(ComparisonSituation.MissingInCalculated);

        var swapped = TestCaseComparer.Compare(expected, Actual(Line(Profile, 2000m), Line(Lock, 4m)));
        swapped.Passed.Should().BeFalse();
        swapped.Rows.Select(r => r.Situation).Should().Contain([ComparisonSituation.MissingInCalculated, ComparisonSituation.ExtraInCalculated]);

        var different = TestCaseComparer.Compare(expected, Actual(Line(Profile, 2000.0001m), Line(Hinge, 4m)));
        different.Rows.Single(r => r.ItemId == Profile).Situation.Should().Be(ComparisonSituation.QuantityDifferent);
        different.Rows.Single(r => r.ItemId == Profile).Difference.Should().Be(0.0001m);
    }

    [Fact]
    public void Quantidade_e_comparada_com_quatro_casas_e_zero_equivale_a_nao_entra()
    {
        var expected = Expected(L(Profile, 1.2346m, PendingKind.None));

        TestCaseComparer.Compare(expected, Actual(Line(Profile, 1.23455m), Line(Hinge, 0m))).Passed.Should().BeTrue("1,23455 arredonda para 1,2346 e a quantidade zero não entra");
        TestCaseComparer.Compare(expected, Actual(Line(Profile, 1.2345m))).Passed.Should().BeFalse();
    }

    [Fact]
    public void Pendencia_esperada_passa_quando_aparece_na_mesma_linha_com_o_mesmo_tipo()
    {
        var expected = Expected(L(Profile, 2000m, PendingKind.None), L(Hinge, null, PendingKind.Consult));

        TestCaseComparer.Compare(expected, Actual(Line(Profile, 2000m), Line(Hinge, null, PendingKind.Consult))).Passed.Should().BeTrue("a pendência esperada é parte legítima do resultado (D-24)");

        var otherKind = TestCaseComparer.Compare(expected, Actual(Line(Profile, 2000m), Line(Hinge, null, PendingKind.ToDefine)));
        otherKind.Passed.Should().BeFalse();
        otherKind.Rows.Single(r => r.ItemId == Hinge).Situation.Should().Be(ComparisonSituation.Pending);

        var gone = TestCaseComparer.Compare(expected, Actual(Line(Profile, 2000m), Line(Hinge, 4m)));
        gone.Passed.Should().BeFalse("o esperado era pendência e o motor calculou uma quantidade");
    }

    [Fact]
    public void Produto_e_pendencias_sem_item_tambem_entram_na_comparacao()
    {
        var expected = Expected(L(Profile, 2000m, PendingKind.None));
        var otherProduct = TestCaseComparer.Snapshot(new ProductResult(Hinge, null, PendingKind.None, null), [Line(Profile, 2000m)]);
        TestCaseComparer.Compare(expected, otherProduct).Passed.Should().BeFalse();
        TestCaseComparer.Compare(expected, otherProduct).ProductEqual.Should().BeFalse();

        var outOfRules = TestCaseComparer.Snapshot(new ProductResult(null, null, PendingKind.Consult, "Fora das regras"), [Line(Profile, 2000m)]);
        TestCaseComparer.Compare(Expected(L(Profile, 2000m, PendingKind.None)) with { ProductItemId = null, ProductPending = PendingKind.Consult }, outOfRules).Passed.Should().BeTrue();

        var unidentified = Actual(Line(Profile, 2000m), Line(null, null, PendingKind.Consult));
        unidentified.UnidentifiedPending.Should().Be(1);
        TestCaseComparer.Compare(expected, unidentified).UnidentifiedEqual.Should().BeFalse();
    }

    [Fact]
    public void Assinatura_e_estavel_e_muda_com_o_resultado()
    {
        var a = TestCaseComparer.Signature(Actual(Line(Profile, 2000m), Line(Hinge, 4m)));
        TestCaseComparer.Signature(Actual(Line(Hinge, 4m), Line(Profile, 2000m))).Should().Be(a, "a ordem das linhas não conta");
        TestCaseComparer.Signature(Actual(Line(Profile, 2000m), Line(Hinge, 5m))).Should().NotBe(a);
        a.Should().HaveLength(64);
    }

    [Fact]
    public void Lista_colada_vira_esperado_com_o_produto_do_calculado()
    {
        var calculated = Actual(Line(Profile, 2000m));
        var pasted = TestCaseComparer.FromPasted([new ExpectedLineDoc(Profile, 2000m), new ExpectedLineDoc(Hinge, 0m)], calculated);

        pasted.ProductItemId.Should().Be(Product);
        pasted.Lines.Should().ContainSingle().Which.ItemId.Should().Be(Profile);
        TestCaseComparer.Compare(pasted, calculated).Passed.Should().BeTrue();
    }
}
