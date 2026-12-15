using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-02a: montagem das regras (fórmula e frase só do servidor), erro de regra nova x regra "Com erro", ciclo entre cálculos e hash com as regras.</summary>
public class RuleAssemblerTests
{
    private static readonly Guid QuestionId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid VarA = Guid.Parse("aaaaaaaa-0000-7000-8000-000000000001");
    private static readonly Guid VarB = Guid.Parse("aaaaaaaa-0000-7000-8000-000000000002");

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static VariableDoc Fixed(Guid id, string key, string quantity = "2") =>
        new() { Id = id, Key = key, Label = key, RuleKind = "Fixed", RuleKindVersion = 1, RuleParams = Json("{\"quantity\":" + quantity + "}") };

    private static VariableDoc Free(Guid id, string key, string formula) =>
        new() { Id = id, Key = key, Label = key, RuleKind = "Free", RuleKindVersion = 1, RuleParams = Json("{\"formula\":\"" + formula + "\"}") };

    private static DefinitionDoc Doc(params VariableDoc[] variables) =>
        new(DefinitionDoc.CurrentSchemaVersion, [Number("largura", "Largura", id: QuestionId)], []) { Variables = variables };

    private static AssemblyResult Run(DefinitionDoc doc, DefinitionDoc? previous, ValidationBag bag) =>
        RuleAssembler.Assemble(new AssemblyInput(doc, [], previous ?? DefinitionDoc.Empty, RuleLab.Items, new FakeConverter(1m), _ => true), bag);

    private static QuestionDoc Number(string key, string label, Guid id) => RegistryLab.Number(key, label, id: id);

    [Fact]
    public void Regra_pronta_gera_formula_e_frase_e_descarta_o_que_o_cliente_mandou()
    {
        var sent = Fixed(VarA, "area") with { Formula = "999", Phrase = "mentira", Issues = [new RuleIssueDoc("x", "y")] };
        var bag = new ValidationBag();

        var result = Run(Doc(sent), null, bag);

        bag.IsEmpty.Should().BeTrue(bag.First);
        var variable = result.Definition.Variables.Single();
        variable.Formula.Should().NotBe("999").And.NotBeNullOrWhiteSpace();
        variable.Phrase.Should().NotBe("mentira").And.NotBeNullOrWhiteSpace();
        variable.Issues.Should().BeNullOrEmpty();
    }

    [Fact]
    public void Campo_invalido_numa_regra_nova_recusa_a_gravacao()
    {
        var bag = new ValidationBag();

        Run(Doc(Fixed(VarA, "area", "-1")), null, bag);

        bag.IsEmpty.Should().BeFalse();
        bag.Fields.Keys.Should().Contain(k => k.StartsWith("variables[0]", StringComparison.Ordinal));
    }

    [Fact]
    public void Formula_livre_com_nome_desconhecido_grava_Com_erro_sem_travar_o_salvar_nem_a_regra_vizinha()
    {
        var broken = Free(VarA, "area", "naoexiste + 1");
        var fine = Fixed(VarB, "folga");

        var bag = new ValidationBag();
        var result = Run(Doc(broken, fine), null, bag);

        bag.IsEmpty.Should().BeTrue(bag.First);
        result.Definition.Variables.Single(v => v.Key == "area").Issues.Should().NotBeNullOrEmpty();
        result.Definition.Variables.Single(v => v.Key == "folga").Issues.Should().BeNullOrEmpty();
    }

    [Fact]
    public void Calculos_que_se_citam_em_ciclo_ficam_Com_erro_e_a_montagem_nao_cai()
    {
        var bag = new ValidationBag();

        var result = Run(Doc(Free(VarA, "a1", "b1 + 1"), Free(VarB, "b1", "a1 + 1")), null, bag);

        result.Definition.Variables.Should().OnlyContain(v => v.Issues != null && v.Issues.Count > 0);
        result.Definition.Variables.SelectMany(v => v.Issues!).Should().Contain(i => i.Code == EngineErrorCodes.Cycle);
    }

    [Fact]
    public void Hash_ignora_frase_e_problemas_e_muda_com_os_campos_da_regra()
    {
        var plain = Doc(Fixed(VarA, "area"));
        var decorated = Doc(Fixed(VarA, "area") with { Phrase = "outra frase", Issues = [new RuleIssueDoc("c", "m")], ResultType = "Number" });
        var edited = Doc(Fixed(VarA, "area", "3"));

        DefinitionHasher.Compute(decorated, []).Should().Be(DefinitionHasher.Compute(plain, []));
        DefinitionHasher.Compute(edited, []).Should().NotBe(DefinitionHasher.Compute(plain, []));
        DefinitionHasher.Compute(Doc(), []).Should().Be(DefinitionHasher.Compute(new DefinitionDoc(DefinitionDoc.CurrentSchemaVersion, Doc().Questions, []), []));
    }
}
