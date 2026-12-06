using BemAqui.Configurator.Application;
using BemAqui.Configurator.Contracts;
using BemAqui.Production.Application;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Production;

/// <summary>CFG-04c, regras sem banco: texto de conferência, teto de 30 itens, corte de 120 caracteres e escolha da etapa de qualidade.</summary>
public class ContractChecklistRulesTests
{
    [Theory]
    [InlineData("Largura do vão", "2,40", "m", "Largura do vão: 2,40 m")]
    [InlineData("Acabamento", "Aço escovado", null, "Acabamento: Aço escovado")]
    [InlineData("Com guarda-corpo", "Sim", "", "Com guarda-corpo: Sim")]
    [InlineData("  Paradas ", " 4 ", " un ", "Paradas: 4 un")]
    public void Texto_de_conferencia_e_rotulo_valor_unidade(string label, string value, string? unit, string expected) =>
        QualityCheckText.Build(label, value, unit).Should().Be(expected);

    [Fact]
    public void Rotulo_com_marcacao_vira_texto_puro_sem_custo_nem_cliente()
    {
        // S-9: a regra não interpreta marcação (quem mostra escapa); só rótulo, valor e unidade entram no texto.
        var text = QualityCheckText.Build("<script>alert(1)</script>", "**negrito**", "m");
        text.Should().Be("<script>alert(1)</script>: **negrito** m");
    }

    private static ValidatedMemorialCheck C(string text, bool differs = false) => new(text, differs);

    [Fact]
    public void Itens_do_roteiro_tem_prioridade_e_o_que_nao_cabe_e_contado()
    {
        var checks = Enumerable.Range(1, 10).Select(i => C($"Item {i}")).ToList();
        var fit = ContractChecklistRules.Fit(checks, routingCount: 25);
        fit.Items.Should().HaveCount(5);
        fit.Items[0].Text.Should().Be("Item 1");
        fit.Dropped.Should().Be(5);
        ContractChecklistRules.Fit(checks, routingCount: 30).Items.Should().BeEmpty();
        ContractChecklistRules.Fit(checks, routingCount: 0).Dropped.Should().Be(0);
    }

    [Fact]
    public void Texto_longo_e_cortado_com_reticencias_e_vazio_e_ignorado()
    {
        var fit = ContractChecklistRules.Fit([C(new string('a', 300)), C("  "), C("Curto", differs: true)], 0);
        fit.Items.Should().HaveCount(2);
        fit.Items[0].Text.Length.Should().Be(120);
        fit.Items[0].Text.Should().EndWith("…");
        fit.Items[1].Should().Be(new ContractChecklistDraft("Curto", true));
    }

    [Theory]
    [InlineData(new[] { false, true, false }, 1)]
    [InlineData(new[] { false, true, true }, 2)]
    [InlineData(new[] { false, false }, -1)]
    public void A_conferencia_vai_para_a_ultima_etapa_de_qualidade(bool[] quality, int expected) =>
        ContractChecklistRules.QualityIndex(quality).Should().Be(expected);

    [Fact]
    public void Avisos_em_portugues()
    {
        ContractChecklistRules.DroppedNotice(3, "OS-2026-0007").Should().Be("3 itens da especificação não couberam no checklist da OS OS-2026-0007.");
        ContractChecklistRules.DroppedNotice(1, "OS-1").Should().Contain("1 item da especificação não coube");
    }
}
