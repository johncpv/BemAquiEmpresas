using BemAqui.Configurator.Application;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Configurator.Domain.Registry;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-04b: o comparador de revisões do memorial (respostas, especificação, lista de materiais, regras x respostas e mudança comercial). Sem banco.</summary>
public class ConfigurationComparerTests
{
    private static readonly Guid Hinge = Guid.CreateVersion7();
    private static readonly Guid Post = Guid.CreateVersion7();
    private static readonly Guid Cover = Guid.CreateVersion7();

    private static ConfigurationAnswer Answer(string key, string raw) => new(key, key.ToUpperInvariant(), raw, raw, "mm", false, AnsweredBy.Sales);

    private static ConfigurationLineView Line(int sequence, Guid item, decimal quantity, bool removed = false) =>
        new(Guid.CreateVersion7(), sequence, null, new SimItem(item, "C" + sequence, "Item " + sequence, "un", true), quantity, null, LineSource.Rule, PendingKind.None, null, false, null, null, null,
            PendingKind.None, removed, null);

    private static ConfigurationView View(int revision, int rules, IReadOnlyList<ConfigurationAnswer> answers, IReadOnlyList<ConfigurationLineView> lines, IReadOnlyList<ConfigurationSpecLine>? spec = null) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "CFG-2026-0001", revision, ConfigurationStatus.Suggested, false, 1, Guid.CreateVersion7(), "PORTAO", "Portão sob medida", Guid.CreateVersion7(),
            rules, false, 1, ConfigurationOrigin.Project, null, null, null, answers, [], new ConfigurationProduct(null, PendingKind.None, null, false, null, null), spec ?? [], null, [], lines, [], [], null, false,
            null, false, false, lines.Count, 0, "h", null, null, null, null, null, null, null, null, null, null, null, true, null);

    private static readonly IReadOnlySet<string> Commercial = new HashSet<string>(["largura_mm"]);

    [Fact]
    public void Mudanca_de_resposta_comercial_aparece_com_o_valor_vendido_e_o_novo()
    {
        var sold = View(0, 1, [Answer("largura_mm", "1000"), Answer("altura_mm", "2100")], [Line(1, Hinge, 4)]);
        var next = View(1, 1, [Answer("largura_mm", "1500"), Answer("altura_mm", "2100")], [Line(1, Hinge, 4)]);
        var result = ConfigurationComparer.Compare(next, sold, Commercial);
        result.AnswersChanged.Should().BeTrue();
        result.Cause.Should().Be("answers");
        result.CommercialChanged.Should().BeTrue();
        result.CommercialChanges.Should().ContainSingle().Which.Should().Match<MemorialComparisonChange>(c => c.Key == "largura_mm" && c.Before == "1000" && c.After == "1500");
        result.Answers.Should().ContainSingle("a altura não mudou");
    }

    [Fact]
    public void Mudanca_so_de_Engenharia_nao_marca_o_vendido_e_numero_compara_normalizado()
    {
        var sold = View(0, 1, [Answer("largura_mm", "1000"), Answer("altura_mm", "2100")], []);
        var next = View(1, 1, [Answer("largura_mm", "1000.00"), Answer("altura_mm", "2250")], []);
        var result = ConfigurationComparer.Compare(next, sold, Commercial);
        result.CommercialChanged.Should().BeFalse("1000 e 1000.00 são a mesma medida");
        result.Answers.Should().ContainSingle(c => c.Key == "altura_mm");
        result.CommercialChanges.Should().BeEmpty();
    }

    [Fact]
    public void Lista_de_materiais_mostra_linhas_novas_removidas_e_com_quantidade_diferente()
    {
        var sold = View(0, 1, [], [Line(1, Hinge, 4), Line(2, Post, 2), Line(3, Cover, 1)]);
        var next = View(1, 1, [], [Line(1, Hinge, 6), Line(2, Post, 2), Line(4, Guid.CreateVersion7(), 3), Line(5, Cover, 1, removed: true)]);
        var result = ConfigurationComparer.Compare(next, sold, Commercial);
        result.Lines.Select(l => l.Kind).Should().BeEquivalentTo(["quantity", "added", "removed"]);
        result.Lines.Single(l => l.Kind == "quantity").Should().Match<ComparisonLine>(l => l.Before == 4 && l.After == 6);
        result.Lines.Single(l => l.Kind == "removed").ItemId.Should().Be(Cover);
    }

    [Fact]
    public void Separa_o_que_veio_das_regras_do_que_veio_das_respostas()
    {
        var answers = new[] { Answer("largura_mm", "1000") };
        var rulesOnly = ConfigurationComparer.Compare(View(1, 3, answers, [Line(1, Hinge, 5)]), View(0, 2, answers, [Line(1, Hinge, 4)]), Commercial);
        rulesOnly.Cause.Should().Be("rules");
        rulesOnly.RulesChanged.Should().BeTrue();
        rulesOnly.RulesRevision.Should().Be(3);
        rulesOnly.AgainstRulesRevision.Should().Be(2);
        var both = ConfigurationComparer.Compare(View(1, 3, [Answer("largura_mm", "1200")], []), View(0, 2, answers, []), Commercial);
        both.Cause.Should().Be("both");
        ConfigurationComparer.Compare(View(1, 2, answers, []), View(0, 2, answers, []), Commercial).Cause.Should().Be("none");
    }

    [Fact]
    public void Especificacao_compara_pelo_valor_e_mostra_pergunta_nova_ou_sumida()
    {
        static ConfigurationSpecLine Spec(string key, string value) => new(key, key, value, null, false, PendingKind.None, false, null);
        var sold = View(0, 1, [], [], [Spec("a", "1"), Spec("b", "2")]);
        var next = View(1, 1, [], [], [Spec("a", "1"), Spec("c", "3")]);
        var result = ConfigurationComparer.Compare(next, sold, Commercial);
        result.Specification.Select(c => c.Key).Should().BeEquivalentTo(["c", "b"]);
        result.Specification.Single(c => c.Key == "b").After.Should().BeNull();
    }
}
